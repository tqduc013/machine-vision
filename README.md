# Machine Vision & PC Control

An automated optical inspection (AOI) prototype by **Trần Quang Đức**. It combines an OpenCV inspection pipeline, a C# operator station, and a simulated PLC conveyor that routes failed parts to a reject bin.

[Interactive portfolio](https://tqduc013.github.io/machine-vision/) · [Tiếng Việt](README_vi.md) · [Run locally](#run-locally) · [Benchmark](#benchmark)

Open the portfolio in [Tiếng Việt](https://tqduc013.github.io/machine-vision/?lang=vi), [English](https://tqduc013.github.io/machine-vision/?lang=en), [简体中文](https://tqduc013.github.io/machine-vision/?lang=zh), [한국어](https://tqduc013.github.io/machine-vision/?lang=ko) or [日本語](https://tqduc013.github.io/machine-vision/?lang=ja). The language menu applies to both simulators and keeps the current inspection running.

## Interactive 3D workbenches

Two Three.js browser demos with a Blender 4.x inspired workspace, adjustable camera views, viewport shading, and scene controls.

| Optical Lighting Lab | PLC Inspection Station |
| --- | --- |
| [![Optical workbench and monochrome sensor feed](docs/lighting-lab.webp)](https://tqduc013.github.io/machine-vision/lighting_simulator.html) | [![Conveyor, camera feed, and PLC I/O panel](docs/plc-station.webp)](https://tqduc013.github.io/machine-vision/pc_control_dashboard.html) |
| Compare backlight, darkfield, coaxial, dome, and hybrid lighting. Try the wrong-light preset and watch the simulated camera image, histogram, and scanline profile change. | Run the conveyor, trigger an inspection, and follow the OK/NG decision, I/O transitions, and pneumatic reject sequence. Toggle the simulated emergency stop to see the interlock. |

## Inspection playground

Try the [Metal Nut viewer](https://tqduc013.github.io/machine-vision/#inspection). Turn on the heatmap and adjust the rejection threshold to see how many good parts get rejected and how many defects slip through. The slider starts at an illustrative threshold of 0.480.

The viewer uses precomputed [Python scores](src/06_mvtec_metal_nut_anomaly_benchmark.py) from 20 reference images and 75 test images. Each patch combines grayscale, gradient and saturation features. The image score averages the 13 largest nearest-neighbor distances across 441 patches. The heatmap shows local differences, including normal variation along edges.

## Engineering highlights

| Component | What it demonstrates |
| --- | --- |
| [Classical vision pipeline](src/02_full_4g_pipeline_inspector.py) | Align a rotated chip, decode its QR serial, measure its dimensions, and flag scratches or chipped corners. |
| [C# operator station](src/PCControlApp) | .NET 8 WPF and MVVM with OpenCvSharp, inspection overlays, cycle time, yield, and an asynchronous [TCP PLC client](src/PCControlApp/Services/PlcTcpClient.cs). |
| [PLC handshake simulator](src/03_plc_simulator.py) | Heartbeat, READY/BUSY interlocks, trigger and result messages, and simulated emergency stop over a line based TCP protocol. |
| [Anomaly detection](docs/MVTEC_METAL_NUT_CASE_STUDY.md) | Metal Nut inspection with a patch feature memory bank. The [ONNX Runtime integration](src/PCControlApp/VisionEngine/OnnxAnomalyInspector.cs) produces anomaly heatmaps from patch distances. |

## Run locally

Run these commands from the repository root.

### Browser workbenches

```sh
python -m http.server 8000 --bind 127.0.0.1
```

Open the [local portfolio](http://127.0.0.1:8000/). The 3D simulators need WebGL and internet access to load Three.js from the CDN. The public PLC Station runs in simulation mode. The local version can connect to the Python controller.

To regenerate the viewer scores after changing the dataset or feature extraction, run

```sh
python -m pip install opencv-python numpy matplotlib
python src/06_mvtec_metal_nut_anomaly_benchmark.py --portfolio
```

### PLC handshake with the Python controller

```sh
python -m pip install opencv-python numpy websockets
```

Run each command in its own terminal. The controller connects to the PLC simulator on TCP port 5000 and sends inspection events to the PLC Station through WebSocket port 8765. Keep the local HTTP server running and open the PLC Station to see the events.

```sh
# Terminal 1
python src/03_plc_simulator.py

# Terminal 2
python src/04_vision_pc_controller.py
```

### C# operator station and benchmark

Use Windows with the .NET 8 SDK.

```powershell
dotnet run --project src/PCControlApp/PCControlApp.csproj
dotnet run --project src/VisionBenchmark/VisionBenchmark.csproj
```

## Benchmark

The recorded C# benchmark ran **2,000 Metal Nut inspections** in 61.98 seconds. It times the classical inspector on local images, including the creation and disposal of the annotated output.

| Metric | Recorded result |
| --- | ---: |
| Throughput | 32.3 frames/s |
| Mean cycle time | 30.96 ms |
| P99 cycle time | 41.50 ms |
| Working set at cycle 500 / 2,000 | 60.32 / 59.50 MB |

See the [Python Metal Nut comparison chart](docs/mvtec_metal_nut_anomaly_benchmark.png) and the [C# benchmark report](docs/STRESS_TEST_REPORT.md) for the underlying results.

## License

[MIT](LICENSE)
