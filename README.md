# OpenVisionLab Vision SDK

**English** · [한국어](README.ko.md)

A C# and OpenCvSharp library for machine vision. You can call the algorithms used by the OpenVisionLab 2D workbench directly from your own application. The 3D tools work with height maps and XYZ point clouds.

<a href="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-en.gif"><img src="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-en.gif" width="360" alt="PCB blob filtering, edge-based matching and other inspections, including 3D step height"></a>

[GIF image and data credits](https://github.com/Noah8218/Noah8218/blob/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-inspection-credits.md) · [Run the examples](#run-the-photo-examples) · [OpenVisionLab 2D](https://github.com/Noah8218/OpenVisionLab)

## Edge detection and line fitting

These two results come from the same Raspberry Pi photo. Canny picks up the USB lettering, solder pads and the connector edges. To fit just the two facing edges of the metal connectors, the example searches two strips of the photo. Cyan dots are the edge points used in the fit. Yellow lines run through them.

<a href="samples/OpenVisionLab.PhotoEdges/edges.png"><img src="samples/OpenVisionLab.PhotoEdges/edges.png" width="320" alt="Canny edge map with the USB lettering and outlines of the connectors in white"></a>
<a href="samples/OpenVisionLab.PhotoEdges/lines.png"><img src="samples/OpenVisionLab.PhotoEdges/lines.png" width="320" alt="Two yellow fitted lines and their cyan support points on the connector edges"></a>

The caliper sampled 15 positions per strip and used 14 points for each line. Both tools read the same grayscale input.

[Input photo](samples/OpenVisionLab.PhotoEdges/input.png) · [Run the example](samples/OpenVisionLab.PhotoEdges/README.md) · [Calling code](samples/OpenVisionLab.PhotoEdges/Program.cs) · [SDK Canny code](src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeDetectionTool.cs) · [Line fitting](src/OpenVisionLab.Vision2D/OpenCV/Tool/RotatedCaliperTool.cs)

## Edge-based template matching

The template is a crop of one inductor on an Xbox One motherboard. After a 17° rotation of the photo, the matcher found it at **16.96°** with a score of **99.0/100**. Digitally masking part of the inductor brought the score below the cutoff of 63, so the matcher returned no position.

<img src="docs/images/pcb-edge-match.png" width="400" alt="Green SDK edge points over the matched inductor on the rotated Xbox motherboard photo">

[Template](samples/OpenVisionLab.PhotoMatching/images/inductor.png) · [Occluded input](samples/OpenVisionLab.PhotoMatching/images/covered.png) · [Run the example](samples/OpenVisionLab.PhotoMatching/README.md) · [Calling code](samples/OpenVisionLab.PhotoMatching/Program.cs) · [Match scoring](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/blob/3212bf43a8a5f7fe9f707f22eb0f32f1d55eaf0a/src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeBasedTemplateMatchingTool.cs#L1941)

## Blob filtering

The bright patch on a solder pad covers **393 px²**. The bright strip on a nearby IC lead covers **394 px²**. Both pass the same area filter.

<img src="docs/images/blob-pad-lead-en.png" width="400" alt="Side-by-side details of a solder pad and an IC lead with bright areas of 393 and 394 square pixels">

Thresholding this region yields 161 components. The area filter keeps 32 in the 300–2,000 px² range. Adding limits on fill fraction and eccentricity leaves five. One of the six hand-marked pads also drops out because its highlight falls below the fill threshold.

[Input photo](samples/OpenVisionLab.PhotoBlobs/pcb2-0939.jpg) · [Run the example and see image credits](samples/OpenVisionLab.PhotoBlobs/README.md) · [Filter settings](samples/OpenVisionLab.PhotoBlobs/Program.cs) · [Blob implementation](src/OpenVisionLab.Vision2D.Blob/BlobTool.cs)

Photo from [VisA](https://registry.opendata.aws/visa/) by Yang Zou and colleagues. The two details were cropped, enlarged and annotated. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)

<a id="clone-and-develop-on-another-pc"></a>
<a id="run-the-photo-examples"></a>

## Run the photo examples

Source version **3.4.2**. The [downloadable GitHub packages](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/releases/tag/v3.3.0-rc.2) are from 3.3.0-rc.2. Build the 3.4.2 packages from this checkout for these examples. [Changelog](CHANGELOG.md)

On Windows x64, use PowerShell 7 and [.NET SDK 8.0.423](global.json). Run these commands from the repository root with nuget.org enabled for dependencies. Windows Server also needs Media Foundation for the bundled OpenCV runtime.

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$feed = Join-Path $PWD 'artifacts/packages'
$project = 'samples/OpenVisionLab.PhotoEdges/OpenVisionLab.PhotoEdges.csproj'
dotnet pack OpenVisionLab.VisionSdk.sln -c Release -o "$feed"
if ($LASTEXITCODE -ne 0) { throw 'dotnet pack failed' }
dotnet restore $project "-p:RestoreAdditionalProjectSources=$feed"
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
dotnet run --project $project -c Release --no-restore
```

The default example reads the included board photo. Open `edges.png`, `lines.png` and `results.json` in `artifacts/photo-edges`. The matching and blob examples use the same package feed.

## Measure a slot

The [measurement demo](samples/OpenVisionLab.MeasurementDemo/README.md) generates its own grayscale images. Cyan points mark the left wall, orange points mark the right, and the yellow line joins the two points where the width was measured.

| Both walls found | Right wall missing |
| --- | --- |
| ![Nine points on each wall and a yellow line measuring 20 pixels across the slot](docs/images/measurement-slot-normal.png) | ![Nine points on the left wall, no points on the right, and no width measurement](docs/images/measurement-slot-missing.png) |
| 20 px, or 10 mm on the demo’s calibrated plane | `NoSupportedPair`. The width is `null`. |

The wider slot measures 24 px (12 mm). Both millimeter values come from a synthetic calibration grid. For a physical part, pass the known target coordinates and their observed image positions to `PlanarCalibrationTeaching.Teach` to calibrate your working plane. [Planar calibration](src/OpenVisionLab.Vision2D/README.md#teach-a-planar-calibration-and-measure-in-millimeters)

Run the [measurement demo](samples/OpenVisionLab.MeasurementDemo/README.md) using the same local feed for the slot overlays, corner detections and measured coordinates in `results.json`.


```powershell
$demo = 'samples/OpenVisionLab.MeasurementDemo/OpenVisionLab.MeasurementDemo.csproj'
dotnet restore $demo -p:SdkPackageVersion=3.4.2 "-p:RestoreAdditionalProjectSources=$feed"
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
dotnet run --project $demo -c Release --no-restore -p:SdkPackageVersion=3.4.2 -- artifacts/measurement-demo
```

<a id="2d-quick-start"></a>

### How the width is calculated

`RotatedCaliperTool.Measure` locates each wall. `CaliperEdgePairSelection.Select`, added in 3.4.0, uses those edges to measure the width. In this excerpt, `leftSettings` and `rightSettings` define the scans on each side. `sectionCenter` and `sectionDirection` define where to measure, from left to right in the input image. [Complete C# example](samples/OpenVisionLab.MeasurementDemo/Program.cs)

```csharp
var left = RotatedCaliperTool.Measure(image, leftSettings);
var right = RotatedCaliperTool.Measure(image, rightSettings);

var pair = CaliperEdgePairSelection.Select(
    new[] { left }, new[] { right }, sectionCenter, sectionDirection,
    maximumParallelAngleDegrees: 3, maximumSupportDistancePx: 2, equivalentIntersectionPx: 0.35);

double? widthPx = pair.Measurement?.WidthPx;
```

If there is more than one candidate on either side, pass the full lists to `Select`. Read `pair.Status` before applying a tolerance. `Ambiguous` means more than one distinct pair is plausible. `NoSupportedPair` means the observations do not support a pair at the chosen section. [Edge-pair selection](src/OpenVisionLab.Vision2D/README.md#choose-a-supported-edge-pair)

## Core capabilities

<a id="blobtool"></a>

| Module | What you can do with it |
| --- | --- |
| [Vision2D](src/OpenVisionLab.Vision2D/README.md) | Locate a template, fit a line or circle, measure edges and contours, read QR codes, or inspect a surface for spots and scratches. Both LineGauge and the rotated caliper are available. |
| [Vision2D.Blob](src/OpenVisionLab.Vision2D.Blob/README.md) | Find connected objects and filter them by area or shape. |
| [Vision3D](src/OpenVisionLab.Vision3D/README.md) | Measure step height and bead profiles on a height map, fit geometry to XYZ data, register surfaces and inspect mesh deviations. [3D tool catalog](docs/three-d-inspection.md#public-tool-catalog) |
| [Inspection](src/OpenVisionLab.Inspection/README.md) | Run 2D tools or a single-height-map inspection in sequence and read the individual results. |
| [Core](src/OpenVisionLab.Core/README.md) | Work with coordinates, lines and the bundled OpenCV runtime. |
| [Compute](src/OpenVisionLab.Compute/README.md) | Request CUDA for supported operations. Check `AccelerationApplied` and `FallbackReason` on each result. |

CPU is the default. Selected edge-based matching scores and the 3D Median/LocalMedian filters support the optional CUDA module. Surface-pose search runs on the CPU. [Compute operations](src/OpenVisionLab.Compute/README.md#local-operations)

<a id="first-inspection-example"></a>
<a id="qr-configure-restore-and-explicit-inspection"></a>

## More inspection examples

- **A part that moves between shots.** `FirstInspection` teaches a datum, finds it again and moves the measurement regions with the part. Save a recipe, reopen it with `load`, then call `inspect` on the next image. [Commands and exit codes](docs/sdk-reference.md#first-inspection-example) · [Slot walkthrough in Korean](samples/OpenVisionLab.FirstInspection/SLOT_FIRST_USE.ko.md)
- **Pins and surface defects.** `PinLayout` keeps the site names when a pin is missing. `SurfaceAppearance` runs one spot or scratch detector at a time. Its scratch result includes the number of pixels that could be inspected. [Pin example](samples/OpenVisionLab.PinLayout) · [Surface example](samples/OpenVisionLab.SurfaceAppearance)
- **Frames and QR codes.** The console host demonstrates bounded queues, cancellation and shutdown with recorded frames. The QR sample lets you inspect a located region and compare the decoded text with the expected value. [Frame host](docs/sdk-reference.md#device-free-frame-host) · [QR sample](docs/sdk-reference.md#qr-configure-restore-and-explicit-inspection)

<a id="inspection-workflow"></a>

### Calling the SDK from your application

For 2D tools that take a `Mat`, configure the tool, call `Execute`, then read `VisionToolResult` before disposing it. The caller owns the input image. The result owns its output image. Configure, execute and dispose a given tool instance serially. For a saved pipeline, the host loads the XML and resolves its files. [2D examples](docs/sdk-reference.md#2d-quick-start) · [Pipeline XML](docs/sdk-reference.md#pipeline-usage)

Cancellation takes effect between supported operations. If a native call is running, let it return before reusing the tool or disposing its inputs.

For 3D measurements, specify the units, coordinate frame and required coverage. An inspection can run successfully and still find a dimension outside tolerance. A `NotMeasured` result has no valid measurement to compare. Call multi-input and mesh tools directly. [3D quick start](docs/sdk-reference.md#3d-quick-start) · [3D results and input requirements](docs/three-d-inspection.md)

<a id="packaging-notes"></a>

<a id="build-from-source"></a>

## Build and package references

The libraries target `netstandard2.0`. The bundled native runtime is for Windows x64. Package consumer tests cover .NET 8 and .NET Framework 4.8/x64. Use the same SDK package version throughout an application and include the managed and native OpenCvSharp dependencies when using project references. [Source setup](docs/sdk-reference.md#clone-and-develop-on-another-pc) · [References](docs/sdk-reference.md#installation-and-references)

<a id="package-files-and-offline-use"></a>

For an offline machine, prepare the six SDK packages and their dependencies with [New-SdkOfflineKit.ps1](eng/New-SdkOfflineKit.ps1). Specify the package version, source commit, dependency cache and a new output directory. The kit writes a local feed, `NuGet.Config` and a manifest. Use `-VerifyOnly` to check the files after copying them. Install the required .NET SDK, runtime and targeting packs on the machine before restoring. [Offline consumer check](eng/Test-SdkArtifactConsumers.ps1)

The public [CI workflow](.github/workflows/build.yml) builds and tests packages on its runner. Only the XML and JSON reports are uploaded. For the older downloadable prerelease, check the six `.nupkg` files against the SHA-256 list on its release page.

## Further reading

[SDK reference](docs/sdk-reference.md) · [Documentation index](docs/README.md) · [2.9.1 to 3.0 migration](docs/MIGRATING_LIB_2_9_1_TO_OPENVISIONLAB_3_0.md)

- [Caliper quality settings](src/OpenVisionLab.Vision2D/README.md#rotated-caliper-line-and-circle) and [sample pipeline](samples/OpenVisionLab.FirstInspection/caliper-quality.pipeline.xml). A fitted line can still fail its quality limits. Disabling evaluation reports `NotEvaluated`.
- [Matching and object candidates](docs/OBJECT_CANDIDATE_CONTRACT.md), [unique edge matches](docs/EDGE_BASED_UNIQUE_MATCH_V1.md) and [Auto MPoint](docs/AUTO_MPOINT_V1.md). The [pose grid](src/OpenVisionLab.Vision2D/OpenCV/Tool/MatchingPoseGrid.cs) limits a search to 10,000 poses across the active angle and scale settings.
- When using the bundled native runtime, `SiftTool` uses its ORB fallback. See the [2D package guide](src/OpenVisionLab.Vision2D/README.md) for detector and execution details.
- [OpenVisionLab](https://github.com/Noah8218/OpenVisionLab) is the 2D workbench. [OpenVisionLab 3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio) is the 3D workbench. Each application selects its own SDK version.

## License and redistribution

The [MIT License](LICENSE) covers code written by OpenVisionLab. Retain the copyright and attribution in [NOTICE](NOTICE). Commercial redistribution of the OpenCvSharp/OpenCV binaries bundled with Core requires approval from the project’s distribution or legal owner. That approval is pending for the final notices, Intel conditions and distribution workflow. [Core notice](src/OpenVisionLab.Core/ThirdParty/NOTICE.md) · [Binary provenance](src/OpenVisionLab.Core/ThirdParty/provenance.json) · [Clearance checklist](docs/THIRD_PARTY_REDISTRIBUTION_CLEARANCE_CHECKLIST.md)
