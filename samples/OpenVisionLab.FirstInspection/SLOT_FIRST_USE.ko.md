# 첫 슬롯 폭 검사

기준 영상에서 기준부, 두 벽, 폭을 잴 단면을 지정합니다. 검사할 때는 기준부의 위치와 회전을 찾아 두 벽의 캘리퍼와 단면을 현재 영상 좌표로 옮깁니다. 원본 Gray8에서 양쪽 벽을 관측하고, 지정한 단면과 두 벽의 교점 사이 거리를 잽니다.

## 오프라인 키트로 실행

Windows x64, PowerShell 7, [`global.json`](../../global.json)이 지정한 .NET SDK가 필요합니다. 슬롯을 지원하는 키트의 `manifest.json`, `NuGet.Config`, `feed`를 같은 폴더에 둡니다. 이 안내는 `3.4.0` 소스와 그 버전의 패키지를 사용합니다.

SDK 체크아웃 루트에서 실행합니다. 새 작업 폴더에 프로젝트 파일과 모든 `.cs`를 복사하고 `OpenVisionLab.Vision2D.Blob`과 `OpenVisionLab.Inspection`을 매니페스트의 정확한 버전으로 복원합니다.

```powershell
$kit = (Resolve-Path -LiteralPath (Read-Host '오프라인 키트의 절대 경로')).Path
$work = (New-Item -ItemType Directory -Path (Read-Host '새 작업 폴더의 절대 경로') -ErrorAction Stop).FullName
$null = New-Item -ItemType Directory -Path "$work/source"
Copy-Item -Path './samples/OpenVisionLab.FirstInspection/*.cs', './samples/OpenVisionLab.FirstInspection/*.csproj', './global.json' -Destination "$work/source"
Copy-Item -LiteralPath './eng/Test-FixturedSlotSample.ps1' -Destination $work
Set-Location -LiteralPath "$work/source"

$version = (Get-Content -LiteralPath "$kit/manifest.json" -Raw | ConvertFrom-Json).PackageVersion
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
dotnet build ./OpenVisionLab.FirstInspection.csproj -c Release "-p:PackageVersion=$version" --configfile "$kit/NuGet.Config" -o "$work/bin"
if ($LASTEXITCODE -ne 0) { throw '빌드에 실패했습니다. 키트의 버전, NuGet.Config, feed를 확인하세요.' }
$sample = "$work/bin/OpenVisionLab.FirstInspection.dll"
$help = dotnet $sample --help | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $help.SlotUsage) { throw '슬롯을 지원하는 키트와 예제 소스를 선택하세요.' }
$help.SlotUsage
```

## 입력 준비, 티칭, 로드

`-PrepareOnly`는 새 폴더에 기준 영상, 레시피와 검사 영상 3장만 만듭니다. `teach`는 기준 영상에서 자체 검사를 거쳐 새 번들을 저장합니다. `load`는 그 번들을 복원하고 `LoadedOnly`, `InspectionPerformed=False`, `ProbePerformed=False`를 표시합니다.

```powershell
$inputDir = "$work/slot input"
& "$work/Test-FixturedSlotSample.ps1" -PrepareOnly -OutputDirectory $inputDir
$bundle = "$work/slot.bundle"
$taught = dotnet $sample slot teach "$inputDir/reference.pgm" "$inputDir/recipe.json" $bundle | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw ($taught | ConvertTo-Json -Depth 8) }
$taught | Format-List Status, Bundle
$loaded = dotnet $sample slot load $bundle | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw ($loaded | ConvertTo-Json -Depth 8) }
$loaded | Format-List Status, InspectionPerformed, ProbePerformed
```

`recipe.json`의 `DatumRoi`로 기준부를 지정합니다. `SearchRoi`와 허용 각도·이동 범위로 현재 자세의 후보를 제한합니다. `Left`와 `Right`에서 각 벽의 캘리퍼(위치, 접선 방향, 극성)를 정하고, `Section`에서 왼쪽 벽부터 오른쪽 벽으로 가는 단면을 지정합니다. `MinimumWidthPx`와 `MaximumWidthPx`는 측정한 폭에 적용할 이 합성 예제의 공차 `18–22 px`입니다. 설정을 바꾸고 다시 티칭할 때는 새 번들 이름을 쓰세요.

검사 영상은 기준 영상과 해상도가 같은 원본 `CV_8UC1`을 사용합니다. 이 예제는 고정 배율에서 이동·회전을 보정합니다.

## 검사와 실패 후 복구

```powershell
foreach ($frame in 'clockwise.pgm', 'missing-edge.pgm', 'wide.pgm', 'absent.pgm', 'clockwise.pgm') {
    $result = dotnet $sample slot inspect $bundle "$inputDir/$frame" | Out-String | ConvertFrom-Json
    [pscustomobject]@{
        Frame = $frame; Exit = $LASTEXITCODE; Status = $result.Status
        WidthPx = $result.WidthPx; WidthMm = $result.WidthMm; FailureStage = $result.Outcome.FailureStage
    }
}
```

| 입력 | 종료 코드와 `Status` | `WidthPx` |
|---|---|---|
| 이동·회전한 정상 부품 `clockwise.pgm` | `0` · `MeasuredPass` | 약 20 |
| 한쪽 벽이 스캔 범위를 벗어난 `missing-edge.pgm` | `2` · `NotMeasured` | `null` |
| 공차를 벗어난 `wide.pgm` | `2` · `MeasuredFail` | 약 24 |
| 의도적으로 생성하지 않은 `absent.pgm` | `3` · `InvalidInputOrSettings` | 필드 없음 |
| 같은 번들과 `clockwise.pgm`으로 복구 | `0` · `MeasuredPass` | 약 20 |

종료 코드 `2`에서는 `Status`로 미측정과 공차 불합격을 구분합니다. 미측정의 `Outcome.FailureStage`, `Outcome.ErrorCode`, `Edges`를 보면 기준부와 각 벽 중 어디까지 관측했는지 알 수 있습니다.

이 픽셀 레시피의 `WidthMm`은 `null`입니다. mm 폭을 얻으려면 승인된 교정과 `slot inspect ... --acquisition <acquisition.json>`으로 전달한 해당 프레임의 취득 기록이 필요합니다. 영상 해시, 카메라·설정, 교정 ID·리비전, 해상도 및 취득 시점의 교정 유효성을 확인합니다. mm 공차가 설정되어 있고 픽셀 폭은 측정했지만 교정 연결을 확인할 수 없으면 `MeasuredNotEvaluated`이며, `WidthPx`와 `Physical.Reason`으로 확인할 수 있습니다.

## 티칭한 슬롯을 C#에서 측정

기준 영상과 현재 영상에서 동일한 템플릿의 유일한 기준부 자세를 얻은 뒤 `MatchingCoordinateTransform.FromMatches(referenceMatch, currentMatch)`를 사용합니다. 이 고정 배율 예제에서는 각 캘리퍼의 중심과 접선 위에서 진행 방향에 있는 점을 `TransformPoint`로 옮깁니다. 두 점의 좌표 차 `(dx, dy)`에서 `Math.Atan2(dy, dx) * 180 / Math.PI`로 현재 접선 각도를 구합니다. 같은 방법으로 단면 중심과 오른쪽 벽 방향의 점을 옮겨 좌표 차를 `leftToRight`로 전달합니다. [자세와 캘리퍼 배치](SlotInspection.cs), [티칭 레시피](SlotRecipe.cs)

아래 함수에는 현재 영상 좌표로 배치한 `Shape=Line`, `QualityGateEnabled=true` 설정 두 개를 전달합니다. 두 캘리퍼는 한 프레임의 원본 `CV_8UC1`을 공유하고, 호출이 끝날 때까지 영상 버퍼가 유효해야 합니다. `IsMeasured`일 때 `WidthPx`를 부품 공차와 비교합니다. 거절 이유는 `Status`에서 확인합니다.

```csharp
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

static CaliperSectionWidth MeasureSlot(Mat gray8, RotatedCaliperToolProperty leftInFrame,
    RotatedCaliperToolProperty rightInFrame, Point2d sectionCenterPx, Point2d leftToRight,
    double maxNonparallelDegrees)
{
    var left = RotatedCaliperTool.Measure(gray8, leftInFrame);
    var right = RotatedCaliperTool.Measure(gray8, rightInFrame);
    return CaliperSectionWidth.Measure(left, right, sectionCenterPx, leftToRight, maxNonparallelDegrees);
}
```

## 모드별로 먼저 볼 설정

| 할 일 | 모드와 첫 설정 |
|---|---|
| 코너 특징점 | `CornerTool.Configure` 또는 `corner` 파이프라인의 `MaxCorners`(ROI별 양의 상한, 기본 1000), `QualityLevel`(상대 응답 `(0, 1]`, 기본 0.1), `MinimumDistancePx`(0 이상, 기본 5 px, 0이면 간격 제한 해제)를 사용합니다. [Corner 사용 예](../../src/OpenVisionLab.Vision2D/README.md#corner-detection) |
| 에지 영상 방향 | `EdgeType=Sobel`에서는 `SobelDegreeX/Y`, `EdgeType=Scharr`에서는 `ScharrDegreeX/Y`를 지정합니다. `(1, 0)`은 X 방향 밝기 변화(세로 경계), `(0, 1)`은 Y 방향 변화(가로 경계)입니다. Scharr는 이 두 조합을 받습니다. Sobel은 두 차수가 모두 0이면 거절합니다. 8비트 부호 없는 출력에서 음의 응답은 잘립니다. [에지 검출 설정](../../src/OpenVisionLab.Vision2D/OpenCV/Property/EdgeDetectionToolProperty.cs) |
| 직선 벽 | 캘리퍼 `Shape=Line`에서 중심, `AngleDegrees`(접선), `StationCount`와 `StationPitch`(px)를 정합니다. `ScanLength`, `Polarity`, `MinimumContrast`는 접선에 수직인 스캔에 적용됩니다. [캘리퍼 설정](../../src/OpenVisionLab.Vision2D/OpenCV/Property/RotatedCaliperToolProperty.cs) |
| 원형 외곽 | 캘리퍼 `Shape=Circle`에서 중심, `Radius`(px), `StartAngleDegrees`, `AngularPitchDegrees`, `StationCount`로 방사형 스캔 위치를 정합니다. 원주 지지와 공백의 품질 한계는 `MinimumCircleCoverageDegrees`, `MaximumCircleGapDegrees`입니다. [캘리퍼 설정](../../src/OpenVisionLab.Vision2D/OpenCV/Property/RotatedCaliperToolProperty.cs) |
| 피팅 품질과 부품 공차 | `QualityGateEnabled`를 켜고 `MinimumPointCount`, `MaximumRmsResidual`, `MaximumResidual`로 관측과 피팅 품질을 평가합니다. 게이트를 끄면 품질은 `NotEvaluated`입니다. 품질이 확인된 관측으로 폭을 계산한 다음, 측정한 값의 단위에 맞춰 별도의 부품 공차를 적용합니다. [폭 측정 계약](../../src/OpenVisionLab.Vision2D/README.md#width-through-two-fitted-edges) |
| 템플릿 기준부 찾기 | 티칭 위치, 탐색 ROI, 허용 자세 범위, 최소 점수와 유일성을 먼저 정합니다. `SCORE_MIN`(슬롯 레시피의 `MinimumScore`)의 입력 눈금은 0–1입니다. `Score`와 슬롯의 `SelectedScorePercent`는 0–100(%)이므로 `0.75` 입력은 `75%` 하한입니다. [슬롯 레시피](SlotRecipe.cs) |
