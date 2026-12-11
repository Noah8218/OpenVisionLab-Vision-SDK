# Edge-based template matching

Find the same inductor on an Xbox One motherboard after rotating the image. The reference is a 93 × 100 px crop. The search runs over the whole 456 × 320 px image with a fixed scale and angles from −24° to +24°. The result includes the center, angle and score. The SDK draws the matched edges in green.

## Run

From the SDK repository root on Windows x64, build the 3.4.2 packages using the [main README](../../README.md). With the local feed in `artifacts/packages`, run:

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$project = 'samples/OpenVisionLab.PhotoMatching/OpenVisionLab.PhotoMatching.csproj'
$feed = Join-Path $PWD 'artifacts/packages'
dotnet restore $project "-p:RestoreAdditionalProjectSources=$feed"
dotnet run --project $project -c Release --no-restore
```

| Input | Center (x, y), px | Angle | Score / 100 |
| --- | --- | --- | --- |
| Original crop | 307.52, 175.01 | −0.04° | 99.239 |
| Rotated crop | 278.52, 179.01 | +16.96° | 99.027 |
| Partially covered | — | — | `MatchingNoResult` |

Open `photo-matches/02-rotated.png` to see which edges lined up. The covered input yields no accepted match, so its output is the grayscale input. Repeating the command replaces the output PNGs with the same names.

To try another image, pass a small reference crop followed by one or more search images:

```powershell
dotnet run --project $project -c Release --no-restore -- reference.png search.png
```

[Example code](Program.cs) · [SDK matching code](../../src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeBasedTemplateMatchingTool.cs)

## 직접 실행

저장소 루트에서 [한국어 README](../../README.ko.md)의 안내대로 3.4.2 패키지를 만든 뒤 위 PowerShell 명령을 실행하세요. 원본 사진에서 따낸 인덕터를 기준으로 이미지 전체를 검색합니다. `photo-matches/02-rotated.png`의 초록색 선은 SDK가 찾은 윤곽입니다. 회전시킨 사진에서는 +16.96°가 나오고, 일부를 가린 사진에서는 `MatchingNoResult`가 나옵니다. 다른 사진을 써보려면 찾을 대상을 잘라낸 파일과 검색할 사진을 차례로 넘기세요.

## Photo

All three views come from Evan-Amos’s [Microsoft Xbox One motherboard photograph](https://commons.wikimedia.org/wiki/File:Microsoft-Xbox-One-Motherboard-01.jpg), dedicated to the public domain. The baseline is a resized crop. The rotated view was turned 17° and translated, and the covered view was darkened and given a digital mask. These are edits of one photograph.
