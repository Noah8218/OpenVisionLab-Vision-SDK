# OpenVisionLab Vision SDK

[English](README.md) · **한국어**

OpenVisionLab 2D 워크벤치에서 쓰는 영상 처리 알고리즘을 C# 라이브러리로 제공합니다. 아래 예제에서는 OpenCvSharp로 기판 사진을 읽고, 윤곽을 찾거나 회전한 패턴을 매칭합니다. 3D 도구로는 높이 맵의 단차를 재고 XYZ 점군에서 형상을 측정할 수 있습니다.

<a href="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-ko.gif"><img src="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-ko.gif" width="360" alt="기판 사진의 Blob 필터링과 회전한 패턴 매칭, 높이 맵의 단차 측정 예제"></a>

[GIF에 사용한 사진과 데이터](https://github.com/Noah8218/Noah8218/blob/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-inspection-credits.md) · [예제 실행](#run-the-photo-examples) · [OpenVisionLab 2D](https://github.com/Noah8218/OpenVisionLab)

## 엣지 검출과 직선 피팅

같은 라즈베리 파이 사진에 두 가지 도구를 써 봤습니다. Canny로는 USB 커넥터뿐 아니라 기판에 인쇄된 글자와 둥근 납땜 패드의 윤곽까지 보입니다. 두 커넥터의 마주 보는 모서리를 직선으로 잡으려면 캘리퍼가 검색할 구간을 모서리마다 하나씩 지정합니다. 두 도구에는 같은 흑백 사진을 넣었습니다.

<a href="samples/OpenVisionLab.PhotoEdges/edges.png"><img src="samples/OpenVisionLab.PhotoEdges/edges.png" width="320" alt="Canny 결과. 검정 바탕에 커넥터와 글자의 경계가 흰색으로 보인다"></a>
<a href="samples/OpenVisionLab.PhotoEdges/lines.png"><img src="samples/OpenVisionLab.PhotoEdges/lines.png" width="320" alt="원본 사진 위에 표시한 두 직선과 각 직선을 구하는 데 쓰인 점들"></a>

청록색 점은 캘리퍼가 찾은 경계점이고 노란 선은 그 점에 맞춘 직선입니다. 위아래 모서리에서 각각 15곳을 검사했고, 직선을 구하는 데 14점씩 썼습니다.

[입력 사진](samples/OpenVisionLab.PhotoEdges/input.png) · [실행 예제](samples/OpenVisionLab.PhotoEdges/README.md) · [호출 코드](samples/OpenVisionLab.PhotoEdges/Program.cs) · [SDK의 Canny 호출](src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeDetectionTool.cs) · [직선 피팅 구현](src/OpenVisionLab.Vision2D/OpenCV/Tool/RotatedCaliperTool.cs) · [두 선 사이의 간격](#usb-connector-gap)

## 엣지 기반 템플릿 매칭

Xbox One 기판 사진에서 인덕터 하나가 보이는 부분을 잘라 템플릿으로 썼습니다. 사진을 17° 돌려서 다시 찾았을 때 매칭 결과는 **16.96°**, **99.0점(100점 만점)**이었습니다. 같은 사진을 편집해 인덕터 일부를 가렸더니 어느 후보도 기준인 63점에 도달하지 못했습니다. 이때 SDK는 좌표 대신 `MatchingNoResult`를 반환합니다.

<img src="docs/images/pcb-edge-match.png" width="400" alt="회전한 Xbox 기판에서 찾은 인덕터. SDK가 초록색 점으로 일치하는 윤곽을 표시했다">

[템플릿](samples/OpenVisionLab.PhotoMatching/images/inductor.png) · [가린 사진](samples/OpenVisionLab.PhotoMatching/images/covered.png) · [실행 예제](samples/OpenVisionLab.PhotoMatching/README.md) · [호출 코드](samples/OpenVisionLab.PhotoMatching/Program.cs) · [매칭 점수 계산](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/blob/3212bf43a8a5f7fe9f707f22eb0f32f1d55eaf0a/src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeBasedTemplateMatchingTool.cs#L1941)

## Blob 분석

왼쪽 납땜 패드에서 빛이 반사된 부분은 **393 px²**입니다. 오른쪽 IC 핀에서 밝게 보이는 부분은 **394 px²**입니다. 모양은 달라도 면적 필터는 둘 다 통과합니다.

<img src="docs/images/blob-pad-lead-ko.png" width="400" alt="같은 기판의 납땜 패드와 IC 핀 확대. 밝은 영역의 면적은 각각 393, 394 제곱픽셀이다">

사진에서 밝은 픽셀을 골라 서로 붙어 있는 것끼리 묶으면 161개 영역이 나옵니다. 면적이 300–2,000 px²인 영역은 32개입니다. 다음으로 각 영역이 사각 테두리 안을 얼마나 채우는지(채움률), 모양이 얼마나 길쭉한지(이심률)를 따져 보니 5개가 남았습니다. 손으로 표시해 둔 패드 여섯 곳 중 한 곳도 채움률이 낮아 여기서 빠졌습니다.

[입력 사진](samples/OpenVisionLab.PhotoBlobs/pcb2-0939.jpg) · [예제 실행과 사진 출처](samples/OpenVisionLab.PhotoBlobs/README.md) · [필터 설정 코드](samples/OpenVisionLab.PhotoBlobs/Program.cs) · [Blob 구현](src/OpenVisionLab.Vision2D.Blob/BlobTool.cs)

사진 출처는 Yang Zou 연구팀의 [VisA 데이터셋](https://registry.opendata.aws/visa/)입니다. 두 곳을 잘라 확대하고 검출 결과를 덧그렸습니다. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)

<a id="clone-and-develop-on-another-pc"></a>
<a id="run-the-photo-examples"></a>

## 내 PC에서 실행하기

현재 소스 버전 **3.4.4** · [변경 이력](CHANGELOG.md)

[GitHub에서 내려받을 수 있는 패키지](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/releases/tag/v3.3.0-rc.2)는 3.3.0-rc.2입니다. 아래 명령은 현재 소스로 3.4.4 패키지를 만든 뒤 그 패키지로 예제를 실행합니다.

Windows x64에 [.NET SDK 8.0.423](global.json)과 PowerShell 7을 설치한 뒤, 저장소 폴더에서 다음 명령을 실행하세요. 의존 패키지를 받으려면 NuGet 패키지 원본에 nuget.org가 활성화돼 있어야 합니다. Windows Server에서 기본 제공 OpenCV 런타임을 쓰려면 Media Foundation도 필요합니다.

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

실행이 끝나면 `artifacts/photo-edges`에 결과가 생깁니다. `edges.png`에는 Canny가 찾은 윤곽이, `lines.png`에는 두 직선이 표시됩니다. 수치는 `results.json`에서 볼 수 있습니다. 매칭과 Blob 예제에서도 위에서 만든 패키지 폴더를 그대로 사용하세요.

<a id="슬롯-폭-재기"></a>
<a id="두-경계-사이의-거리-측정"></a>
<a id="usb-connector-gap"></a>

## USB 커넥터 사이의 간격 재기

라즈베리 파이 사진에서 두 USB 커넥터가 마주 보는 금속 모서리 사이를 쟀습니다. 주황색 선이 측정 위치입니다. 사진 왼쪽을 기준으로 `x = 306`인 곳에서 위쪽 모서리부터 아래쪽 모서리까지 수직으로 잽니다.

<a href="samples/OpenVisionLab.PhotoEdges/gap.png"><img src="samples/OpenVisionLab.PhotoEdges/gap.png" width="400" alt="라즈베리 파이의 두 USB 커넥터 사이에 세로 측정선과 양 끝점을 표시한 사진"></a>

이 위치에서 두 모서리의 y좌표는 **124.292 px**와 **326.695 px**이고, 간격은 **202.40 px**입니다. 이 사진에는 교정값이 없어 결과는 픽셀로 표시합니다.

<a href="samples/OpenVisionLab.PhotoEdges/gap-masked.png"><img src="samples/OpenVisionLab.PhotoEdges/gap-masked.png" width="400" alt="아래 모서리를 가린 같은 사진. 위쪽 경계만 남고 간격은 측정되지 않는다"></a>

두 번째 사진에서는 회색 사각형으로 아래쪽 모서리를 가렸습니다. 같은 설정으로 다시 실행하면 위쪽 모서리만 잡힙니다. 결과는 `NoSupportedPair`, `widthPx`는 `null`입니다.

[원본 사진](samples/OpenVisionLab.PhotoEdges/input.png) · [가린 입력 사진](samples/OpenVisionLab.PhotoEdges/lower-rim-masked.png) · [실행 방법](samples/OpenVisionLab.PhotoEdges/README.md) · [평면 교정과 mm 환산](src/OpenVisionLab.Vision2D/README.md#teach-a-planar-calibration-and-measure-in-millimeters)

<a id="2d-quick-start"></a>
<a id="c에서-폭을-구하는-부분"></a>
<a id="c으로-두-경계-사이의-거리-구하기"></a>

### C#에서 간격 읽기

예제는 `RotatedCaliperTool.Measure`로 이미 찾은 위아래 직선을 `CaliperEdgePairSelection.Select`에 넘깁니다. 측정 방향 `(0, 1)`은 사진에서 수직 아래쪽입니다.

```csharp
const int stationPitch = 32;
var sectionCenter = new Point2d(306, 222);
var sectionDirection = new Point2d(0, 1);
var pair = CaliperEdgePairSelection.Select(new[] { upper.Fit }, new[] { lower.Fit },
    sectionCenter, sectionDirection, maximumParallelAngleDegrees: 3,
    maximumSupportDistancePx: stationPitch / 2.0, equivalentIntersectionPx: 0.35);

double? widthPx = pair.Measurement?.WidthPx;
```

결과 그림은 `gap.png`, 두 끝점과 간격은 `results.json`에 저장됩니다. [예제 코드](samples/OpenVisionLab.PhotoEdges/Program.cs) · [두 경계 선택 기준](src/OpenVisionLab.Vision2D/README.md#choose-a-supported-edge-pair)

## 기능별 모듈

<a id="blobtool"></a>

| 모듈 | 용도 |
| --- | --- |
| [Vision2D](src/OpenVisionLab.Vision2D/README.md) | 템플릿 매칭, 직선·원 피팅, 윤곽 측정, QR 코드 판독, 얼룩·스크래치 검사를 제공합니다. 라인 게이지와 회전 캘리퍼도 이 모듈에 있습니다. |
| [Vision2D.Blob](src/OpenVisionLab.Vision2D.Blob/README.md) | 붙어 있는 픽셀을 하나의 영역으로 묶고 면적과 모양에 따라 걸러냅니다. |
| [Vision3D](src/OpenVisionLab.Vision3D/README.md) | 높이 맵에서 단차와 비드 단면을 재고, XYZ 점군에서 형상을 측정합니다. 표면 정합과 메시 편차 검사도 지원합니다. [3D 도구 목록](docs/three-d-inspection.md#public-tool-catalog) |
| [Inspection](src/OpenVisionLab.Inspection/README.md) | 2D 도구를 순서대로 실행하거나 높이 맵 한 장을 검사하고, 각 단계의 결과를 읽습니다. |
| [Core](src/OpenVisionLab.Core/README.md) | 좌표와 직선을 계산하는 함수와 OpenCV 런타임을 제공합니다. |
| [Compute](src/OpenVisionLab.Compute/README.md) | CUDA를 지원하는 연산에서 GPU 가속을 요청합니다. GPU를 썼는지는 `AccelerationApplied`로 확인합니다. CPU로 전환했다면 `FallbackReason`에 이유가 나옵니다. |

기본값은 CPU입니다. CUDA 모듈을 연결하면 엣지 매칭의 일부 점수 계산과 3D `Median`·`LocalMedian` 필터에 GPU를 쓸 수 있습니다. 3D 표면 자세 검색은 CPU에서 실행합니다. [CUDA 지원 연산](src/OpenVisionLab.Compute/README.md#local-operations)

<a id="first-inspection-example"></a>
<a id="qr-configure-restore-and-explicit-inspection"></a>

<a id="부품별-검사-예제"></a>

## 다른 예제

- **위치가 달라진 대상 다시 찾기** · `FirstInspection`에 위치 기준이 될 특징을 한 번 등록합니다. 다음 사진에서 같은 특징을 찾으면 측정 영역도 따라 이동합니다. 저장한 레시피를 `load`로 열고 `inspect`로 검사하세요. [검사 예제](samples/OpenVisionLab.FirstInspection/SLOT_FIRST_USE.ko.md) · [명령과 종료 코드](docs/sdk-reference.md#first-inspection-example)
- **핀 누락과 표면 흠집** · `PinLayout`에서는 중간에 핀 하나가 빠져도 뒤쪽 핀의 번호가 밀리지 않습니다. `SurfaceAppearance`로는 얼룩이나 스크래치를 찾을 수 있습니다. 스크래치 검사 결과에는 검사할 수 있었던 픽셀 수도 들어 있습니다. [핀 예제](samples/OpenVisionLab.PinLayout) · [표면 검사 예제](samples/OpenVisionLab.SurfaceAppearance)
- **프레임 처리와 QR 코드** · 콘솔 예제는 저장된 프레임으로 대기열이 찼을 때의 동작과 취소·종료 처리를 보여 줍니다. QR 예제는 대상의 위치에 맞춰 판독 영역을 옮기고, 읽은 문자열을 미리 지정한 값과 비교합니다. [프레임 처리 예제](docs/sdk-reference.md#device-free-frame-host) · [QR 예제](docs/sdk-reference.md#qr-configure-restore-and-explicit-inspection)

<a id="장비-프로그램에서-호출할-때"></a>

### 내 코드에서 SDK 호출하기

`Mat`을 쓰는 2D 도구는 속성을 설정한 다음 `Execute`를 호출합니다. 입력 영상은 호출한 쪽에서 해제하세요. 출력 영상은 `VisionToolResult`가 소유하므로 사용을 마친 뒤 결과 객체를 해제합니다. 같은 도구 인스턴스에서는 설정 변경, 실행, 해제가 서로 겹치지 않도록 하세요. 저장한 파이프라인을 다시 열 때는 장비 프로그램에서 XML과 그 안에서 참조하는 파일을 함께 읽어야 합니다. [2D 기본 예제](docs/sdk-reference.md#2d-quick-start) · [파이프라인 XML](docs/sdk-reference.md#pipeline-usage)

네이티브 함수가 실행 중일 때 취소를 요청했다면, 호출이 끝난 다음에 도구를 다시 쓰거나 입력 영상을 해제하세요.

3D 검사에서는 단위, 좌표계, 측정에 필요한 유효 데이터 비율을 지정합니다. `NotMeasured`이면 공차와 비교할 측정값이 없습니다. 측정값이 나왔을 때도 치수가 공차 안에 드는지는 별도로 확인하세요. 입력이 여러 개이거나 메시를 다룰 때는 해당 도구의 API를 직접 호출하세요. [3D 기본 예제](docs/sdk-reference.md#3d-quick-start) · [3D 입력과 결과](docs/three-d-inspection.md)

<a id="packaging-notes"></a>

## 빌드와 오프라인 설치

라이브러리의 대상 프레임워크는 `netstandard2.0`이고, 함께 제공하는 네이티브 런타임은 Windows x64용입니다. 패키지를 참조하는 예제는 .NET 8과 .NET Framework 4.8(x64)에서 검증했습니다. 한 프로그램에서는 모든 SDK 패키지를 같은 버전으로 맞추세요. 소스 프로젝트를 직접 참조한다면 OpenCvSharp의 관리형 DLL과 네이티브 DLL도 함께 준비하세요. [소스 빌드](docs/sdk-reference.md#clone-and-develop-on-another-pc) · [참조 설정](docs/sdk-reference.md#installation-and-references)

오프라인 장비에서는 [New-SdkOfflineKit.ps1](eng/New-SdkOfflineKit.ps1)로 만든 로컬 패키지 폴더를 쓸 수 있습니다. SDK 패키지 6개와 버전, 소스 커밋, 의존 패키지 캐시, 새 출력 폴더를 지정하면 로컬 피드와 `NuGet.Config`, 파일 목록이 생깁니다. 장비로 복사한 뒤 `-VerifyOnly`로 파일을 확인하세요. 복원에 필요한 .NET SDK, 런타임, 타기팅 팩은 장비에 미리 설치해야 합니다. [오프라인 패키지 검사](eng/Test-SdkArtifactConsumers.ps1)

[GitHub Actions](.github/workflows/build.yml)는 패키지를 빌드하고 검사한 뒤 XML과 JSON 보고서만 업로드합니다. 예전 사전 릴리스의 패키지를 쓴다면 `.nupkg` 6개의 SHA-256을 릴리스 페이지에 있는 값과 비교하세요.

## 관련 문서

[SDK 참조](docs/sdk-reference.md) · [문서 색인](docs/README.md) · [2.9.1에서 3.0으로 이전](docs/MIGRATING_LIB_2_9_1_TO_OPENVISIONLAB_3_0.md)

- [캘리퍼 품질 설정](src/OpenVisionLab.Vision2D/README.md#rotated-caliper-line-and-circle)과 [파이프라인 예제](samples/OpenVisionLab.FirstInspection/caliper-quality.pipeline.xml). 직선을 찾은 뒤에도 잔차 등의 품질 조건을 만족해야 측정 결과를 채택합니다. 품질 평가를 끄면 상태는 `NotEvaluated`입니다.
- [매칭 후보와 결과](docs/OBJECT_CANDIDATE_CONTRACT.md), [엣지 기반 매칭](docs/EDGE_BASED_UNIQUE_MATCH_V1.md), [Auto MPoint](docs/AUTO_MPOINT_V1.md). 회전각과 배율을 함께 바꿔 검색할 때 [자세 탐색 설정](src/OpenVisionLab.Vision2D/OpenCV/Tool/MatchingPoseGrid.cs)에서 허용하는 조합은 최대 10,000개입니다.
- 기본 제공 네이티브 런타임에서는 `SiftTool`이 ORB를 사용합니다. 검출기 선택과 실행 조건은 [Vision2D 안내](src/OpenVisionLab.Vision2D/README.md)에 설명돼 있습니다.
- [OpenVisionLab](https://github.com/Noah8218/OpenVisionLab)은 2D 워크벤치, [OpenVisionLab 3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio)는 3D 워크벤치입니다. 프로그램마다 사용하는 SDK 버전이 다를 수 있습니다.

## 라이선스와 재배포

OpenVisionLab이 작성한 코드는 [MIT 라이선스](LICENSE)를 따릅니다. 재배포할 때는 [NOTICE](NOTICE)의 저작권·기여자 표기를 유지하세요. Core에 포함된 OpenCvSharp/OpenCV 바이너리의 상업적 재배포에는 프로젝트 배포 또는 법무 책임자의 승인이 필요합니다. 최종 고지문, Intel 고지 조건, 배포 절차에 대한 승인은 아직 대기 중입니다. [Core 고지](src/OpenVisionLab.Core/ThirdParty/NOTICE.md) · [바이너리 출처](src/OpenVisionLab.Core/ThirdParty/provenance.json) · [재배포 확인 사항](docs/THIRD_PARTY_REDISTRIBUTION_CLEARANCE_CHECKLIST.md)
