using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using PCControlApp.Models;
using PCControlApp.Services;
using PCControlApp.VisionEngine;

namespace PCControlApp.ViewModels
{
    /// <summary>
    /// MVVM Coordinator integrating OpenCvSharp4 / ONNX Runtime Vision Engines
    /// with the real Industrial TCP/IP PLC Handshake Client (127.0.0.1:5000).
    /// </summary>
    public partial class MainViewModel : ObservableObject, IDisposable
    {
        private readonly MetalNutInspector _nutInspector;
        private readonly OnnxAnomalyInspector _onnxInspector;
        private readonly PlcTcpClient _plcClient;
        private readonly List<string> _sampleImagePaths = new();
        private readonly DispatcherTimer _autoRunTimer;
        private int _sampleIndex = 0;
        private int _currentProductId = 1000;

        [ObservableProperty]
        private bool _isAiMode = false;

        [ObservableProperty]
        private string _currentModeName = "Thước kẹp Caliper (Rule-based)";

        [ObservableProperty]
        private string _modeButtonText = "Chuyển sang: AI Vision (ONNX)";

        [ObservableProperty]
        private InspectionResult _currentResult;

        [ObservableProperty]
        private int _totalCount = 0;

        [ObservableProperty]
        private int _okCount = 0;

        [ObservableProperty]
        private int _ngCount = 0;

        [ObservableProperty]
        private string _yieldRate = "100.0%";

        [ObservableProperty]
        private string _yieldRateColor = "#10B981";

        [ObservableProperty]
        private bool _isAutoRunning = false;

        [ObservableProperty]
        private string _autoRunButtonText = "Chạy liên tục";

        [ObservableProperty]
        private bool _isPlcConnected = false;

        [ObservableProperty]
        private bool _isPlcListening = false;

        [ObservableProperty]
        private string _plcStatusText = "OFFLINE (LOCAL)";

        [ObservableProperty]
        private string _plcStatusColor = "#D29922";

        [ObservableProperty]
        private string _plcButtonText = "Kết nối PLC :5000";

        [ObservableProperty]
        private string _plcHeartbeatText = "HB: --";

        [ObservableProperty]
        private BitmapImage? _displayImage;

        [ObservableProperty]
        private string _statusLog = "Hệ thống sẵn sàng. Chờ lệnh Trigger...";

        public ObservableCollection<string> PlcLogs { get; } = new();

        public MainViewModel()
        {
            _nutInspector = new MetalNutInspector();
            _onnxInspector = new OnnxAnomalyInspector();
            _plcClient = new PlcTcpClient("127.0.0.1", 5000);

            _plcClient.ConnectionChanged += (connected, status) =>
            {
                RunOnUi(() =>
                {
                    IsPlcConnected = connected;
                    PlcStatusText = status;
                    PlcStatusColor = connected ? "#3FB950" : "#D29922";
                    if (!connected)
                        PlcHeartbeatText = "HB: --";
                });
            };

            _plcClient.HeartbeatReceived += hb =>
            {
                RunOnUi(() => PlcHeartbeatText = $"M0={hb}");
            };

            _plcClient.EStopChanged += isEStop =>
            {
                if (isEStop)
                {
                    RunOnUi(() =>
                    {
                        if (IsAutoRunning) ToggleAutoRun();
                        StatusLog = "CẢNH BÁO E-STOP TỪ PLC — HỆ THỐNG TẠM DỪNG!";
                    });
                }
            };

            _plcClient.LogMessage += msg => RunOnUi(() => AddLog(msg));

            _plcClient.TriggerReceived += plcProdId =>
            {
                RunOnUi(() => _ = ExecuteInspectionCycleAsync(plcProdId, fromPlc: true));
            };

            // Locate MVTec AD dataset
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string projectRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
            string mvtecDir = Path.Combine(projectRoot, "datasets", "mvtec_metal_nut");
            if (!Directory.Exists(mvtecDir))
                mvtecDir = Path.Combine(Directory.GetCurrentDirectory(), "datasets", "mvtec_metal_nut");
            if (!Directory.Exists(mvtecDir))
                mvtecDir = @"d:\Projects\Machine-Vision\datasets\mvtec_metal_nut";

            if (Directory.Exists(mvtecDir))
            {
                var goods = Directory.GetFiles(Path.Combine(mvtecDir, "test_good"), "*.png");
                var scratches = Directory.GetFiles(Path.Combine(mvtecDir, "test_scratch"), "*.png");
                var bents = Directory.GetFiles(Path.Combine(mvtecDir, "test_bent"), "*.png");
                var colors = Directory.GetFiles(Path.Combine(mvtecDir, "test_color"), "*.png");
                var flips = Directory.GetFiles(Path.Combine(mvtecDir, "test_flip"), "*.png");

                int maxLen = Math.Max(goods.Length, Math.Max(scratches.Length, Math.Max(bents.Length, Math.Max(colors.Length, flips.Length))));
                for (int i = 0; i < maxLen; i++)
                {
                    if (i < goods.Length) _sampleImagePaths.Add(goods[i]);
                    if (i < scratches.Length) _sampleImagePaths.Add(scratches[i]);
                    if (i < goods.Length - 1) _sampleImagePaths.Add(goods[i + 1]);
                    if (i < bents.Length) _sampleImagePaths.Add(bents[i]);
                    if (i < colors.Length) _sampleImagePaths.Add(colors[i]);
                    if (i < flips.Length) _sampleImagePaths.Add(flips[i]);
                }
            }

            _currentResult = new InspectionResult
            {
                ProductId = 1000,
                PartType = "MVTec Metal Nut",
                SerialNumber = "NUT-MVTEC-0000",
                IsOk = true,
                InnerDiameter = 155.0,
                OuterDiameter = 630.0,
                Angle = 0.0,
                CycleTimeMs = 0.0,
                DefectReason = "STANDBY"
            };

            _autoRunTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1200)
            };
            _autoRunTimer.Tick += (_, _) => TriggerInspection();

            AddLog("Hệ thống Vision PC Control C# .NET 8 khởi động thành công.");
            AddLog($"Đã nạp {_sampleImagePaths.Count} mẫu đai ốc từ MVTec AD Dataset.");
            AddLog("Sẵn sàng kết nối PLC TCP/IP :5000 hoặc chạy độc lập tại chỗ.");

            if (_sampleImagePaths.Count > 0)
            {
                TriggerInspection();
            }
        }

        [RelayCommand]
        public void TogglePlcConnection()
        {
            IsPlcListening = !IsPlcListening;
            if (IsPlcListening)
            {
                PlcButtonText = "Ngắt PLC :5000";
                AddLog("[PLC] Đang khởi động kết nối TCP/IP tới 127.0.0.1:5000...");
                _plcClient.Start();
            }
            else
            {
                PlcButtonText = "Kết nối PLC :5000";
                _plcClient.Stop();
                AddLog("[PLC] Đã ngắt kết nối TCP/IP PLC (chuyển về chế độ độc lập).");
            }
        }

        [RelayCommand]
        public void ToggleAlgorithmMode()
        {
            IsAiMode = !IsAiMode;
            if (IsAiMode)
            {
                CurrentModeName = "Mạng nơ-ron đặc trưng (PatchCore ONNX)";
                ModeButtonText = "Chuyển sang: Thước kẹp Caliper";
                AddLog("[HỆ THỐNG] Đã chuyển đổi phương pháp: Mạng nơ-ron đặc trưng PatchCore ONNX.");
            }
            else
            {
                CurrentModeName = "Thước kẹp Caliper (Rule-based)";
                ModeButtonText = "Chuyển sang: AI Vision (ONNX)";
                AddLog("[HỆ THỐNG] Đã chuyển đổi phương pháp: Thước kẹp Caliper quang học.");
            }
        }

        [RelayCommand]
        public void TriggerInspection()
        {
            _ = ExecuteInspectionCycleAsync(null, fromPlc: false);
        }

        private async Task ExecuteInspectionCycleAsync(int? externalProductId, bool fromPlc)
        {
            if (_sampleImagePaths.Count == 0)
            {
                AddLog("[CẢNH BÁO] Không tìm thấy ảnh trong thư mục datasets/mvtec_metal_nut!");
                return;
            }

            int productId = externalProductId ?? ++_currentProductId;
            if (externalProductId.HasValue && externalProductId.Value > _currentProductId)
                _currentProductId = externalProductId.Value;

            if (fromPlc && _plcClient.IsConnected)
            {
                await _plcClient.SendAckAsync(productId);
            }

            string imgPath = _sampleImagePaths[_sampleIndex];
            _sampleIndex = (_sampleIndex + 1) % _sampleImagePaths.Count;

            Mat annotatedMat;
            InspectionResult res;
            if (IsAiMode && _onnxInspector.IsLoaded)
            {
                res = _onnxInspector.Inspect(imgPath, productId, out annotatedMat);
            }
            else
            {
                res = _nutInspector.Inspect(imgPath, productId, out annotatedMat);
            }
            CurrentResult = res;

            TotalCount++;
            if (res.IsOk) OkCount++;
            else NgCount++;

            double rate = TotalCount > 0 ? (OkCount * 100.0 / TotalCount) : 100.0;
            YieldRate = $"{rate:F1}%";
            YieldRateColor = rate >= 90.0 ? "#10B981" : "#EF4444";

            using (annotatedMat)
            {
                DisplayImage = MatToBitmapImage(annotatedMat);
            }

            string plcSignal = res.IsOk ? "Y0=1 (PASS)" : $"Y1=1 (REJECT: {res.DefectType})";
            if (_plcClient.IsConnected)
            {
                await _plcClient.SendInspectionResultAsync(res);
                AddLog($"[PLC LIVE #{res.ProductId}] {res.CycleTimeMs:F1}ms | {res.VerdictText} -> TCP {plcSignal}");
            }
            else
            {
                AddLog($"[LOCAL #{res.ProductId}] {res.CycleTimeMs:F1}ms | {res.VerdictText} -> SIM {plcSignal}");
            }
        }

        [RelayCommand]
        public void ToggleAutoRun()
        {
            IsAutoRunning = !IsAutoRunning;
            if (IsAutoRunning)
            {
                AutoRunButtonText = "Dừng băng chuyền";
                AddLog("[BĂNG CHUYỀN] Bắt đầu quét chu kỳ tự động (1.2s/sản phẩm)...");
                _autoRunTimer.Start();
            }
            else
            {
                AutoRunButtonText = "Chạy liên tục";
                _autoRunTimer.Stop();
                AddLog("[BĂNG CHUYỀN] Đã tạm dừng hoạt động.");
            }
        }

        [RelayCommand]
        public void ResetStats()
        {
            TotalCount = 0;
            OkCount = 0;
            NgCount = 0;
            YieldRate = "100.0%";
            YieldRateColor = "#10B981";
            PlcLogs.Clear();
            AddLog("Đã Reset toàn bộ bộ đếm ca sản xuất về 0.");
        }

        private static BitmapImage MatToBitmapImage(Mat mat)
        {
            using var mem = mat.ToMemoryStream(".png");
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = mem;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        private void AddLog(string msg)
        {
            string timeStr = DateTime.Now.ToString("HH:mm:ss");
            PlcLogs.Insert(0, $"[{timeStr}] {msg}");
            if (PlcLogs.Count > 80)
            {
                PlcLogs.RemoveAt(PlcLogs.Count - 1);
            }
        }

        private static void RunOnUi(Action action)
        {
            var disp = Application.Current?.Dispatcher;
            if (disp == null || disp.CheckAccess())
                action();
            else
                disp.BeginInvoke(action);
        }

        public void Dispose()
        {
            _autoRunTimer.Stop();
            _plcClient.Dispose();
        }
    }
}
