# Canny edges and fitted lines

This example uses a cropped photograph of two USB connectors on a Raspberry Pi 3. Canny picks up the printed lettering and solder pads as well as the metal edges. To fit the two connector edges, the example searches two horizontal strips of the grayscale photo. The Canny image and the line fit both start with that same grayscale input.

| Input | Canny | Fitted lines |
| --- | --- | --- |
| ![USB connectors on a Raspberry Pi](input.png) | ![White edges on black](edges.png) | ![Yellow fitted lines and cyan sample points on the metal edges](lines.png) |

### Run

From the repository root on Windows x64, use the local 3.4.4 packages built with the [root README](../../README.md). With the SDK packages in `artifacts/packages` and nuget.org enabled for their dependencies:

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$sample = 'samples/OpenVisionLab.PhotoEdges/OpenVisionLab.PhotoEdges.csproj'
$feed = (Resolve-Path 'artifacts/packages').Path
dotnet restore $sample "-p:RestoreAdditionalProjectSources=$feed"
dotnet run --project $sample -c Release --no-restore
```

Open `artifacts/photo-edges/edges.png` and `lines.png`. The same folder contains `results.json` with the number of edge pixels, both fit statuses, the number of retained points and the endpoints of each displayed segment. On the included 672 × 448 crop, Canny returns 15,871 white pixels. Each fitted line uses 14 of its 15 sample points.

### Distance between the USB connectors

Open `gap.png` in the output folder. The orange segment measures the gap between the two metal rims at image column 306. It runs from y = 124.29 to y = 326.70, a distance of **202.40 px** on this crop. The SDK fits the yellow lines once, then [selects the pair](../../src/OpenVisionLab.Vision2D/OpenCV/Result/CaliperEdgePairSelection.cs) and intersects both lines with a vertical section. The section points down from the upper rim to the lower rim. Each intersection must lie within 16 px of a retained edge point, half the spacing between samples. The photo has no physical scale.

To see what happens when one edge disappears, run the same settings on [the masked input](lower-rim-masked.png):

```powershell
dotnet run --project $sample -c Release --no-restore -- samples/OpenVisionLab.PhotoEdges/lower-rim-masked.png artifacts/masked-gap
```

The gray rectangle covers the lower search strip. The upper fit still has 14 points, but the lower fit has none. In `artifacts/masked-gap/results.json`, `gap.status` is `NoSupportedPair`. Both intersections and `gap.widthPx` are `null`. The output image shows only the upper fit.

[Measured gap](gap.png) · [Result with the lower rim masked](gap-masked.png)

To try another photo after restoring packages:

```powershell
dotnet run --project $sample -c Release --no-restore -- 'board.png' 'artifacts/my-board'
```

The two search strips in [Program.cs](Program.cs) are positioned for the included photo. Adjust `CenterX`, the two center rows, station spacing, scan length and edge polarity for a different layout. Canny runs over the full image with thresholds 70 and 150. The line fits use `RotatedCaliperTool.Measure` on grayscale pixels. Yellow marks the fitted span between the first and last retained sample, and cyan marks the observed points. A rejected fit contributes no line to the overlay.

Photo by Evan-Amos, dedicated to the public domain. `input.png` is a 672 × 448 crop beginning at (2685, 593) in the 3500 × 2400 original. The second input adds a solid gray rectangle at (56, 292), 500 × 72 px, to cover the lower rim. [Original Raspberry Pi 3 photograph](https://commons.wikimedia.org/wiki/File:Raspberry-Pi-3-Flat-Top.jpg)

[SDK Canny implementation](../../src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeDetectionTool.cs) · [SDK caliper implementation](../../src/OpenVisionLab.Vision2D/OpenCV/Tool/RotatedCaliperTool.cs)
