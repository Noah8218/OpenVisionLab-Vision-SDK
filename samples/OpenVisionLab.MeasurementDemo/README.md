# Vision2D measurement demo

Run this .NET 8 sample on Windows x64. Choose an exact `OpenVisionLab.Vision2D` package version that includes `CaliperEdgePairSelection.Select`, `CornerTool.Configure`, and `PlanarCalibrationTeaching.Teach`. Use a NuGet feed with that version and its dependencies.

Open PowerShell in this sample folder and run:

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$version = Read-Host 'Exact SDK package version'
$config = Read-Host 'Path to NuGet.Config for your feed'
dotnet restore --configfile $config "-p:SdkPackageVersion=$version"
dotnet run -c Release --no-restore "-p:SdkPackageVersion=$version" -- measurement-demo-output
```

Open the `*-overlay.png` files in the output folder. Each overlay has a grayscale input alongside it. The optional last argument selects a different output folder. Running again in the same folder replaces the demo files.

| Overlay | Expected output |
| --- | --- |
| `normal-overlay.png` | 20 px / 10 mm |
| `wide-overlay.png` | 24 px / 12 mm |
| `missing-overlay.png` | Left wall observed. `NoSupportedPair` with null width and intersections. |
| `corner-4-overlay.png`, `corner-12-overlay.png` | 4 and 12 points on the same `corner.png` input. |
| `calibration-overlay.png` | 63 working-plane sites, the valid pixel hull, and fit residuals. |

Slot overlays mark left stations in cyan, right stations in orange and returned section intersections in yellow. `results.json` contains the measured coordinates, the four tilted calibration views, the working-plane correspondences, and the fitted model. Its image paths are relative to the output folder.

[Program.cs](Program.cs) generates all inputs. The dot grid illustrates the known correspondences passed to the SDK. The sample measures millimeters between the returned slot intersections using that synthetic working plane.
