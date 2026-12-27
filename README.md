# ThermoTrack

ThermoTrack monitors PC temperatures and estimates how warm the CPU, GPU and storage drive could get in **5, 10 and 30 minutes** if the current workload continues.

[Windows releases](https://github.com/akashkumarbhukya/ThermoTrack/releases) · [Desktop source](Desktop/app) · [Tests](Desktop/tests) · [Dependencies and credits](Desktop/Dependencies.md)

**Windows x64 · C# · .NET 8 · Experimental alpha**

## Getting started

1. Open **Windows releases** above and select the Windows x64 preview.
2. Under **Assets**, download `ThermoTrack.exe`.
3. The preview is unsigned and requests administrator access to read hardware sensors. Only run it if you trust the source.
4. Open **Overview** for live graphs, **Forecasts** for estimates or **All sensors** to search readings and session ranges. Close the window to stop monitoring.

The single-file build includes the runtime and LibreHardwareMonitorLib. It runs without separate installations of Python, MATLAB or the LibreHardwareMonitor application. Some CPU sensors may require the PawnIO driver. Hardware support varies.

## What the app shows

- CPU, GPU and drive temperatures, GPU hotspot, RAM usage and the five busiest accessible CPU processes.
- Heating rates and estimates of when a component might reach its configured critical temperature.
- Visual warnings, optional sounds and suggestions for reducing thermal load.

Processing is local. Recent samples stay in memory. ThermoTrack leaves shutdown and process control to the user.

## How the project evolved

### 1. Original computational mathematics project

The first version used LibreHardwareMonitor to read sensors, Python to collect data, MATLAB to analyse it and a browser dashboard to display results. The earlier implementations remain under [CBP](CBP/).

![Original Python, MATLAB and browser architecture](Desktop/docs/original.webp)

### 2. How temperature forecasting works

The model fits a differential equation to recent temperature, load and power readings using least squares.

$$
\frac{dT}{dt}=\beta_0+\beta_1 L+\beta_2 P+\beta_3 T
$$

Here, T is temperature, L is utilization and P is power. For storage, the model uses drive activity and omits power. It needs at least 20 valid samples with changing temperature. The desktop version evaluates the constant-input solution when the model is stable and uses a linear trend as a fallback.

Bisection and Newton–Raphson estimate threshold crossing times for the thermal model. PCA, SVD, curve fitting and a separate thermal balance model provide supporting analysis.

![Numerical methods and forecast calculations](Desktop/docs/mathematics.webp)

### 3. Standalone Windows edition

The current edition combines collection, calculations and a Windows Forms dashboard in one process. It targets one sample per second, retains up to 300 samples, analyses the most recent 120 and plots up to 60.

![Windows x64 application architecture](Desktop/docs/windows.webp)

## Testing and limitations

[21 synthetic checks passed](Desktop/docs/synthetic-tests.txt), including a known heating curve, missing data and alert thresholds. The Windows interface, hardware compatibility, sound and real-world forecast accuracy still need validation. [Hardware validation record](Desktop/docs/validation.md)

Changes in workload or cooling can change the outcome. The fit score describes historical data. It does not measure forecast accuracy. Alert thresholds are prototype settings and may differ from manufacturer limits.

## Build from source

With the .NET 8 SDK installed, run these commands from the repository root.

```powershell
dotnet run --project Desktop/tests
dotnet publish Desktop/app -c Release -o publish
```

The Windows x64 executable is written to `publish/ThermoTrack.exe`. The older build instructions and scripts under CBP apply to earlier editions.
