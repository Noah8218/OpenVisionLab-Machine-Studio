# OpenVisionLab Machine Studio

**Test machine sequences and vision inspections on virtual equipment before commissioning.**

Machine Studio is a Windows application for machine simulation. The wheel bearing example shows when the rotary table indexes, when the camera triggers and how changing the input image affects the inspection result.

[![CI](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/actions/workflows/release-candidate.yml/badge.svg?branch=main)](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/actions/workflows/release-candidate.yml)
![Windows](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4) ![.NET](https://img.shields.io/badge/.NET-8-512BD4) [![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

English | [한국어](README.ko.md)

![The virtual rotary table carries a wheel bearing to the camera and the exit, then finishes one turn](docs/images/simulation-cycle.gif)

The table indexes in 90° increments. The camera captures the bearing at 90°, the station unloads it at 180° and the table stops at 360°. The sequence finished normally, but the bearing failed inspection (**1 NG**).

*Virtual equipment recorded in Machine Studio Community. Selected steps with motion at approximately 1.5× speed.*

[Equipment setup](#equipment-setup) · [Process and actions](#process-and-actions) · [Capture and inspection](#capture-and-inspection) · [Simulation](#simulation) · [Experiments and data](#experiments-and-data) · [Result analysis](#result-analysis)

## Try it in 3 steps

1. Clone `https://github.com/Noah8218/OpenVisionLab-Machine-Studio.git` and enter the repository directory.
2. [Build and run Machine Studio](#build-from-source).
3. Choose **File → Example library (5)… → Automotive · Wheel bearings** and save a copy. Open **File → Follow along… → Table return**. Choose **Run 1 cycle** and leave **Feed this one as an NG sample (NG path test)** unchecked in the confirmation dialog.

**Default image.** The result is **1 OK, 0 NG**. The **Table return** exercise passes when the station unloads an accepted bearing and the rotary axis stops at 360°.

**Second run, shown above.** Save the [AI-generated bearing PNG](docs/images/bearing-input.png). In **Vision Setup**, select the bearing camera. Choose **Vision · Link → Import image set… → Select files…**, select the PNG and save the recipe. Run one cycle again with the same inspection limits.

**Apply changes** updates the working recipe. **Save** writes it to disk. Start the cycle separately.

## What it does

Teach positions on multiple axes and review the move targets before applying changes. Save steps you use often as a process block and reuse them in another recipe.

Compare two runs of the same recipe. Check which signals held up a unit, how long each cycle took and where each product exited.

Open an example and select **File → Follow along…** to run the corresponding exercise.

| Example | What to check |
|---|---|
| Parcel dispatch | Trace a stalled parcel to a sensor fault, clear the alarm and restore delivery. |
| Board sorting | Check that a good board and a defective board leave by different exits. |
| IC packages | Reproduce a lead defect while the marking inspection still passes. |
| Terminal height | Compare the height maps of a normal terminal and a raised terminal. |
| Wheel bearings | Follow the table in 90° steps through inspection and discharge until it stops at 360°. |

## Equipment setup

![Wheel bearing station in Device Layout](docs/images/equipment-setup.png)

Find the rotary axis and the camera in **Device Layout**. Locate the load, inspection and discharge positions before running the sequence.

## Process and actions

![Sequence for a single turn of the bearing table](docs/images/process-and-actions.png)

In **Sequence Edit**, locate the four 90° indexing steps. The first positions the bearing for inspection and the second moves it to the unloading station. The last two return the empty fixture to the loading station.

For a recipe with axis moves, open **Build → Multi-axis teaching**. Edit a target and select **Review path** to compare the old and new values. To keep the move targets in existing steps, clear **Update linked move targets** and review the path again.

## Capture and inspection

![Bearing camera and the image acquired during the run](docs/images/capture-and-inspection.png)

After the cycle, open **Vision Setup** and select the bearing camera. Check the image used for inspection.

## Simulation

![The rotary table during one simulated cycle](docs/images/simulation.png)

**Completed normally** describes the sequence. The inspection result appears separately. On the second run the axis reaches 360°, but the rejected bearing causes the **Table return** exercise to fail.

## Experiments and data

![Camera variation settings in Run conditions](docs/images/experiments-and-data.png)

Check the camera source under **Run conditions**. Brightness and noise controls are disabled for an imported image set. Compare the original run with the imported image while keeping the sequence and inspection limits fixed.

## Result analysis

![Recorded inspection of one wheel bearing](docs/images/result-analysis.png)

Open **View results → Products** and select the rejected bearing. The defect area shown below the table is **1,344.75 mm²**, above the **2 mm²** rejection limit. Open **Captured images** to review the image used for inspection.

The example counts dark regions in the image as defects. The calculated area cannot establish the size of a physical defect.

The [user guide](docs/USER_GUIDE.md) covers the virtual inspection and its simulated camera data.

## Works with OpenVisionLab

The [inspection module example](examples/InspectionSdk/README.md) runs a separate program to measure the mean brightness of a Mono8 image and returns its judgment to a virtual camera.

Machine Studio is part of the OpenVisionLab machine-vision tool family. The
built-in inspection example runs locally using Machine Studio.

## Build from source

Requirements are Windows 10 or later, the .NET 8 SDK and Git. Visual Studio
users can open `OpenVisionLab.MachineStudio.sln` and select
`OpenVisionLab.MachineStudio` as the startup project.

From the repository root, run the following commands.

```powershell
dotnet build OpenVisionLab.MachineStudio.sln -c Release
dotnet run --project src/OpenVisionLab.MachineStudio/OpenVisionLab.MachineStudio.csproj -c Release --no-build
```

Build the whole solution to place 14 modules and their examples beside the application in `Modules`. For a standalone folder, run `./scripts/build-community.ps1 -OutputRoot D:\Work\MachineStudio` with a new destination.

**Conveyor timing**

Open the conveyor inspection example and choose **Run one cycle and record timing**. Watch the current step change, then open the timing chart to compare signal transitions. In the live I/O panel, force a virtual input on and release it before the next run. To check axis travel, select the virtual axis, move it home, set the jog distance and choose **JOG +**.

**Sharing a recipe**

Choose **File → Save recipe file or share package…** and select **Share package**. The `.ovmachinepack` file includes the recipe, its revision history and the project images and height maps they reference. Open it with **File → Open recipe file or share package…** and choose a parent folder. Machine Studio verifies the files and opens an editable copy in a new subfolder. Reconnect external sample folders and install any required inspection programs and modules separately.

## Documentation

[User guide](docs/USER_GUIDE.md)

Current version: `v0.5.0` · [Changelog](CHANGELOG.md)

Download the Windows x64 ZIP for 0.5.0 from [GitHub Releases](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/releases), extract it and run `OpenVisionLab.MachineStudio.exe`.

## Development status

Connect an industrial specimen library separately. Only share material you have permission to distribute. Install trusted modules only. They run with the application’s permissions.

Machine Studio is an actively developed environment for hardware-free
simulation. Its intended use is checking simulated sequences and inspection
flow. Production equipment control, safety functions, calibrated physical
simulation and production inspection are outside this scope.

## Part of OpenVisionLab

| Project | What it does |
| --- | --- |
| [2D Workbench](https://github.com/Noah8218/OpenVisionLab) | Rule-based 2D inspection recipes |
| [3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio) | 3D teaching, thickness and warpage |
| [Labeling Studio](https://github.com/Noah8218/OpenVisionLab-Labeling-Studio) | Labeling, training and model comparison |
| [Machine Studio](https://github.com/Noah8218/OpenVisionLab-Machine-Studio) | Machine simulation before hardware |
| [Vision SDK](https://github.com/Noah8218/OpenVisionLab-Vision-SDK) | Shared C# inspection library |

## Contributing and licensing

Follow the [contribution guide](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/CONTRIBUTING.md).
For UI reports, include the version, reproduction steps, layout and display
scaling. Remove customer data and credentials from shared projects.

[Support](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/SUPPORT.md) · [Security reporting](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/SECURITY.md) · [Code of conduct](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/CODE_OF_CONDUCT.md)

Machine Studio is available under the [MIT License](LICENSE). See
[NOTICE](NOTICE), [third-party notices](THIRD-PARTY-NOTICES.md) and
[asset provenance](ASSET-PROVENANCE.json) for attribution. The project is
vendor-neutral and is not affiliated with an equipment manufacturer. The
application bundles the Pretendard interface font under the SIL Open Font
License 1.1.
