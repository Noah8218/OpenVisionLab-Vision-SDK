# OpenVisionLab Vision SDK

[English](README.md) · **한국어**

C#과 OpenCvSharp로 만든 컴퓨터 비전 라이브러리입니다. OpenVisionLab 2D 워크벤치에서 쓰는 알고리즘을 C# 프로그램에서도 직접 호출할 수 있습니다. 3D에서는 높이 맵과 XYZ 점군을 다룹니다.

<a href="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-ko.gif"><img src="https://raw.githubusercontent.com/Noah8218/Noah8218/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-challenge-mobile-ko.gif" width="360" alt="실제 기판에서 Blob을 고르고 회전한 패턴을 찾는 과정부터 3D 단차 측정까지"></a>

[GIF에 사용한 사진과 데이터](https://github.com/Noah8218/Noah8218/blob/ba766a13ef3b6951aa56b84afa2b8b2dfb6f6651/assets/vision-sdk-inspection-credits.md) · [예제 실행](#run-the-photo-examples) · [OpenVisionLab 2D](https://github.com/Noah8218/OpenVisionLab)

## 엣지 검출과 직선 피팅

같은 Raspberry Pi 기판 사진입니다. Canny를 쓰면 USB 글자와 둥근 납땜 자국의 테두리까지 흰 선으로 나타납니다. 두 커넥터의 마주 보는 모서리만 찾을 때는 사진에 검색 구간 두 곳을 지정합니다. 청록색 점은 그 구간에서 찾은 경계점이고, 노란 선은 그 점에 맞춘 직선입니다.

<a href="samples/OpenVisionLab.PhotoEdges/edges.png"><img src="samples/OpenVisionLab.PhotoEdges/edges.png" width="320" alt="Canny 결과. 검정 바탕에 커넥터와 글자의 경계가 흰색으로 보인다"></a>
<a href="samples/OpenVisionLab.PhotoEdges/lines.png"><img src="samples/OpenVisionLab.PhotoEdges/lines.png" width="320" alt="원본 사진 위에 표시한 두 직선과 각 직선을 구하는 데 쓰인 점들"></a>

위아래에서 각각 15곳을 훑었고, 각 직선에 14점을 사용했습니다. 두 도구 모두 같은 흑백 사진을 입력으로 받습니다.

[입력 사진](samples/OpenVisionLab.PhotoEdges/input.png) · [실행 예제](samples/OpenVisionLab.PhotoEdges/README.md) · [호출 코드](samples/OpenVisionLab.PhotoEdges/Program.cs) · [SDK의 Canny 호출부](src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeDetectionTool.cs) · [직선 피팅 구현](src/OpenVisionLab.Vision2D/OpenCV/Tool/RotatedCaliperTool.cs)

## 엣지 기반 템플릿 매칭

Xbox One 기판에서 인덕터 하나를 잘라 템플릿으로 등록했습니다. 아래는 같은 사진을 17° 돌려 다시 찾은 결과입니다. SDK가 구한 각도는 **16.96°**, 점수는 **99.0/100**입니다. 사진에서 인덕터 일부를 디지털로 가리자 점수가 검출 기준 63에 못 미쳐 위치를 반환하지 않았습니다.

<img src="docs/images/pcb-edge-match.png" width="400" alt="회전한 Xbox 기판에서 찾은 인덕터. SDK가 초록색 점으로 일치하는 윤곽을 표시했다">

[템플릿](samples/OpenVisionLab.PhotoMatching/images/inductor.png) · [가린 사진](samples/OpenVisionLab.PhotoMatching/images/covered.png) · [실행 예제](samples/OpenVisionLab.PhotoMatching/README.md) · [호출 코드](samples/OpenVisionLab.PhotoMatching/Program.cs) · [매칭 점수 계산](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/blob/3212bf43a8a5f7fe9f707f22eb0f32f1d55eaf0a/src/OpenVisionLab.Vision2D/OpenCV/Tool/EdgeBasedTemplateMatchingTool.cs#L1941)

## Blob 분석

납땜 패드에서 빛이 반사된 부분은 **393 px²**, 바로 옆 IC 핀에서 밝게 보이는 부분은 **394 px²**입니다. 면적만 보면 둘 다 통과합니다.

<img src="docs/images/blob-pad-lead-ko.png" width="400" alt="같은 기판의 납땜 패드와 IC 핀 확대. 밝은 영역의 면적은 각각 393, 394 제곱픽셀이다">

이 사진에서 밝은 영역은 161개입니다. 면적 범위를 300–2,000 px²로 좁히면 32개, 채움률과 길쭉한 정도까지 적용하면 5개가 남습니다. 눈으로 표시해 둔 패드 여섯 곳 중 한 곳은 채움률이 낮아 함께 빠졌습니다.

[입력 사진](samples/OpenVisionLab.PhotoBlobs/pcb2-0939.jpg) · [실행 예제와 사진 출처](samples/OpenVisionLab.PhotoBlobs/README.md) · [필터 설정 코드](samples/OpenVisionLab.PhotoBlobs/Program.cs) · [Blob 구현](src/OpenVisionLab.Vision2D.Blob/BlobTool.cs)

사진은 Yang Zou 외 연구진의 [VisA](https://registry.opendata.aws/visa/)에서 가져왔습니다. 두 영역을 잘라 확대하고 검출 결과를 표시했습니다. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)

<a id="clone-and-develop-on-another-pc"></a>
<a id="run-the-photo-examples"></a>

## 내 PC에서 실행하기

현재 소스 버전은 **3.4.2**입니다. [GitHub에 올라온 패키지](https://github.com/Noah8218/OpenVisionLab-Vision-SDK/releases/tag/v3.3.0-rc.2)는 3.3.0-rc.2이므로, 이 예제에는 저장소에서 직접 만든 3.4.2 패키지를 사용합니다. [변경 이력](CHANGELOG.md)

Windows x64, PowerShell 7, [.NET SDK 8.0.423](global.json)이 필요합니다. 저장소 루트에서 다음 명령을 실행하세요. nuget.org는 의존 패키지를 받을 수 있도록 켜 두세요. Windows Server에서는 번들 OpenCV 런타임에 Media Foundation도 필요합니다.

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

기본 예제는 포함된 기판 사진을 읽습니다. `artifacts/photo-edges`에서 `edges.png`, `lines.png`, `results.json`을 열어 보세요. 매칭과 Blob 예제도 같은 패키지 폴더를 사용합니다.

## 슬롯 폭 재기

[측정 예제](samples/OpenVisionLab.MeasurementDemo/README.md)는 시험용 흑백 영상을 직접 만듭니다. 청록색 점은 왼쪽 벽, 주황색 점은 오른쪽 벽에서 찾은 경계점입니다. 폭을 잰 위치에는 두 벽을 잇는 노란 선이 그려집니다.

| 양쪽 벽을 찾은 영상 | 오른쪽 벽이 없는 영상 |
| --- | --- |
| ![왼쪽과 오른쪽 벽에서 각각 9점을 찾고 노란 선을 따라 폭 20픽셀을 측정한 결과](docs/images/measurement-slot-normal.png) | ![왼쪽 벽에서만 9점을 찾아 폭을 측정할 수 없는 결과](docs/images/measurement-slot-missing.png) |
| 폭 20 px. 예제의 교정값으로 환산하면 10 mm입니다. | 상태는 `NoSupportedPair`이고 폭은 `null`입니다. |

같은 설정으로 더 넓은 슬롯을 재면 24 px, 12 mm가 나옵니다. 여기서 mm 값은 합성 교정 격자를 기준으로 합니다. 실물 치수를 재려면 `PlanarCalibrationTeaching.Teach`에 교정판의 도면 좌표와 영상에서 찾은 대응점을 넘겨 측정 평면을 교정하세요. [평면 교정 방법](src/OpenVisionLab.Vision2D/README.md#teach-a-planar-calibration-and-measure-in-millimeters)

같은 로컬 피드로 [측정 예제](samples/OpenVisionLab.MeasurementDemo/README.md)를 실행하면 정상 영상과 오른쪽 벽이 없는 영상의 오버레이, 코너 검출 결과, 측정 좌표가 담긴 `results.json`을 확인할 수 있습니다.


```powershell
$demo = 'samples/OpenVisionLab.MeasurementDemo/OpenVisionLab.MeasurementDemo.csproj'
dotnet restore $demo -p:SdkPackageVersion=3.4.2 "-p:RestoreAdditionalProjectSources=$feed"
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
dotnet run --project $demo -c Release --no-restore -p:SdkPackageVersion=3.4.2 -- artifacts/measurement-demo
```

<a id="2d-quick-start"></a>

### C#에서 폭을 구하는 부분

`RotatedCaliperTool.Measure`가 각 벽을 찾고, 3.4.0에 추가된 `CaliperEdgePairSelection.Select`가 두 벽 사이의 폭을 구합니다. `leftSettings`와 `rightSettings`에는 각 벽을 찾을 위치와 방향을 지정합니다. `sectionCenter`와 `sectionDirection`은 원본 영상에서 폭을 잴 단면의 중심과 방향입니다. 이 예제의 단면은 왼쪽에서 오른쪽으로 향합니다. [전체 코드](samples/OpenVisionLab.MeasurementDemo/Program.cs)

```csharp
var left = RotatedCaliperTool.Measure(image, leftSettings);
var right = RotatedCaliperTool.Measure(image, rightSettings);

var pair = CaliperEdgePairSelection.Select(
    new[] { left }, new[] { right }, sectionCenter, sectionDirection,
    maximumParallelAngleDegrees: 3, maximumSupportDistancePx: 2, equivalentIntersectionPx: 0.35);

double? widthPx = pair.Measurement?.WidthPx;
```

한쪽에 경계 후보가 여러 개라면 해당 후보들을 모두 `Select`에 넘깁니다. 공차와 비교하기 전에 `pair.Status`를 확인하세요. 서로 다른 벽 쌍이 모두 가능하면 `Ambiguous`, 지정한 단면에서 폭을 잴 수 있는 쌍이 없으면 `NoSupportedPair`를 반환합니다. [두 경계 선택 기준](src/OpenVisionLab.Vision2D/README.md#choose-a-supported-edge-pair)

## 기능별 모듈

<a id="blobtool"></a>

| 모듈 | 용도 |
| --- | --- |
| [Vision2D](src/OpenVisionLab.Vision2D/README.md) | 템플릿으로 부품 위치를 찾고, 선·원·윤곽을 측정합니다. 라인 게이지와 회전 캘리퍼, QR 판독, 얼룩·스크래치 검사도 여기에 있습니다. |
| [Vision2D.Blob](src/OpenVisionLab.Vision2D.Blob/README.md) | 서로 연결된 픽셀을 하나의 물체로 묶고 면적이나 형상으로 걸러냅니다. |
| [Vision3D](src/OpenVisionLab.Vision3D/README.md) | 높이 맵에서 단차와 비드 단면을 잽니다. XYZ 점군의 기하 측정, 표면 정합, 메시 편차 검사도 지원합니다. [3D 도구 목록](docs/three-d-inspection.md#public-tool-catalog) |
| [Inspection](src/OpenVisionLab.Inspection/README.md) | 2D 도구나 단일 높이 맵 검사를 순서대로 실행하고 각 검사 결과를 읽습니다. |
| [Core](src/OpenVisionLab.Core/README.md) | 좌표·직선 계산과 OpenCV 런타임을 제공합니다. |
| [Compute](src/OpenVisionLab.Compute/README.md) | 지원 연산에 CUDA를 요청합니다. 실제 가속 여부와 CPU로 전환한 이유는 결과의 `AccelerationApplied`와 `FallbackReason`에서 확인합니다. |

기본 연산은 CPU에서 실행합니다. 별도 CUDA 모듈을 연결하면 일부 에지 매칭 점수 계산과 3D Median/LocalMedian 필터를 가속할 수 있습니다. 3D 표면 자세 검색은 CPU에서 실행합니다. [연산별 지원 범위](src/OpenVisionLab.Compute/README.md#local-operations)

<a id="first-inspection-example"></a>
<a id="qr-configure-restore-and-explicit-inspection"></a>

## 부품별 검사 예제

- **촬영할 때마다 부품 위치가 달라지는 경우** · `FirstInspection`은 기준부를 학습하고, 다음 영상에서 그 위치를 찾아 측정 영역을 함께 옮깁니다. 저장한 레시피는 `load`로 열고 `inspect`로 검사합니다. [슬롯 폭 검사 따라 하기](samples/OpenVisionLab.FirstInspection/SLOT_FIRST_USE.ko.md) · [명령과 종료 코드](docs/sdk-reference.md#first-inspection-example)
- **핀 누락과 표면 흠집** · `PinLayout`은 중간에 핀이 빠져도 뒤쪽 핀의 이름을 유지합니다. `SurfaceAppearance`는 얼룩이나 스크래치를 검사합니다. 스크래치 검사 결과에는 실제로 검사할 수 있었던 픽셀 수도 들어 있습니다. [핀 예제](samples/OpenVisionLab.PinLayout) · [표면 검사 예제](samples/OpenVisionLab.SurfaceAppearance)
- **프레임 처리와 QR 판독** · 콘솔 예제에서 저장된 프레임으로 큐가 찼을 때의 처리, 취소, 종료를 확인할 수 있습니다. QR 예제는 부품 위치에 맞춰 판독 영역을 옮기고 읽은 문자열을 기댓값과 비교합니다. [프레임 처리 예제](docs/sdk-reference.md#device-free-frame-host) · [QR 예제](docs/sdk-reference.md#qr-configure-restore-and-explicit-inspection)

### 장비 프로그램에서 호출할 때

`Mat`을 입력받는 2D 도구는 속성을 설정한 뒤 `Execute`를 호출합니다. 입력 영상은 호출자가 관리합니다. 출력 영상은 `VisionToolResult`가 소유하므로 결과를 읽은 뒤 해제하세요. 같은 도구 인스턴스의 설정·실행·해제는 한 번에 하나씩 처리합니다. 파이프라인을 저장할 때는 XML 설정과 그 설정이 참조하는 파일을 장비 프로그램에서 관리합니다. [2D 기본 예제](docs/sdk-reference.md#2d-quick-start) · [파이프라인 XML](docs/sdk-reference.md#pipeline-usage)

취소를 요청했을 때 네이티브 함수가 실행 중이면 해당 호출이 끝날 때까지 기다린 뒤 도구를 다시 사용하거나 입력 영상을 해제하세요.

3D 검사에서는 단위, 좌표계, 측정에 필요한 유효 데이터 비율을 지정하세요. 검사가 정상적으로 실행돼도 치수가 공차를 벗어날 수 있습니다. `NotMeasured`이면 공차와 비교할 측정값이 없습니다. 입력이 여러 개이거나 메시를 다루는 도구는 해당 API를 직접 호출합니다. [3D 기본 예제](docs/sdk-reference.md#3d-quick-start) · [3D 입력과 결과](docs/three-d-inspection.md)

<a id="packaging-notes"></a>

## 빌드와 오프라인 설치

라이브러리는 `netstandard2.0`을 대상으로 하며, 번들 네이티브 런타임은 Windows x64용입니다. 패키지 참조 방식은 .NET 8과 .NET Framework 4.8/x64에서 검증했습니다. 한 프로그램에서 사용하는 SDK 패키지 버전은 통일하세요. 소스 프로젝트를 직접 참조할 때는 OpenCvSharp의 관리형 DLL과 네이티브 DLL도 함께 준비해야 합니다. [소스 빌드](docs/sdk-reference.md#clone-and-develop-on-another-pc) · [참조 설정](docs/sdk-reference.md#installation-and-references)

오프라인 장비에 옮길 때는 [New-SdkOfflineKit.ps1](eng/New-SdkOfflineKit.ps1)에 SDK 패키지 6개, 패키지 버전과 소스 커밋, 의존 패키지 캐시, 새 출력 폴더를 지정합니다. 스크립트가 로컬 피드와 `NuGet.Config`, 파일 목록을 만듭니다. 복사 후 `-VerifyOnly`로 파일을 대조하세요. 장비에는 필요한 .NET SDK, 런타임과 타기팅 팩을 미리 설치해야 합니다. [오프라인 패키지 검사](eng/Test-SdkArtifactConsumers.ps1)

공개 저장소의 [CI](.github/workflows/build.yml)는 패키지를 만들어 검사한 뒤 XML·JSON 보고서만 올립니다. 예전 사전 릴리스의 패키지를 사용할 때는 내려받은 `.nupkg` 6개의 SHA-256을 릴리스 페이지의 목록과 대조하세요.

## 관련 문서

[SDK 참조](docs/sdk-reference.md) · [문서 색인](docs/README.md) · [2.9.1에서 3.0으로 이전](docs/MIGRATING_LIB_2_9_1_TO_OPENVISIONLAB_3_0.md)

- [캘리퍼 품질 설정](src/OpenVisionLab.Vision2D/README.md#rotated-caliper-line-and-circle)과 [파이프라인 예제](samples/OpenVisionLab.FirstInspection/caliper-quality.pipeline.xml). 선을 찾았어도 품질 기준을 벗어날 수 있습니다. 품질 평가를 끄면 `NotEvaluated`를 반환합니다.
- [매칭과 물체 후보](docs/OBJECT_CANDIDATE_CONTRACT.md), [에지 매칭](docs/EDGE_BASED_UNIQUE_MATCH_V1.md), [Auto MPoint](docs/AUTO_MPOINT_V1.md). [자세 탐색 설정](src/OpenVisionLab.Vision2D/OpenCV/Tool/MatchingPoseGrid.cs)에서 활성 각도·배율 조합의 탐색 상한은 10,000개입니다.
- 번들 네이티브 런타임에서 `SiftTool`은 ORB 검출기를 사용합니다. 검출기와 실행 방식은 [2D 패키지 안내](src/OpenVisionLab.Vision2D/README.md)에서 확인할 수 있습니다.
- [OpenVisionLab](https://github.com/Noah8218/OpenVisionLab)은 2D 워크벤치이고 [OpenVisionLab 3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio)는 3D 워크벤치입니다. 두 프로그램은 각자 사용할 SDK 버전을 지정합니다.

## 라이선스와 재배포

OpenVisionLab이 작성한 코드는 [MIT 라이선스](LICENSE)를 따릅니다. 재배포 시 [NOTICE](NOTICE)의 저작권·기여자 표기를 유지하세요. Core에 포함된 OpenCvSharp/OpenCV 바이너리를 상업적으로 재배포하려면 최종 고지, Intel 조건, 배포 방식에 대해 프로젝트 배포 또는 법무 책임자의 승인이 필요합니다. 현재 이 승인은 대기 중입니다. [Core 고지](src/OpenVisionLab.Core/ThirdParty/NOTICE.md) · [바이너리 출처](src/OpenVisionLab.Core/ThirdParty/provenance.json) · [승인 점검표](docs/THIRD_PARTY_REDISTRIBUTION_CLEARANCE_CHECKLIST.md)
