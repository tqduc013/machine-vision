using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PCControlApp.Models;

namespace PCControlApp.Services
{
    /// <summary>
    /// Industrial TCP/IP PLC Handshake Client (127.0.0.1:5000).
    /// Supports PING/PONG 1Hz Heartbeat, READY/BUSY Interlock, TRIGGER, ACK, RESULT (Y0/Y1), and E-STOP.
    /// Runs completely off the WPF UI thread with automatic reconnection.
    /// </summary>
    public sealed class PlcTcpClient : IDisposable
    {
        private readonly string _host;
        private readonly int _port;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        private CancellationTokenSource? _cts;
        private TcpClient? _client;
        private StreamWriter? _writer;
        private volatile bool _isConnected;
        private volatile int _readyBit = 1;
        private volatile int _busyBit = 0;

        public bool IsConnected => _isConnected;

        public event Action<bool, string>? ConnectionChanged;
        public event Action<int>? TriggerReceived;
        public event Action<int>? HeartbeatReceived;
        public event Action<bool>? EStopChanged;
        public event Action<string>? LogMessage;

        public PlcTcpClient(string host = "127.0.0.1", int port = 5000)
        {
            _host = host;
            _port = port;
        }

        public void Start()
        {
            if (_cts != null && !_cts.IsCancellationRequested)
                return;

            _cts = new CancellationTokenSource();
            _ = Task.Run(() => RunConnectionLoopAsync(_cts.Token));
        }

        public void Stop()
        {
            _cts?.Cancel();
            CloseSocket();
            ConnectionChanged?.Invoke(false, "OFFLINE (LOCAL)");
        }

        public async Task SendAckAsync(int productId)
        {
            _readyBit = 0;
            _busyBit = 1;
            await SendLineAsync($"ACK,ID={productId},BUSY=1");
        }

        public async Task SendInspectionResultAsync(InspectionResult res)
        {
            string status = res.IsOk ? "OK" : "NG";
            string defect = res.IsOk ? "PASSED" : (string.IsNullOrWhiteSpace(res.DefectType) ? "DEFECT_NG" : res.DefectType.Replace(",", "_"));
            int y0 = res.IsOk ? 1 : 0;
            int y1 = res.IsOk ? 0 : 1;

            _readyBit = 1;
            _busyBit = 0;

            string frame = $"RESULT,ID={res.ProductId},STATUS={status},DEFECT={defect},CYCLE_MS={res.CycleTimeMs:F2},Y0={y0},Y1={y1},READY=1,BUSY=0";
            await SendLineAsync(frame);
        }

        public async Task SendRemoteCommandAsync(string command)
        {
            await SendLineAsync(command);
        }

        private async Task RunConnectionLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    ConnectionChanged?.Invoke(false, $"CONNECTING {_host}:{_port}...");
                    var client = new TcpClient { NoDelay = true };
                    using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    connectCts.CancelAfter(TimeSpan.FromSeconds(3));
                    await client.ConnectAsync(_host, _port, connectCts.Token);

                    _client = client;
                    NetworkStream stream = client.GetStream();
                    _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    _isConnected = true;
                    _readyBit = 1;
                    _busyBit = 0;
                    ConnectionChanged?.Invoke(true, $"ONLINE {_host}:{_port}");
                    LogMessage?.Invoke($"[PLC TCP] Đã kết nối PLC Server {_host}:{_port} (Full Handshake).");

                    await SendLineAsync("STATUS,READY=1,BUSY=0");

                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(ct);
                        if (line == null)
                            break;

                        await HandlePlcFrameAsync(line.Trim());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        LogMessage?.Invoke($"[PLC TCP] Mất/chưa thấy PLC ({ex.Message}). Thử kết nối lại sau 2s...");
                    }
                }
                finally
                {
                    CloseSocket();
                    if (!ct.IsCancellationRequested)
                    {
                        ConnectionChanged?.Invoke(false, "RECONNECTING...");
                        try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { }
                    }
                }
            }
        }

        private async Task HandlePlcFrameAsync(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;

            string[] parts = line.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return;

            string cmd = parts[0].Trim().ToUpperInvariant();

            if (cmd == "PING")
            {
                int hb = ExtractInt(parts, "HB", 0);
                int estop = ExtractInt(parts, "X3", 0);
                HeartbeatReceived?.Invoke(hb);
                EStopChanged?.Invoke(estop == 1);
                await SendLineAsync($"PONG,HB={hb},READY={_readyBit},BUSY={_busyBit}");
            }
            else if (cmd == "TRIGGER")
            {
                int prodId = ExtractInt(parts, "ID", 0);
                TriggerReceived?.Invoke(prodId);
            }
            else if (cmd == "ESTOP")
            {
                int state = ExtractInt(parts, "STATE", 0);
                EStopChanged?.Invoke(state == 1);
                LogMessage?.Invoke(state == 1
                    ? "[PLC ALARM] E-STOP KÍCH HOẠT! Dừng nhận Trigger."
                    : "[PLC] E-STOP đã được nhả — sẵn sàng chạy lại.");
            }
        }

        private static int ExtractInt(string[] parts, string key, int fallback)
        {
            string prefix = key + "=";
            for (int i = 1; i < parts.Length; i++)
            {
                string token = parts[i].Trim();
                if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(token.Substring(prefix.Length), out int val))
                {
                    return val;
                }
            }
            return fallback;
        }

        private async Task SendLineAsync(string text)
        {
            if (!_isConnected || _writer == null)
                return;

            await _writeLock.WaitAsync();
            try
            {
                if (_isConnected && _writer != null)
                {
                    await _writer.WriteLineAsync(text);
                }
            }
            catch
            {
                _isConnected = false;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private void CloseSocket()
        {
            _isConnected = false;
            try { _writer?.Dispose(); } catch { }
            try { _client?.Close(); } catch { }
            try { _client?.Dispose(); } catch { }
            _writer = null;
            _client = null;
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
            _writeLock.Dispose();
        }
    }
}
