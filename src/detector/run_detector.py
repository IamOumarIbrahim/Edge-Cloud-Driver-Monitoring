#!/usr/bin/env python3
"""
YOLO driver-monitoring detector backend for the Glide Dashboard.

Protocol (stdin -> stdout):
- On startup: loads the YOLO .pt model, prints "READY <device> <classes>" to stdout, flushes.
- Loop: reads exactly (width * height * 4) raw BGRA bytes from stdin.
  - On EOF: writes "drowsy=0 distracted=0" to state file and exits cleanly.
  - Runs YOLO inference on the frame, maps detected classes to drowsy/distracted,
    atomically updates state.txt, and prints "OK drowsy=<0|1> distracted=<0|1> ..." to stdout.
"""

from __future__ import annotations

import argparse
import os
import sys
import time
from pathlib import Path

import numpy as np
import torch
from ultralytics import YOLO

DROWSY_CLASSES = {"yawning", "hand_over_mouth", "hand-over-mouth", "drowsy", "eyes_closed"}
DISTRACTED_CLASSES = {"drinking", "phone_use", "phone-use", "phone", "distracted"}


def write_state_atomic(state_path: Path, drowsy: int, distracted: int) -> None:
    state_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = state_path.with_suffix(".tmp")
    tmp_path.write_text(f"drowsy={drowsy} distracted={distracted}\n", encoding="utf-8")
    os.replace(tmp_path, state_path)


def read_exact(stream, nbytes: int) -> bytes | None:
    chunks = []
    remaining = nbytes
    while remaining > 0:
        chunk = stream.read(remaining)
        if not chunk:
            return None
        chunks.append(chunk)
        remaining -= len(chunk)
    return b"".join(chunks)


def main() -> int:
    parser = argparse.ArgumentParser(description="Run YOLO inference on raw BGRA frames from stdin.")
    parser.add_argument("--model", required=True, help="Path to YOLO .pt weights file")
    parser.add_argument("--state", required=True, help="Path to runtime state.txt")
    parser.add_argument("--width", type=int, default=960, help="Input BGRA frame width")
    parser.add_argument("--height", type=int, default=540, help="Input BGRA frame height")
    parser.add_argument("--conf", type=float, default=0.35, help="Confidence threshold")
    parser.add_argument("--imgsz", type=int, default=640, help="YOLO inference image size")
    parser.add_argument("--hold-sec", type=float, default=0.8, help="Seconds to hold an active state")
    args = parser.parse_args()

    model_path = Path(args.model)
    state_path = Path(args.state)

    if not model_path.is_file():
        print(f"ERROR Model file not found: {model_path}", flush=True)
        return 1

    device = "0" if torch.cuda.is_available() else "cpu"
    try:
        model = YOLO(str(model_path))
        # Warm up on a blank frame so the first live frame is fast
        dummy = np.zeros((args.height, args.width, 3), dtype=np.uint8)
        model.predict(dummy, imgsz=args.imgsz, conf=args.conf, device=device, verbose=False)
    except Exception as exc:
        if device != "cpu":
            device = "cpu"
            try:
                model = YOLO(str(model_path))
                dummy = np.zeros((args.height, args.width, 3), dtype=np.uint8)
                model.predict(dummy, imgsz=args.imgsz, conf=args.conf, device=device, verbose=False)
            except Exception as cpu_exc:
                print(f"ERROR Failed to load model: {cpu_exc}", flush=True)
                return 1
        else:
            print(f"ERROR Failed to load model: {exc}", flush=True)
            return 1

    names = model.names if isinstance(model.names, dict) else dict(enumerate(model.names))
    class_list = ",".join(str(v) for _, v in sorted(names.items()))
    write_state_atomic(state_path, 0, 0)
    print(f"READY device={device} classes={class_list}", flush=True)

    frame_bytes = args.width * args.height * 4
    stdin_buf = sys.stdin.buffer

    last_drowsy_ts = 0.0
    last_distracted_ts = 0.0

    try:
        while True:
            raw = read_exact(stdin_buf, frame_bytes)
            if raw is None:
                break

            bgra = np.frombuffer(raw, dtype=np.uint8).reshape((args.height, args.width, 4))
            bgr = np.ascontiguousarray(bgra[:, :, :3])

            results = model.predict(
                bgr,
                imgsz=args.imgsz,
                conf=args.conf,
                device=device,
                verbose=False,
            )

            now = time.monotonic()
            detected_labels: list[str] = []
            if results and results[0].boxes is not None and len(results[0].boxes) > 0:
                cls_ids = results[0].boxes.cls.tolist()
                confs = results[0].boxes.conf.tolist()
                for cid, conf in zip(cls_ids, confs):
                    label = str(names.get(int(cid), str(int(cid)))).strip().lower()
                    detected_labels.append(f"{label}:{conf:.2f}")
                    if label in DROWSY_CLASSES:
                        last_drowsy_ts = now
                    elif label in DISTRACTED_CLASSES:
                        last_distracted_ts = now

            drowsy = 1 if (now - last_drowsy_ts) <= args.hold_sec and last_drowsy_ts > 0 else 0
            distracted = 1 if (now - last_distracted_ts) <= args.hold_sec and last_distracted_ts > 0 else 0

            write_state_atomic(state_path, drowsy, distracted)
            det_str = ",".join(detected_labels) if detected_labels else "none"
            print(f"OK drowsy={drowsy} distracted={distracted} det={det_str}", flush=True)
    finally:
        try:
            write_state_atomic(state_path, 0, 0)
        except Exception:
            pass

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
