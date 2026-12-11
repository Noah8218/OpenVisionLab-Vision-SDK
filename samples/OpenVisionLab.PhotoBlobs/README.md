# Blob filtering on a circuit board

The sample reads the included VisA photo and draws a box around each bright component that passes all three filters. Run from the repository root on Windows x64 after building the [3.4.3 local package feed](../../README.md#run-the-photo-examples).

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$sample = 'samples/OpenVisionLab.PhotoBlobs/OpenVisionLab.PhotoBlobs.csproj'
$feed = Join-Path $PWD 'artifacts/packages'
dotnet restore $sample "-p:RestoreAdditionalProjectSources=$feed"
dotnet run --project $sample -c Release --no-restore -- blob-result.png
```

Expected output: `Components: 161; within area limits: 32; within shape limits: 5`. Try lowering `MinimumFillFraction` in [Program.cs](Program.cs) and compare the boxes. The program writes a new crop to the path you give it, replacing an existing file at that path.

The counts refer to one 688 × 390 px region. The README detail compares the bright highlight of a solder pad with a lead. Five of six pad highlights marked by eye passed the shape limits. The sixth had a fill fraction of 0.419, below the 0.47 cutoff.

## Image credit

`pcb2-0939.jpg` is the unmodified `pcb2/Data/Images/Normal/0939.JPG` from [VisA](https://registry.opendata.aws/visa/), by Yang Zou, Jongheon Jeong, Latha Pemula, Dongqing Zhang and Onkar Dabeer, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The README comparison crops, rotates and enlarges two details and adds the SDK boxes and areas. The runnable example overlays boxes on a grayscale crop at its original orientation.
