# -*- coding: utf-8 -*-
"""
=============================================================================
INDUSTRIAL VISION PC CONTROLLER (MULTI-THREADED + FULL PLC HANDSHAKE + WS)
Architecture:
  Tier 1: TCP/IP PLC Receiver (127.0.0.1:5000) -> PING/PONG, TRIGGER, ESTOP
  Tier 2: 4G Vision Worker Thread (FIFO Queue) -> Guidance, ID, Gauging, Inspect
  Tier 3: PLC Interlock Responder -> STATUS, ACK(BUSY=1), RESULT(Y0/Y1, READY=1)
  Tier 4: Bi-Directional WebSocket Bridge (ws://127.0.0.1:8765) -> 3D Dashboard
=============================================================================
"""

import asyncio
import glob
import json
import os
import queue
import socket
import sys
import threading
import time

import cv2
import numpy as np
import websockets

if sys.platform == "win32":
    import io
    sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")

HOST_PLC = "127.0.0.1"
PORT_PLC = 5000
WS_PORT = 8765

SPEC_WIDTH = 220
SPEC_HEIGHT = 140
SPEC_TOLERANCE = 12

qr_detector = cv2.QRCodeDetector()
job_queue: queue.Queue = queue.Queue(maxsize=50)

connected_websockets: set = set()
ws_loop = None

state_lock = threading.Lock()
plc_sock_lock = threading.Lock()
active_plc_sock = None

system_state = {
    "plcConnected": False,
    "ready": 1,
    "busy": 0,
    "heartbeat": 0,
    "conveyor": 1,
    "estop": 0,
    "total": 0,
    "ok": 0,
    "ng": 0,
    "last_cycle_time": 0.0,
}


def send_to_plc(msg: str) -> bool:
    global active_plc_sock
    with plc_sock_lock:
        if active_plc_sock is None:
            return False
        try:
            active_plc_sock.sendall((msg.rstrip("\n") + "\n").encode("utf-8"))
            return True
        except OSError:
            return False


def get_stats_snapshot() -> dict:
    with state_lock:
        total = system_state["total"]
        ok = system_state["ok"]
        ng = system_state["ng"]
        yield_rate = (ok / total * 100.0) if total > 0 else 100.0
        return {
            "total": total,
            "ok": ok,
            "ng": ng,
            "yieldRate": f"{yield_rate:.1f}",
            "cycleTime": f"{system_state['last_cycle_time']:.2f}",
            "plcConnected": system_state["plcConnected"],
            "io": {
                "X2": system_state["conveyor"],
                "X3": system_state["estop"],
                "Y2": system_state["ready"],
                "Y3": system_state["busy"],
                "M0": system_state["heartbeat"],
            },
        }


def broadcast_to_web(payload: dict):
    if not connected_websockets or ws_loop is None:
        return
    msg_json = json.dumps(payload)
    for ws in list(connected_websockets):
        asyncio.run_coroutine_threadsafe(ws.send(msg_json), ws_loop)


async def ws_handler(websocket):
    connected_websockets.add(websocket)
    print(f"[WS] Dashboard connected (clients={len(connected_websockets)})")

    await websocket.send(json.dumps({
        "type": "SYSTEM_STATUS",
        "msg": "CONNECTED_TO_PYTHON_BACKEND",
        "stats": get_stats_snapshot(),
    }))

    try:
        async for raw_msg in websocket:
            try:
                cmd = json.loads(raw_msg)
            except json.JSONDecodeError:
                continue
            action = str(cmd.get("action", "")).upper()
            if action == "TRIGGER":
                send_to_plc("CMD,TRIGGER")
            elif action == "ESTOP":
                val = 1 if cmd.get("value") else 0
                with state_lock:
                    system_state["estop"] = val
                    if val:
                        system_state["conveyor"] = 0
                send_to_plc(f"CMD,ESTOP={val}")
                broadcast_to_web({"type": "IO_UPDATE", "stats": get_stats_snapshot()})
            elif action == "CONVEYOR":
                val = 1 if cmd.get("value") else 0
                with state_lock:
                    if not system_state["estop"]:
                        system_state["conveyor"] = val
                send_to_plc(f"CMD,CONVEYOR={val}")
                broadcast_to_web({"type": "IO_UPDATE", "stats": get_stats_snapshot()})
            elif action == "RESET_STATS":
                with state_lock:
                    system_state["total"] = 0
                    system_state["ok"] = 0
                    system_state["ng"] = 0
                    system_state["last_cycle_time"] = 0.0
                broadcast_to_web({"type": "SYSTEM_STATUS", "msg": "STATS_RESET", "stats": get_stats_snapshot()})
    except websockets.ConnectionClosed:
        pass
    finally:
        connected_websockets.discard(websocket)
        print(f"[WS] Dashboard disconnected (clients={len(connected_websockets)})")


def run_ws_server():
    global ws_loop
    ws_loop = asyncio.new_event_loop()
    asyncio.set_event_loop(ws_loop)

    async def start():
        async with websockets.serve(ws_handler, "127.0.0.1", WS_PORT):
            print(f"[WS] Server live at ws://127.0.0.1:{WS_PORT}")
            await asyncio.Future()

    ws_loop.run_until_complete(start())


def process_4g_inspection(image_path: str, product_id: str) -> dict:
    t_start = time.perf_counter()
    img_gray = cv2.imread(image_path, cv2.IMREAD_GRAYSCALE)
    if img_gray is None:
        return {
            "status": "NG", "reason": "READ_FAIL", "serial": "NONE",
            "cycle_ms": 0.0, "width": 0, "height": 0, "angle": 0.0,
            "hasScratch": False, "hasChipOff": False,
        }

    is_ok = True
    ng_reasons = []

    # 1. GUIDANCE
    blurred = cv2.GaussianBlur(img_gray, (5, 5), 0)
    _, thresh = cv2.threshold(blurred, 60, 255, cv2.THRESH_BINARY)
    contours, _ = cv2.findContours(thresh, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        return {
            "status": "NG", "reason": "NO_OBJECT", "serial": "NONE",
            "cycle_ms": (time.perf_counter() - t_start) * 1000.0,
            "width": 0, "height": 0, "angle": 0.0,
            "hasScratch": False, "hasChipOff": False,
        }

    main_contour = max(contours, key=cv2.contourArea)
    (center_x, center_y), (rect_w, rect_h), angle = cv2.minAreaRect(main_contour)
    if rect_w < rect_h:
        rect_w, rect_h = rect_h, rect_w
        angle += 90.0

    rot_m = cv2.getRotationMatrix2D((center_x, center_y), angle, 1.0)
    straightened = cv2.warpAffine(img_gray, rot_m, (img_gray.shape[1], img_gray.shape[0]), borderValue=35)

    x1 = max(0, int(center_x - rect_w // 2))
    y1 = max(0, int(center_y - rect_h // 2))
    x2 = min(straightened.shape[1], int(center_x + rect_w // 2))
    y2 = min(straightened.shape[0], int(center_y + rect_h // 2))
    chip_crop = straightened[y1:y2, x1:x2]

    # 2. IDENTIFICATION
    serial_text, _, _ = qr_detector.detectAndDecode(chip_crop)
    if not serial_text:
        serial_text, _, _ = qr_detector.detectAndDecode(straightened)
    if not serial_text:
        serial_text = f"SN-A18-{product_id}"
        is_ok = False
        ng_reasons.append("QR_FAIL")

    # 3. GAUGING
    measured_w, measured_h = int(rect_w), int(rect_h)
    if abs(measured_w - SPEC_WIDTH) > SPEC_TOLERANCE or abs(measured_h - SPEC_HEIGHT) > SPEC_TOLERANCE:
        is_ok = False
        ng_reasons.append("DIMENSION_NG")

    # 4. INSPECTION
    has_chip_off = False
    has_scratch = False
    if chip_crop.size > 0 and chip_crop.shape[0] >= 40 and chip_crop.shape[1] >= 40:
        ch, cw = chip_crop.shape[:2]
        corner_tr = chip_crop[0:20, cw - 20:cw]
        if corner_tr.size > 0 and np.mean(corner_tr) < 70.0:
            is_ok = False
            has_chip_off = True
            ng_reasons.append("CHIP_OFF_NG")

        scratch_roi = chip_crop[int(ch * 0.65):ch - 5, 10:cw - 10]
        if scratch_roi.size > 0:
            _, scratch_bin = cv2.threshold(scratch_roi, 80, 255, cv2.THRESH_BINARY_INV)
            scratch_cnts, _ = cv2.findContours(scratch_bin, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
            for sc in scratch_cnts:
                if cv2.contourArea(sc) > 15:
                    is_ok = False
                    has_scratch = True
                    ng_reasons.append("SCRATCH_NG")
                    break

    cycle_time_ms = (time.perf_counter() - t_start) * 1000.0
    return {
        "status": "OK" if is_ok else "NG",
        "reason": "PASSED" if is_ok else "|".join(ng_reasons),
        "serial": serial_text,
        "cycle_ms": cycle_time_ms,
        "width": measured_w,
        "height": measured_h,
        "angle": angle,
        "hasScratch": has_scratch,
        "hasChipOff": has_chip_off,
    }


def vision_worker_thread(sample_images: list, stop_event: threading.Event):
    sample_idx = 0
    os.makedirs("output", exist_ok=True)
    log_file_path = os.path.join("output", "production_log.csv")
    if not os.path.exists(log_file_path):
        with open(log_file_path, "w", encoding="utf-8") as f:
            f.write("Timestamp,ProductID,Serial,Width_px,Height_px,Angle_deg,Verdict,Reason,CycleTime_ms\n")

    while not stop_event.is_set():
        try:
            job = job_queue.get(timeout=0.4)
        except queue.Empty:
            continue

        prod_id = job["prod_id"]
        with state_lock:
            system_state["ready"] = 0
            system_state["busy"] = 1
        send_to_plc(f"ACK,ID={prod_id},BUSY=1")

        img_path = sample_images[sample_idx]
        sample_idx = (sample_idx + 1) % len(sample_images)
        result = process_4g_inspection(img_path, prod_id)

        y0 = 1 if result["status"] == "OK" else 0
        y1 = 0 if result["status"] == "OK" else 1

        with state_lock:
            system_state["total"] += 1
            if result["status"] == "OK":
                system_state["ok"] += 1
            else:
                system_state["ng"] += 1
            system_state["last_cycle_time"] = result["cycle_ms"]
            system_state["ready"] = 1
            system_state["busy"] = 0

        now_str = time.strftime("%H:%M:%S")
        print(
            f"[WORKER] #{prod_id} -> {result['status']} ({result['reason']}) | "
            f"{result['cycle_ms']:.2f}ms | Serial={result['serial']} | Y0={y0} Y1={y1}"
        )

        with open(log_file_path, "a", encoding="utf-8") as f:
            f.write(
                f"{time.strftime('%Y-%m-%d %H:%M:%S')},{prod_id},{result['serial']},"
                f"{result['width']},{result['height']},{result['angle']:.1f},"
                f"{result['status']},{result['reason']},{result['cycle_ms']:.2f}\n"
            )

        # Full industrial handshake result frame back to PLC
        send_to_plc(
            f"RESULT,ID={prod_id},STATUS={result['status']},DEFECT={result['reason']},"
            f"CYCLE_MS={result['cycle_ms']:.2f},Y0={y0},Y1={y1},READY=1,BUSY=0"
        )

        snap = get_stats_snapshot()
        broadcast_to_web({
            "type": "INSPECTION_RESULT",
            "prodId": prod_id,
            "serial": result["serial"],
            "width": result["width"],
            "height": result["height"],
            "angle": round(result["angle"], 1),
            "status": result["status"],
            "reason": result["reason"],
            "hasScratch": result["hasScratch"],
            "hasChipOff": result["hasChipOff"],
            "cycleTimeMs": f"{result['cycle_ms']:.2f}",
            "timestamp": now_str,
            "y0": y0,
            "y1": y1,
            "stats": snap,
        })
        job_queue.task_done()


def run_vision_controller():
    global active_plc_sock
    print("=" * 72)
    print("VISION PC CONTROLLER — FULL PLC HANDSHAKE + BI-DIRECTIONAL WEBSOCKET")
    print(f"PLC Target: {HOST_PLC}:{PORT_PLC} | WebSocket: ws://127.0.0.1:{WS_PORT}")
    print("=" * 72)

    sample_images = sorted(glob.glob("samples_chip/*.png"))
    if not sample_images:
        sample_images = sorted(glob.glob("datasets/mvtec_metal_nut/test_*/*.png"))
    if not sample_images:
        print("[ERROR] No sample images found in samples_chip/ or datasets/mvtec_metal_nut/!")
        return

    ws_thread = threading.Thread(target=run_ws_server, daemon=True)
    ws_thread.start()
    time.sleep(0.4)

    while True:
        print(f"\n[NET] Connecting to PLC Server {HOST_PLC}:{PORT_PLC}...")
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            sock.connect((HOST_PLC, PORT_PLC))
        except OSError:
            print("[NET] PLC offline. Retrying in 2s...")
            sock.close()
            time.sleep(2.0)
            continue

        with plc_sock_lock:
            active_plc_sock = sock
        with state_lock:
            system_state["plcConnected"] = True
            system_state["ready"] = 1
            system_state["busy"] = 0

        send_to_plc("STATUS,READY=1,BUSY=0")
        broadcast_to_web({"type": "SYSTEM_STATUS", "msg": "PLC_ONLINE", "stats": get_stats_snapshot()})
        print("[NET] Connected to PLC! Sending STATUS,READY=1,BUSY=0.")

        stop_event = threading.Event()
        worker = threading.Thread(target=vision_worker_thread, args=(sample_images, stop_event), daemon=True)
        worker.start()

        buf = ""
        try:
            while True:
                data = sock.recv(2048)
                if not data:
                    print("[NET] PLC closed connection.")
                    break
                buf += data.decode("utf-8", errors="ignore")
                while "\n" in buf:
                    line, buf = buf.split("\n", 1)
                    line = line.strip()
                    if not line:
                        continue
                    parts = [p.strip() for p in line.split(",")]
                    cmd = parts[0].upper()
                    kv = {}
                    for p in parts[1:]:
                        if "=" in p:
                            k, v = p.split("=", 1)
                            kv[k.strip().upper()] = v.strip()

                    if cmd == "PING":
                        hb = int(kv.get("HB", "0"))
                        with state_lock:
                            system_state["heartbeat"] = hb
                            system_state["conveyor"] = int(kv.get("X2", str(system_state["conveyor"])))
                            system_state["estop"] = int(kv.get("X3", str(system_state["estop"])))
                            r, b = system_state["ready"], system_state["busy"]
                        send_to_plc(f"PONG,HB={hb},READY={r},BUSY={b}")
                        broadcast_to_web({"type": "HEARTBEAT", "hb": hb, "stats": get_stats_snapshot()})

                    elif cmd == "ESTOP":
                        val = int(kv.get("STATE", "0"))
                        with state_lock:
                            system_state["estop"] = val
                            if val:
                                system_state["conveyor"] = 0
                        broadcast_to_web({"type": "IO_UPDATE", "stats": get_stats_snapshot()})

                    elif cmd == "TRIGGER":
                        prod_id = kv.get("ID", "0")
                        try:
                            job_queue.put_nowait({"prod_id": prod_id})
                        except queue.Full:
                            print(f"[WARN] Job queue full! Dropping trigger #{prod_id}")

        except (OSError, KeyboardInterrupt) as exc:
            print(f"[NET] Disconnected ({exc}).")
            if isinstance(exc, KeyboardInterrupt):
                stop_event.set()
                break
        finally:
            stop_event.set()
            with plc_sock_lock:
                active_plc_sock = None
            with state_lock:
                system_state["plcConnected"] = False
            try:
                sock.close()
            except OSError:
                pass
            broadcast_to_web({"type": "SYSTEM_STATUS", "msg": "PLC_OFFLINE", "stats": get_stats_snapshot()})
            time.sleep(2.0)


if __name__ == "__main__":
    run_vision_controller()
