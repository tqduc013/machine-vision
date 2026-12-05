# -*- coding: utf-8 -*-
"""
=============================================================================
INDUSTRIAL PLC SIMULATOR (TCP/IP SOCKET SERVER - FULL HANDSHAKE PROTOCOL)
Models Mitsubishi FX5U / Siemens S7-1200 / Keyence KV TCP Handshake on :5000

Protocol (ASCII line-delimited '\n'):
  PLC -> Vision PC:
    PING,HB=<0|1>,X2=<belt>,X3=<estop>
    TRIGGER,ID=<int>,TS=<epoch_ms>,X0=1
    ESTOP,STATE=<0|1>

  Vision PC -> PLC:
    STATUS,READY=<0|1>,BUSY=<0|1>
    PONG,HB=<0|1>,READY=<0|1>,BUSY=<0|1>
    ACK,ID=<int>,BUSY=1
    RESULT,ID=<int>,STATUS=<OK|NG>,DEFECT=<str>,CYCLE_MS=<float>,Y0=<0|1>,Y1=<0|1>,READY=1,BUSY=0
    CMD,TRIGGER
    CMD,ESTOP=<0|1>
    CMD,CONVEYOR=<0|1>

I/O Register Map:
  X0: Photoelectric Sensor (Part Present)
  X1: Vision Trigger Pulse
  X2: Conveyor Running
  X3: Emergency Stop (E-Stop Active)
  Y0: OK / Pass Gate Coil
  Y1: NG / Pneumatic Reject Cylinder Coil
  Y2: Vision PC Ready
  Y3: Vision PC Busy
  M0: 1Hz Heartbeat Watchdog Bit
=============================================================================
"""

import argparse
import socket
import sys
import threading
import time

if sys.platform == "win32":
    import io
    sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")

HOST = "127.0.0.1"
PORT = 5000


class IndustrialPlcServer:
    def __init__(self, host: str = HOST, port: int = PORT, cycle_interval: float = 1.6,
                 timeout_ms: float = 500.0, max_cycles: int = 0):
        self.host = host
        self.port = port
        self.cycle_interval = cycle_interval
        self.timeout_ms = timeout_ms
        self.max_cycles = max_cycles

        self.lock = threading.Lock()
        self.stop_event = threading.Event()

        # PLC I/O bit registers
        self.io = {
            "X0": 0,  # Photoelectric Sensor
            "X1": 0,  # Trigger Out
            "X2": 1,  # Conveyor Running
            "X3": 0,  # E-Stop
            "Y0": 0,  # Pass Coil
            "Y1": 0,  # Reject Pneumatic Cylinder
            "Y2": 0,  # Vision Ready
            "Y3": 0,  # Vision Busy
            "M0": 0,  # Heartbeat 1Hz
        }

        self.product_id = 1000
        self.completed_cycles = 0
        self.last_pong_ts = 0.0
        self.comm_alarm = False
        self.pending_trigger_id = None
        self.pending_trigger_ts = 0.0
        self.result_event = threading.Event()
        self.last_result = None
        self.manual_trigger_requested = threading.Event()

    @staticmethod
    def parse_kv(line: str) -> dict:
        parts = [p.strip() for p in line.split(",") if p.strip()]
        if not parts:
            return {"_cmd": ""}
        res = {"_cmd": parts[0].upper()}
        for item in parts[1:]:
            if "=" in item:
                k, v = item.split("=", 1)
                res[k.strip().upper()] = v.strip()
        return res

    def send_line(self, conn: socket.socket, text: str) -> bool:
        try:
            conn.sendall((text.rstrip("\n") + "\n").encode("utf-8"))
            return True
        except OSError:
            return False

    def format_io_strip(self) -> str:
        with self.lock:
            bits = self.io
            return (
                f"X[0:{bits['X0']} 1:{bits['X1']} 2:{bits['X2']} 3:{bits['X3']}] "
                f"Y[0:{bits['Y0']} 1:{bits['Y1']} 2:{bits['Y2']} 3:{bits['Y3']}] M0:{bits['M0']}"
            )

    def receiver_loop(self, conn: socket.socket, conn_closed: threading.Event):
        buf = ""
        conn.settimeout(0.5)
        try:
            while not self.stop_event.is_set() and not conn_closed.is_set():
                try:
                    chunk = conn.recv(2048)
                except socket.timeout:
                    continue
                if not chunk:
                    print("[PLC] Vision client closed connection.")
                    break
                buf += chunk.decode("utf-8", errors="ignore")
                while "\n" in buf:
                    line, buf = buf.split("\n", 1)
                    line = line.strip()
                    if line:
                        self.handle_client_message(conn, line)
        except OSError as exc:
            print(f"[PLC] Socket read interrupted: {exc}")
        finally:
            conn_closed.set()

    def handle_client_message(self, conn: socket.socket, line: str):
        kv = self.parse_kv(line)
        cmd = kv["_cmd"]

        if cmd == "STATUS":
            with self.lock:
                self.io["Y2"] = int(kv.get("READY", "1"))
                self.io["Y3"] = int(kv.get("BUSY", "0"))
                self.last_pong_ts = time.monotonic()
            print(f"[PLC <- VISION] {line} | {self.format_io_strip()}")

        elif cmd == "PONG":
            with self.lock:
                self.last_pong_ts = time.monotonic()
                self.comm_alarm = False
                self.io["Y2"] = int(kv.get("READY", str(self.io["Y2"])))
                self.io["Y3"] = int(kv.get("BUSY", str(self.io["Y3"])))

        elif cmd == "ACK":
            with self.lock:
                self.io["Y2"] = 0
                self.io["Y3"] = 1
                self.io["X1"] = 0
            print(f"[PLC <- VISION] ACK #{kv.get('ID')} (Vision BUSY=1)")

        elif cmd == "RESULT":
            now = time.perf_counter()
            status = kv.get("STATUS", "NG").upper()
            defect = kv.get("DEFECT", "UNKNOWN")
            cycle_ms = kv.get("CYCLE_MS", "0.0")
            prod_id = kv.get("ID", "?")
            with self.lock:
                rtt_ms = (now - self.pending_trigger_ts) * 1000.0 if self.pending_trigger_ts else 0.0
                self.io["Y3"] = 0
                self.io["Y2"] = int(kv.get("READY", "1"))
                self.io["X0"] = 0
                if status == "OK":
                    self.io["Y0"] = 1
                    self.io["Y1"] = 0
                else:
                    self.io["Y0"] = 0
                    self.io["Y1"] = 1
                self.last_result = {
                    "id": prod_id,
                    "status": status,
                    "defect": defect,
                    "cycle_ms": cycle_ms,
                    "rtt_ms": rtt_ms,
                }
            self.result_event.set()

        elif cmd == "CMD":
            if "ESTOP" in kv:
                estop_val = int(kv["ESTOP"])
                with self.lock:
                    self.io["X3"] = estop_val
                    if estop_val:
                        self.io["X2"] = 0
                        self.io["Y0"] = 0
                        self.io["Y1"] = 0
                self.send_line(conn, f"ESTOP,STATE={estop_val}")
                print(f"[PLC CMD] E-STOP {'ENGAGED (HALT)' if estop_val else 'RELEASED'}")
            elif "CONVEYOR" in kv:
                belt_val = int(kv["CONVEYOR"])
                with self.lock:
                    if not self.io["X3"]:
                        self.io["X2"] = belt_val
                print(f"[PLC CMD] Conveyor -> {'RUN' if belt_val else 'STOP'}")
            elif "TRIGGER" in line.upper():
                self.manual_trigger_requested.set()
                print("[PLC CMD] Manual trigger requested from remote dashboard.")

    def heartbeat_loop(self, conn: socket.socket, conn_closed: threading.Event):
        hb = 0
        while not self.stop_event.is_set() and not conn_closed.is_set():
            hb = 1 - hb
            with self.lock:
                self.io["M0"] = hb
                belt = self.io["X2"]
                estop = self.io["X3"]
                elapsed = time.monotonic() - self.last_pong_ts if self.last_pong_ts > 0 else 0.0
                if self.last_pong_ts > 0 and elapsed > 3.5 and not self.comm_alarm:
                    self.comm_alarm = True
                    self.io["X2"] = 0
                    print("[PLC ALARM] HEARTBEAT WATCHDOG TIMEOUT (>3.5s) -> Conveyor halted!")
            if not self.send_line(conn, f"PING,HB={hb},X2={belt},X3={estop}"):
                conn_closed.set()
                break
            conn_closed.wait(1.0)

    def run_trigger_cycle(self, conn: socket.socket):
        with self.lock:
            if self.io["X3"] == 1:
                return
            if self.io["Y3"] == 1:
                print("[PLC INTERLOCK] Vision PC BUSY (Y3=1) -> Skipping trigger to prevent overrun.")
                return
            self.product_id += 1
            pid = self.product_id
            self.io["X0"] = 1
            self.io["X1"] = 1
            self.io["Y0"] = 0
            self.io["Y1"] = 0
            self.pending_trigger_id = pid
            self.pending_trigger_ts = time.perf_counter()
            self.last_result = None
            self.result_event.clear()

        ts_ms = int(time.time() * 1000)
        msg = f"TRIGGER,ID={pid},TS={ts_ms},X0=1"
        print("-" * 72)
        print(f"[PLC -> VISION] {msg} | {self.format_io_strip()}")
        if not self.send_line(conn, msg):
            return

        # Wait for RESULT within industrial watchdog timeout
        got_res = self.result_event.wait(timeout=self.timeout_ms / 1000.0)
        if not got_res:
            with self.lock:
                self.io["X0"] = 0
                self.io["X1"] = 0
                self.io["Y0"] = 0
                self.io["Y1"] = 1  # Fail-safe pneumatic reject on vision timeout
                self.io["Y3"] = 0
            print(f"[PLC WATCHDOG] TIMEOUT >{self.timeout_ms:.0f}ms on #{pid} -> FAIL-SAFE REJECT [Y1=1]")
        else:
            res = self.last_result
            if res["status"] == "OK":
                print(
                    f"[PLC ACTUATOR] #{res['id']} PASS (OK) | Vision={res['cycle_ms']}ms | "
                    f"RTT={res['rtt_ms']:.2f}ms -> Gate Open [Y0=1]"
                )
            else:
                print(
                    f"[PLC ACTUATOR] #{res['id']} FAIL (NG: {res['defect']}) | Vision={res['cycle_ms']}ms | "
                    f"RTT={res['rtt_ms']:.2f}ms -> FIRE REJECT CYLINDER [Y1=1]"
                )

        # Hold output coil pulse for 120ms then reset actuator pulse
        time.sleep(0.12)
        with self.lock:
            self.io["Y0"] = 0
            self.io["Y1"] = 0
            self.io["X1"] = 0
            self.completed_cycles += 1

    def serve(self):
        print("=" * 72)
        print("INDUSTRIAL PLC SIMULATOR (TCP/IP FULL HANDSHAKE SERVER)")
        print(f"Listening on {self.host}:{self.port} | Cycle: {self.cycle_interval}s | Watchdog: {self.timeout_ms:.0f}ms")
        print("Protocol: PING/PONG Heartbeat + READY/BUSY Interlock + E-STOP + Fail-Safe Reject")
        print("=" * 72)

        srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        srv.bind((self.host, self.port))
        srv.listen(5)
        srv.settimeout(1.0)

        try:
            while not self.stop_event.is_set():
                try:
                    conn, addr = srv.accept()
                except socket.timeout:
                    continue

                print(f"\n[PLC] Vision PC connected from {addr}")
                with self.lock:
                    self.last_pong_ts = time.monotonic()
                    self.comm_alarm = False
                    self.io["Y2"] = 1
                    self.io["Y3"] = 0

                conn_closed = threading.Event()
                rx_thread = threading.Thread(target=self.receiver_loop, args=(conn, conn_closed), daemon=True)
                hb_thread = threading.Thread(target=self.heartbeat_loop, args=(conn, conn_closed), daemon=True)
                rx_thread.start()
                hb_thread.start()

                # Small settling delay for initial handshake
                time.sleep(0.35)
                next_trigger_at = time.monotonic()

                while not self.stop_event.is_set() and not conn_closed.is_set():
                    now = time.monotonic()
                    manual = self.manual_trigger_requested.is_set()
                    if manual:
                        self.manual_trigger_requested.clear()

                    with self.lock:
                        belt_on = (self.io["X2"] == 1 and self.io["X3"] == 0 and not self.comm_alarm)

                    if manual or (belt_on and now >= next_trigger_at):
                        self.run_trigger_cycle(conn)
                        next_trigger_at = time.monotonic() + self.cycle_interval
                        if self.max_cycles > 0 and self.completed_cycles >= self.max_cycles:
                            print(f"[PLC] Completed target {self.max_cycles} cycles. Stopping.")
                            self.stop_event.set()
                            break
                    else:
                        time.sleep(0.05)

                conn_closed.set()
                try:
                    conn.close()
                except OSError:
                    pass
                rx_thread.join(timeout=1.5)
                hb_thread.join(timeout=1.5)
                print("[PLC] Session ended. Waiting for next Vision PC connection...")

        except KeyboardInterrupt:
            print("\n[PLC] Stopped by user.")
        finally:
            self.stop_event.set()
            srv.close()
            print("[PLC] Socket server closed.")


def main():
    parser = argparse.ArgumentParser(description="Industrial PLC TCP/IP Full Handshake Simulator")
    parser.add_argument("--host", default=HOST)
    parser.add_argument("--port", type=int, default=PORT)
    parser.add_argument("--interval", type=float, default=1.6, help="Trigger interval in seconds")
    parser.add_argument("--timeout-ms", type=float, default=500.0, help="Vision watchdog timeout in ms")
    parser.add_argument("--max-cycles", type=int, default=0, help="Stop after N cycles (0 = infinite)")
    args = parser.parse_args()

    plc = IndustrialPlcServer(
        host=args.host,
        port=args.port,
        cycle_interval=args.interval,
        timeout_ms=args.timeout_ms,
        max_cycles=args.max_cycles,
    )
    plc.serve()


if __name__ == "__main__":
    main()
