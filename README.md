# OpenVisionLab Vision SDK

**English** · [한국어](README.ko.md)

OpenVisionLab is a C# machine vision library built on OpenCvSharp. The examples below use the same 2D tools as the OpenVisionLab workbench to find edges, match a pattern and filter blobs on circuit board photos. The SDK also measures surfaces from height maps and XYZ point clouds.

<a href="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-en.gif"><img src="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-en.gif" width="360" alt="PCB blob filtering, edge-based matching and other inspections, including 3D step height"></a>

[GIF image and data credits](https://github.com/Noah8218/Noah8218/blob/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-inspection-credits.md) · [Run the examples](#run-the-photo-examples) · [OpenVisionLab 2D](https://github.com/Noah8218/OpenVisionLab)

## Edge detection and line fitting

Canny traces the edges of the USB lettering and solder pads in this Raspberry Pi photo. To fit a line along each of the two facing connector edges, the caliper searches a narrow strip along each one. Both tools start with the same grayscale photo.

<a href="samples/OpenVisionLab.PhotoEdges/edges.png"><img src="samples/OpenVisionLab.PhotoEdges/edges.png" width="320" alt="Canny edge map with the USB lettering and outlines of the connectors in white"></a>
<a href="samples/OpenVisionLab.PhotoEdges/lines.png"><img src="samples/OpenVisionLab.PhotoEdges/lines.png" width="320" alt="Two yellow fitted lines and their cyan support points on the connector edges"></a>

The caliper sampled 15 positions along each strip. The cyan dots show the 14 points it used for each yellow line.

[Input photo](samples/OpenVisionLab.PhotoEdges/input.png) · [Run the example](samples/OpenVisionLab.PhotoEdges/README.md) · [Example source](samples/OpenVisionLab.PhotoEdges/Program.cs) · [Canny wrapper](src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeDetectionTool.cs) · [Line-fitting code](src/OpenVisionLab.Vision2D/OpenCV/Tool/RotatedCaliperTool.cs)

## Edge-based template matching

The template is a small image of an inductor cropped from an Xbox One motherboard photo. In the photo rotated by 17°, the matcher found the inductor at **16.96°**, with a score of **99.0/100**. In the photo with part of the inductor masked out, no match reached the cutoff of 63. The SDK returned no position.

<img src="docs/images/pcb-edge-match.png" width="400" alt="Green SDK edge points over the matched inductor on the rotated Xbox motherboard photo">

[Template](samples/OpenVisionLab.PhotoMatching/images/inductor.png) · [Photo with the mask](samples/OpenVisionLab.PhotoMatching/images/covered.png) · [Run the example](samples/OpenVisionLab.PhotoMatching/README.md) · [Example source](samples/OpenVisionLab.PhotoMatching/Program.cs) · [Match scoring](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/blob/3212bf43a8a5f7fe9f707f22eb0f32f1d55eaf0a/src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeBasedTemplateMatchingTool.cs#L1941)

## Blob filtering

The reflection on the solder pad spans **393 px²**. The bright strip on the nearby IC lead spans **394 px²**. An area filter lets both through.

<img src="docs/images/blob-pad-lead-en.png" width="400" alt="Side-by-side details of a solder pad and an IC lead with bright areas of 393 and 394 square pixels">

There are 161 connected bright regions in this crop. Keeping those between 300 and 2,000 px² leaves 32. The shape filters check how much of the bounding box each blob fills and how elongated the blob is. Five pass both checks. One of the six hand-marked pads gets filtered out too because its reflection fills too little of its box.

[Input photo](samples/OpenVisionLab.PhotoBlobs/pcb2-0939.jpg) · [Run the example](samples/OpenVisionLab.PhotoBlobs/README.md) · [Filter settings](samples/OpenVisionLab.PhotoBlobs/Program.cs) · [Blob implementation](src/OpenVisionLab.Vision2D.Blob/BlobTool.cs)

Photo from the [VisA dataset](https://registry.opendata.aws/visa/) by Yang Zou and colleagues. We cropped and enlarged the two details and added the boxes and area labels. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)

<a id="clone-and-develop-on-another-pc"></a>
<a id="run-the-photo-examples"></a>

## Run the photo examples

Current source version **3.4.3** · [Changelog](CHANGELOG.md). The [packages available for download](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/releases/tag/v3.3.0-rc.2) are from 3.3.0-rc.2. The commands below build the packages for this checkout.

On Windows x64, open PowerShell 7 in the repository root with [.NET SDK 8.0.423](global.json) installed. Leave nuget.org enabled so NuGet can restore dependencies. On Windows Server, the bundled OpenCV runtime also needs Media Foundation.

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

Open `artifacts/photo-edges/edges.png` to see the Canny output and `lines.png` next to it for the line fits. The coordinates are in `results.json` in the same folder. The matching and blob examples can reuse the packages you just built.

<a id="measure-a-slot"></a>

## Measuring the gap between two edges

The [measurement demo](samples/OpenVisionLab.MeasurementDemo/README.md) generates its own grayscale test images. Cyan dots mark the left edge of the slot and orange dots mark the right. The yellow segment shows where the demo measured the width.

| Both walls found | Right wall missing |
| --- | --- |
| ![Nine points on each wall and a yellow line measuring 20 pixels across the slot](docs/images/measurement-slot-normal.png) | ![Nine points on the left wall, no points on the right, and no width measurement](docs/images/measurement-slot-missing.png) |
| 20 px, or 10 mm on the demo’s calibrated plane | `NoSupportedPair`. The width is `null`. |

With the same settings, a wider slot measures 24 px (12 mm). The demo gets its millimeter scale from a synthetic calibration grid. To measure a real part, give `PlanarCalibrationTeaching.Teach` the coordinates of the marks on your calibration target and their matching positions in the image. [Planar calibration](src/OpenVisionLab.Vision2D/README.md#teach-a-planar-calibration-and-measure-in-millimeters)

The [demo](samples/OpenVisionLab.MeasurementDemo/README.md) uses the package feed from the photo examples. It saves the slot and corner overlays alongside the measured coordinates in `artifacts/measurement-demo`.

```powershell
$demo = 'samples/OpenVisionLab.MeasurementDemo/OpenVisionLab.MeasurementDemo.csproj'
dotnet restore $demo -p:SdkPackageVersion=3.4.3 "-p:RestoreAdditionalProjectSources=$feed"
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
dotnet run --project $demo -c Release --no-restore -p:SdkPackageVersion=3.4.3 -- artifacts/measurement-demo
```

<a id="2d-quick-start"></a>

### How the width is calculated

`RotatedCaliperTool.Measure` searches for each edge at the position and angle specified in `leftSettings` or `rightSettings`. `CaliperEdgePairSelection.Select` (added in 3.4.0) measures between the two edges where they cross the line defined by `sectionCenter` and `sectionDirection`. Here the measurement runs from left to right in the original image. [Full example](samples/OpenVisionLab.MeasurementDemo/Program.cs)

```csharp
var left = RotatedCaliperTool.Measure(image, leftSettings);
var right = RotatedCaliperTool.Measure(image, rightSettings);

var pair = CaliperEdgePairSelection.Select(
    new[] { left }, new[] { right }, sectionCenter, sectionDirection,
    maximumParallelAngleDegrees: 3, maximumSupportDistancePx: 2, equivalentIntersectionPx: 0.35);

double? widthPx = pair.Measurement?.WidthPx;
```

If a scan finds several possible edges, pass all the candidates on each side to `Select`. Check `pair.Status` before comparing the width against a tolerance. `Ambiguous` means more than one pair fits. `NoSupportedPair` means there is too little evidence for a pair at the measurement line. [How the SDK selects an edge pair](src/OpenVisionLab.Vision2D/README.md#choose-a-supported-edge-pair)

## Core capabilities

<a id="blobtool"></a>

| Module | What you can do with it |
| --- | --- |
| [Vision2D](src/OpenVisionLab.Vision2D/README.md) | Match a template, fit lines and circles, measure contours, read QR codes or find spots and scratches. For edge measurements, use the line gauge or rotated caliper. |
| [Vision2D.Blob](src/OpenVisionLab.Vision2D.Blob/README.md) | Group connected pixels into blobs and filter them by area or shape. |
| [Vision3D](src/OpenVisionLab.Vision3D/README.md) | Measure step heights and bead cross sections on height maps. Fit geometry to XYZ points, align surfaces or measure deviations from a mesh. [3D tools](docs/three-d-inspection.md#public-tool-catalog) |
| [Inspection](src/OpenVisionLab.Inspection/README.md) | Run a sequence of 2D tools or inspect a single height map. Read the result of each step. |
| [Core](src/OpenVisionLab.Core/README.md) | Coordinate and line geometry, plus the bundled OpenCV runtime. |
| [Compute](src/OpenVisionLab.Compute/README.md) | Request CUDA for supported operations. The result tells you whether the GPU ran (`AccelerationApplied`) and, if it fell back to the CPU, why (`FallbackReason`). |

The SDK runs on the CPU by default. The optional CUDA module can accelerate some edge-matching score calculations and the 3D Median and LocalMedian filters. Surface-pose search runs on the CPU. [CUDA support by operation](src/OpenVisionLab.Compute/README.md#local-operations)

<a id="first-inspection-example"></a>
<a id="qr-configure-restore-and-explicit-inspection"></a>

## More inspection examples

- **Following a part between images.** With `FirstInspection`, you teach a reference feature once. The SDK finds it in the next image and moves the measurement regions with it. Reopen the saved recipe with `load`, then run `inspect` on the new image. [Commands and exit codes](docs/sdk-reference.md#first-inspection-example) · [Slot measurement walkthrough (Korean)](samples/OpenVisionLab.FirstInspection/SLOT_FIRST_USE.ko.md)
- **Pins and surface scratches.** If a pin is missing, `PinLayout` keeps the remaining pins under their original names. `SurfaceAppearance` runs either a spot detector or a scratch detector. The scratch result includes a count of the pixels the detector could inspect. [Pin example](samples/OpenVisionLab.PinLayout) · [Surface example](samples/OpenVisionLab.SurfaceAppearance)
- **Frame handling and QR codes.** The console host replays recorded frames to demonstrate queue limits, cancellation and shutdown. The QR example reads a code in a specified region and compares the decoded text with the expected value. [Frame host](docs/sdk-reference.md#device-free-frame-host) · [QR example](docs/sdk-reference.md#qr-configure-restore-and-explicit-inspection)

<a id="inspection-workflow"></a>

### Calling the SDK from your application

For a 2D tool that accepts a `Mat`, set its options, call `Execute` and read the returned `VisionToolResult`. Your code owns the input image. The result owns the output image, so finish using it before disposing of the result. Configure, run and dispose of each tool instance in sequence. If you use a saved pipeline, your application loads the XML and resolves the files it references. [2D examples](docs/sdk-reference.md#2d-quick-start) · [Pipeline XML](docs/sdk-reference.md#pipeline-usage)

The SDK checks for cancellation between supported operations. If a native call is still running, wait for it to return before reusing the tool or disposing of its inputs.

For 3D measurements, set the units, coordinate frame and minimum data coverage. Compare a value with your tolerances only if the SDK returned a measurement. The call can succeed even when the measured value is out of tolerance. A `NotMeasured` result has no value. Call tools that take several inputs or a mesh directly. [3D quick start](docs/sdk-reference.md#3d-quick-start) · [3D inputs and results](docs/three-d-inspection.md)

<a id="packaging-notes"></a>

<a id="build-from-source"></a>

## Build and package references

The libraries target `netstandard2.0` and include a native runtime for Windows x64. We test the packages with .NET 8 and .NET Framework 4.8 (x64). Use one SDK package version throughout your application. If you reference the projects directly, include the managed and native OpenCvSharp dependencies. [Build from source](docs/sdk-reference.md#clone-and-develop-on-another-pc) · [Project and package references](docs/sdk-reference.md#installation-and-references)

<a id="package-files-and-offline-use"></a>

To take the SDK to an offline machine, run [New-SdkOfflineKit.ps1](eng/New-SdkOfflineKit.ps1) with the directory containing the six SDK packages, their version, the source commit, the dependency cache and a new output directory. The script creates a local package feed, a `NuGet.Config` and a file manifest. After copying the kit, check it with `-VerifyOnly`. Install the required .NET SDK, runtime and targeting packs on the destination machine before restoring packages. [Offline package check](eng/Test-SdkArtifactConsumers.ps1)

The [CI workflow](.github/workflows/build.yml) builds and tests packages, then uploads the XML and JSON test reports. If you use the older downloadable prerelease, verify the six `.nupkg` files against the SHA-256 hashes on its release page.

## Further reading

[SDK reference](docs/sdk-reference.md) · [Documentation index](docs/README.md) · [2.9.1 to 3.0 migration](docs/MIGRATING_LIB_2_9_1_TO_OPENVISIONLAB_3_0.md)

- A caliper can fit a line and still reject it on quality grounds. The status is `NotEvaluated` if you turn off quality checks. [Caliper quality settings](src/OpenVisionLab.Vision2D/README.md#rotated-caliper-line-and-circle) · [Example pipeline](samples/OpenVisionLab.FirstInspection/caliper-quality.pipeline.xml)
- The [pose grid](src/OpenVisionLab.Vision2D/OpenCV/Tool/MatchingPoseGrid.cs) allows up to 10,000 combinations of angle and scale per search. [Match candidates](docs/OBJECT_CANDIDATE_CONTRACT.md) · [Unique edge matches](docs/EDGE_BASED_UNIQUE_MATCH_V1.md) · [Auto MPoint](docs/AUTO_MPOINT_V1.md)
- With the bundled native runtime, `SiftTool` falls back to ORB. The [2D package guide](src/OpenVisionLab.Vision2D/README.md) describes the detector and its settings.
- The [OpenVisionLab 2D workbench](https://github.com/Noah8218/OpenVisionLab) and [OpenVisionLab 3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio) each select their own SDK version.

## License and redistribution

The [MIT License](LICENSE) covers code written by OpenVisionLab. Keep the copyright and attribution in [NOTICE](NOTICE) when redistributing it. Commercial redistribution of the OpenCvSharp/OpenCV binaries bundled with Core requires approval from the project’s distribution or legal owner. Approval of the final notices, Intel conditions and distribution workflow is still pending. [Core notice](src/OpenVisionLab.Core/ThirdParty/NOTICE.md) · [Binary provenance](src/OpenVisionLab.Core/ThirdParty/provenance.json) · [Clearance checklist](docs/THIRD_PARTY_REDISTRIBUTION_CLEARANCE_CHECKLIST.md)
