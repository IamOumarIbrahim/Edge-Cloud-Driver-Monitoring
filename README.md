<h1 align="center">Edge-Cloud Driver Monitoring with Improved User Experience</h1>

## Overview
Drowsiness and distraction cause accidents, drivers disable or circumvent driver monitoring systems if the user experience (UX) needs are not met, putting lives at risk. Taking into account the tired working person, several improvements in these systems can be done to better fit the target audience.

## Deliverables
1. A dataset curated on videos that we record in-cabin 
2. Multi-modal alert designs and voice command assets 
3. Object detection model’s weights trained on public datasets and ours
4. Edge deployment on Raspberry Pi 5 
5. Reports on drowsiness and distraction detection, UX and edge performance 
6. Modern web driver analytics dashboard & full open-source repository


---

<div align="center">

![Live Demo](Images/Demo.gif)

***Caption: Live Glide dashboard demo running real-time YOLO11n driver monitoring***

</div>

![System Block](Images/SystemBlock.png)

<p align="center"><em><strong>Caption: System Block diagram split into three stages. Pre-deployment, Real-time And post-session pipelines.</strong></em></p>

![Hardware](Images/Hardware.png)

<p align="center"><em><strong>Caption: Hardware components used</strong></em></p>

<div align="center">

![Example](Images/Example.png)

***Caption: Preliminary results from our dataset***

</div>

### Requirements (Linux)

```bash
sudo pacman -S dotnet-sdk ffmpeg pipewire sound-theme-freedesktop
```

The Avalonia and icon packages download automatically on the first run.

### Run

```bash
cd src/Dashboard
dotnet run
```

Needs a webcam. Tested on Arch-based Linux only.

## Project Structure

```text
./
├── .gitignore
├── Images/
│   ├── Demo.gif
│   ├── Example.png
│   ├── Hardware.png
│   └── SystemBlock.png
├── model/
│   └── weights/
│       └── dms_eval_weights/
├── src/
│   ├── Dashboard/          # Avalonia C# desktop UI (Glide)
│   │   ├── Startup/
│   │   ├── Dashboard.csproj
│   │   ├── DashboardWindow.axaml(.cs)
│   │   ├── MainWindow.axaml(.cs)
│   │   └── videos/         # Saved event clips
│   ├── detector/           # Python YOLO inference backend
│   │   ├── pyproject.toml
│   │   ├── run_detector.py
│   │   └── uv.lock
│   └── runtime/            # Live state.txt and results.csv
└── README.md
```
## Authors

**Supervisor:** Dr. Mohamad Khairi Bin Ishak

**Group:** 34

| Name | Student ID |
| :--- | :--- |
| Oumar Mamoun Ibrahim | U22200741 |
| Abdullah Jafar Abdelhamid | U23101327 |
| Faris Munadhil Ahmed Alagha | U23104246 |
| Mohamed Ahmed Saad Khafagy | U20101649 |

