[CmdletBinding(DefaultParameterSetName = 'Regression')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Regression')][string] $SampleAssembly,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory, ParameterSetName = 'Prepare')][switch] $PrepareOnly
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
if (-not $PrepareOnly) { $dll = (Resolve-Path -LiteralPath $SampleAssembly).Path }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Select a new output directory for the generated fixtures and reports.' }
$null = New-Item -ItemType Directory -Path $output

# Author source pixels independently of the SDK's locator, coordinate transform and caliper.
# Tilt is clockwise in the image. The reference pivot is inside an asymmetric datum,
# and the machined slot is outside the datum template.
function Write-SlotImage([string] $Name, [double] $Tilt, [int] $ShiftX, [int] $ShiftY, [double] $Width, [string] $Condition) {
    $cols = 270
    $rows = 178
    $radians = $Tilt * [Math]::PI / 180
    $cosine = [Math]::Cos($radians)
    $sine = [Math]::Sin($radians)
    $pixels = [byte[]]::new($cols * $rows)
    for ($y = 0; $y -lt $rows; $y++) {
        for ($x = 0; $x -lt $cols; $x++) {
            $dx = $x - (72 + $ShiftX)
            $dy = $y - (69 + $ShiftY)
            $rx = 72 + $cosine * $dx + $sine * $dy
            $ry = 69 - $sine * $dx + $cosine * $dy
            $ink = ($rx -ge 50 -and $rx -lt 59 -and $ry -ge 47 -and $ry -lt 88) -or
                ($rx -ge 52 -and $rx -lt 92 -and $ry -ge 77 -and $ry -lt 86) -or
                ($rx -ge 64 -and $rx -lt 77 -and $ry -ge 49 -and $ry -lt 59) -or
                ($rx -ge 81 -and $rx -lt 91 -and $ry -ge 56 -and $ry -lt 68)
            $gray = 201
            if ($ink -and $Condition -ne 'NoDatum') { $gray = 31 }
            if ($Condition -eq 'MissingKey' -and $rx -ge 80 -and $rx -lt 92 -and $ry -ge 55 -and $ry -lt 69) { $gray = 201 }
            if ([Math]::Abs($ry - 110) -lt 31) {
                # Smooth the intensity across each independently authored edge.
                $left = 184.19 - $Width / 2
                $right = 184.19 + $Width / 2
                if ($Condition -eq 'MissingEdge') { $right += 35 }
                $inside = [Math]::Min($rx - $left, $right - $rx)
                $blend = 1 / (1 + [Math]::Exp(-1.4 * $inside))
                $gray = [Math]::Round($gray * (1 - $blend) + 27 * $blend)
                $secondWall = $Condition -eq 'ExtraWall' -or
                    ($Condition -eq 'EndStationWall' -and [Math]::Abs($ry - 122) -lt 1.5) -or
                    ($Condition -eq 'CenterStationWall' -and [Math]::Abs($ry - 110) -lt 1.5)
                if ($secondWall -and $rx -ge 176 -and $rx -lt 179) { $gray = 200 }
            }
            $pixels[$y * $cols + $x] = [byte]$gray
        }
    }
    if ($Condition -eq 'DuplicateDatum') {
        for ($y = 41; $y -lt 97; $y++) {
            [Buffer]::BlockCopy($pixels, $y * $cols + 43, $pixels, $y * $cols + 107, 58)
        }
    }
    $path = Join-Path $output "$Name.pgm"
    $file = [IO.File]::Create($path)
    try {
        $header = [Text.Encoding]::ASCII.GetBytes("P5`n$cols $rows`n255`n")
        $file.Write($header, 0, $header.Length)
        $file.Write($pixels, 0, $pixels.Length)
    } finally { $file.Dispose() }
    return $path
}

function Run-Sample([string] $Name, [string[]] $Arguments, [int] $ExpectedExitCode) {
    $log = Join-Path $output "$Name.json"
    $stdout = & dotnet $dll @Arguments 2> (Join-Path $output "$Name.stderr.log")
    $code = $LASTEXITCODE
    $stdout | Set-Content -Encoding utf8 -LiteralPath $log
    if ($code -ne $ExpectedExitCode) { throw "$Name returned $code, expected $ExpectedExitCode. See $log." }
    return ($stdout | Out-String | ConvertFrom-Json)
}

$edge = @{
    Y = 110; TangentAngleDegrees = -90; StationCount = 9; StationPitch = 3
    ScanLength = 14; ScanSampleCount = 15; TangentWidth = 2; TangentSampleCount = 3
    MinimumPointCount = 7; MinimumContrast = 4; MaximumRmsResidual = 0.5; MaximumResidual = 1
}
$recipe = @{
    Version = 1; Revision = 'synthetic-slot-v1'
    DatumRoi = @{ X = 43; Y = 41; Width = 58; Height = 56 }
    SearchRoi = @{ X = 12; Y = 10; Width = 171; Height = 123 }
    MinAngleDegrees = -10; MaxAngleDegrees = 10; AngleStepDegrees = 2; MinimumScore = 0.65
    MaxTranslationPx = 25; Section = @{ X = 184; Y = 110; AngleDegrees = 0 }
    Left = $edge + @{ X = 174; Polarity = 'Falling' }; Right = $edge + @{ X = 194; Polarity = 'Rising' }
    MaxNonparallelDegrees = 3; MinimumWidthPx = 18; MaximumWidthPx = 22
}
$settings = Join-Path $output 'recipe.json'
$recipe | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 $settings
$reference = Write-SlotImage 'reference' 0 0 0 20 'Normal'
$cases = @(
    @{ Name = 'clockwise'; Tilt = 6; X = 7; Y = -4; Width = 20; Mode = 'Normal'; Status = 'MeasuredPass'; Exit = 0 }
    @{ Name = 'wide'; Tilt = -6; X = -4; Y = 6; Width = 24; Mode = 'Normal'; Status = 'MeasuredFail'; Exit = 2 }
    @{ Name = 'missing-edge'; Tilt = 0; X = 0; Y = 0; Width = 20; Mode = 'MissingEdge'; Status = 'NotMeasured'; Exit = 2 }
)
if (-not $PrepareOnly) {
    $cases += @(
        @{ Name = 'no-datum'; Tilt = 0; X = 0; Y = 0; Width = 20; Mode = 'NoDatum'; Status = 'NotMeasured'; Exit = 2 }
        @{ Name = 'ambiguous'; Tilt = 0; X = 0; Y = 0; Width = 20; Mode = 'DuplicateDatum'; Status = 'NotMeasured'; Exit = 2 }
        @{ Name = 'recovered'; Tilt = 0; X = 0; Y = 0; Width = 20; Mode = 'Normal'; Status = 'MeasuredPass'; Exit = 0 }
    )
}
foreach ($case in $cases) {
    $case.Image = Write-SlotImage $case.Name $case.Tilt $case.X $case.Y $case.Width $case.Mode
}
if ($PrepareOnly) { return $output }

$jointRecipe = $recipe.Clone()
$jointRecipe.MinimumScore = .40
$jointRecipe.DatumSupport = @{Regions=@(@{X=3;Y=3;Width=18;Height=45},@{X=35;Y=11;Width=17;Height=20});
    MinimumPointsPerRegion=8;MinimumAlignedCosine=.6;MinimumMagnitude=.15;MinimumRegionFraction=.65}
$jointRecipe.EdgePairSearch = @{MaximumLocalSupportPx=3;EquivalentIntersectionPx=.35}
$jointFile=Join-Path $output 'joint-recipe.json'
$jointBundle=Join-Path $output 'joint.bundle'
$jointRecipe|ConvertTo-Json -Depth 8|Set-Content $jointFile -Encoding utf8
$null=Run-Sample 'joint-teach' @('slot','teach',$reference,$jointFile,$jointBundle) 0
$joint=Run-Sample 'joint-reference' @('slot','inspect',$jointBundle,$reference) 0
if ($joint.DatumRegions.Count -ne 2 -or $joint.EdgePairs.Count -ne 9 -or [Math]::Abs($joint.WidthPx-20) -gt .6){throw 'Joint datum and supported edge pair did not recover analytic width.'}
foreach($test in @(@('MissingKey','Datum'),@('MissingEdge','SectionWidth'),@('ExtraWall','SectionWidth'))){
    $image=Write-SlotImage ("joint-"+$test[0]) 0 0 0 20 $test[0]
    $reject=Run-Sample ("joint-reject-"+$test[0]) @('slot','inspect',$jointBundle,$image) 2
    if($null -ne $reject.WidthPx -or $reject.Outcome.FailureStage -ne $test[1]){throw "Unexpected negative fixture outcome: $($test[0])"}
    if($test[0] -eq 'ExtraWall' -and $reject.Outcome.ErrorCode -ne 'AmbiguousEdgePairs'){throw 'Distinct supported wall locations must remain ambiguous.'}
}
# The same second edge is placed either at the end of the scan, at the
# measurement section, or along its entire length. Only the first is localizable.
$wideFit = $jointRecipe.Clone()
$wideFit.Left = $jointRecipe.Left.Clone()
$wideFit.Right = $jointRecipe.Right.Clone()
foreach ($wall in @($wideFit.Left,$wideFit.Right)) { $wall.MaximumRmsResidual=2; $wall.MaximumResidual=5 }
# The end-station perturbation tips the nine-point fit by about six degrees.
# Both fits must enter this control to exercise the common-band decision.
$wideFit.MaxNonparallelDegrees=8
$wideFit.EdgePairSearch=$jointRecipe.EdgePairSearch.Clone()
$wideFit.EdgePairSearch.MaximumLocalSupportPx=4
$wideFit.Revision = 'wide-fit-control'
$broadRecipe = Join-Path $output 'wide-fit.json'
$broadBundle = Join-Path $output 'wide-fit.bundle'
$wideFit | ConvertTo-Json -Depth 8 | Set-Content $broadRecipe -Encoding utf8
$null = Run-Sample 'wide-fit-teach' @('slot','teach',$reference,$broadRecipe,$broadBundle) 0
$loadedBroad = Run-Sample 'wide-fit-load' @('slot','load',$broadBundle) 0
if ($loadedBroad.Recipe.EdgePairSearch.PSObject.Properties['CommonSectionStations'] -or
    $loadedBroad.Recipe.EdgePairSearch.PSObject.Properties['WallWitness']) { throw 'An unset edge-pair option appeared in the legacy recipe.' }
$endWall = Write-SlotImage 'end-station-wall' 0 0 0 20 'EndStationWall'
$strict = Run-Sample 'wide-fit-ambiguity' @('slot','inspect',$broadBundle,$endWall) 2
if ($strict.Outcome.ErrorCode -ne 'AmbiguousEdgePairs' -or $strict.PSObject.Properties['SectionConsensus']) { throw 'Default broad policy changed.' }
$wideFit.Revision='common-section-fit'
$wideFit.EdgePairSearch.CommonSectionStations = 7
$localRecipe=Join-Path $output 'common-fit.json'
$localBundle=Join-Path $output 'common-fit.bundle'
$wideFit | ConvertTo-Json -Depth 8 | Set-Content $localRecipe -Encoding utf8
$null = Run-Sample 'common-fit-teach' @('slot','teach',$reference,$localRecipe,$localBundle) 0
$local=Run-Sample 'common-end-wall' @('slot','inspect',$localBundle,$endWall) 0
if ($local.SectionConsensus.Reason -ne 'SharedObservationsRefit' -or [Math]::Abs($local.WidthPx-20) -gt .6) { throw 'Could not resolve distant divergent station.' }
foreach ($side in 'Left','Right') {
    $selection = $local.SectionConsensus.($side+'Selection')
    $used = @($local.SectionConsensus.Edges | Where-Object { $_.Side -eq $side -and $_.Selection -eq $selection })
    if ($used.Count -ne 1 -or $used[0].UsedPointIds.Count -ne 7) { throw 'Selected local wall evidence is incomplete.' }
}
foreach($condition in 'CenterStationWall','ExtraWall'){
    $sourceFile=Write-SlotImage ("common-input-"+$condition) 0 0 0 20 $condition
    $item=Run-Sample ("common-reject-"+$condition) @('slot','inspect',$localBundle,$sourceFile) 2
    if ($item.Outcome.ErrorCode -ne 'AmbiguousEdgePairs' -or $null -ne $item.WidthPx -or $item.SectionConsensus.Reason -ne 'IncompleteOrDifferentLocalObservations') { throw "Conflicting section observation accepted: $condition" }
}
$missing=Run-Sample 'common-reject-missing' @('slot','inspect',$localBundle,(Join-Path $output 'joint-MissingEdge.pgm')) 2
if ($null -ne $missing.WidthPx -or $missing.Outcome.ErrorCode -ne 'NoSupportedEdgePair') { throw 'A missing wall was reconstructed.' }
$wideFit.EdgePairSearch.CommonSectionStations = 8
$badRecipe=Join-Path $output 'off-station-fit.json'
$wideFit | ConvertTo-Json -Depth 8 | Set-Content $badRecipe -Encoding utf8
$null=Run-Sample 'common-reject-shifted-grid' @('slot','teach',$reference,$badRecipe,(Join-Path $output 'invalid-grid.bundle')) 3
$bundle = Join-Path $output 'slot.bundle'
$null = Run-Sample 'teach' @('slot', 'teach', $reference, $settings, $bundle) 0
$loaded = Run-Sample 'load' @('slot', 'load', $bundle) 0
if ($loaded.InspectionPerformed -ne $false -or $loaded.ProbePerformed -ne $false) { throw 'Restoring the recipe must not inspect or probe.' }

foreach ($case in $cases) {
    $result = Run-Sample ($case.Name + '-result') @('slot', 'inspect', $bundle, $case.Image) $case.Exit
    if ($result.Status -ne $case.Status) { throw "$($case.Name) got $($result.Status), expected $($case.Status)." }
    if ($case.Status -eq 'NotMeasured') {
        if ($null -ne $result.WidthPx) { throw "$($case.Name) returned a width for a rejected frame." }
        if ($case.Mode -in @('NoDatum', 'DuplicateDatum') -and ($result.Outcome.FailureStage -ne 'Datum' -or $result.Edges.Count)) {
            throw "$($case.Name) reached downstream calipers despite a missing or ambiguous datum."
        }
        if ($case.Mode -eq 'DuplicateDatum' -and $result.MatchingError -ne 'MatchingAmbiguous') {
            throw 'A second matching instance was not reported as ambiguous.'
        }
    } elseif ($null -eq $result.WidthPx -or [Math]::Abs($result.WidthPx - $case.Width) -gt 0.6) {
        throw "$($case.Name) width $($result.WidthPx) differs from analytic width $($case.Width)."
    }
    Write-Output "$($case.Name) | $($result.Status) | $($result.WidthPx)"
}

# Opt in with material and void probes in reference-image pixels at two shared stations.
# Station IDs follow the calipers' -90 degree tangent and the probes straddle each taught wall.
$witnessRecipe = $wideFit.Clone()
$witnessRecipe.Revision = 'synthetic-slot-wall-witness'
$witnessRecipe.EdgePairSearch = $wideFit.EdgePairSearch.Clone()
$witnessRecipe.EdgePairSearch.CommonSectionStations = 7
$witnessRecipe.EdgePairSearch.WallWitness = @{
    ReferenceImageSha256 = (Get-FileHash -LiteralPath $reference).Hash
    MaterialIsBrighter = $true
    MinimumSideContrast = 20
    Stations = @(foreach ($id in 1, 7) {
        $y = $edge.Y + (4 - $id) * $edge.StationPitch
        @{
            Left = @{ StationId = $id; Material = @{ X = 169; Y = $y }; Void = @{ X = 175.5; Y = $y } }
            Right = @{ StationId = $id; Material = @{ X = 199; Y = $y }; Void = @{ X = 192; Y = $y } }
        }
    })
}
$witnessSettings = Join-Path $output 'wall-witness-recipe.json'
$witnessBundle = Join-Path $output 'wall-witness.bundle'
$witnessRecipe | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8 -LiteralPath $witnessSettings
$null = Run-Sample 'wall-witness-teach' @('slot', 'teach', $reference, $witnessSettings, $witnessBundle) 0
$selected = Run-Sample 'wall-witness-selected' @('slot', 'inspect', $witnessBundle, (Join-Path $output 'joint-ExtraWall.pgm')) 0
if ($selected.Status -ne 'MeasuredPass' -or $selected.WallWitness.DistinctSupportedPairs -ne 1 -or
    $selected.WallWitness.SupportedPairs -ge $selected.WallWitness.CandidatePairs -or
    [Math]::Abs($selected.LeftIntersection.X - 174.19) -gt .6 -or [Math]::Abs($selected.RightIntersection.X - 194.19) -gt .6 -or
    [Math]::Abs($selected.WidthPx - 20) -gt .6) { throw 'The taught probes did not identify the analytic walls through the extra return.' }

# The common-only control measured the same image by refitting its central stations.
$ambiguous = Run-Sample 'wall-witness-ambiguous' @('slot', 'inspect', $witnessBundle, $endWall) 2
if ($null -ne $ambiguous.WidthPx -or $ambiguous.Outcome.ErrorCode -ne 'AmbiguousWallWitnessPairs' -or
    $ambiguous.WallWitness.DistinctSupportedPairs -lt 2 -or $null -ne $ambiguous.WallWitness.LeftSelection -or
    $null -ne $ambiguous.WallWitness.RightSelection -or $ambiguous.PSObject.Properties['SectionConsensus']) {
    throw 'A common band must not identify one of several witnessed broad wall pairs.'
}
$missing = Run-Sample 'wall-witness-missing' @('slot', 'inspect', $witnessBundle, (Join-Path $output 'joint-MissingEdge.pgm')) 2
if ($null -ne $missing.WidthPx -or $missing.Outcome.ErrorCode -ne 'NoSupportedEdgePair') { throw 'The probes must refuse a missing wall.' }
$wide = Run-Sample 'wall-witness-wide' @('slot', 'inspect', $witnessBundle, (Join-Path $output 'wide.pgm')) 2
if ($wide.Status -ne 'MeasuredFail' -or !$wide.Outcome.MeasurementEstablished -or $wide.WallWitness.DistinctSupportedPairs -ne 1 -or
    [Math]::Abs($wide.WidthPx - 24) -gt .6) { throw 'The uniquely supported out-of-spec width must reach disposition.' }

$canceled = Run-Sample 'cancel' @('slot', 'inspect', $bundle, $reference, '--cancel-before') 130
if ($canceled.Outcome.Execution -ne 'Canceled') { throw 'Cancellation reported a completed inspection.' }

$damaged = Join-Path $output 'mismatched-recipe.bundle'
Copy-Item -LiteralPath $bundle -Destination $damaged
$zip = [IO.Compression.ZipFile]::Open($damaged, [IO.Compression.ZipArchiveMode]::Update)
try {
    $zip.GetEntry('recipe.json').Delete()
    $writer = [IO.StreamWriter]::new($zip.CreateEntry('recipe.json').Open())
    try { $writer.Write('{}') } finally { $writer.Dispose() }
} finally { $zip.Dispose() }
$invalid = Run-Sample 'mismatched-recipe' @('slot', 'load', $damaged) 3
if ($invalid.Outcome.Execution -ne 'Faulted') { throw 'A mismatched bundle was accepted.' }
$restored = Run-Sample 'restored-again' @('slot', 'inspect', $bundle, $reference) 0
if ($restored.Status -ne 'MeasuredPass' -or $restored.BundleSha256 -ne $loaded.BundleSha256) {
    throw 'Restoring the valid recipe after an invalid bundle lost its identity or measurement.'
}

# These declared identities and units are synthetic. They exercise the binding contract only.
$metricRecipe = $recipe.Clone()
$metricRecipe.Remove('MinimumWidthPx')
$metricRecipe.Remove('MaximumWidthPx')
$metricRecipe.MinimumWidthMm = 1.9
$metricRecipe.MaximumWidthMm = 2.1
$metricRecipe.Calibration = @{
    Approved = $true; ApprovalId = 'fixture-approval'; ApprovedBy = 'synthetic-check'
    ValidFromUtc = '2026-01-01T00:00:00Z'; ValidUntilUtc = '2027-01-01T00:00:00Z'
    Transform = @{
        Version = 1; CalibrationId = 'fixture-cal'; Revision = 'r1'; CameraId = 'fixture-camera'; SettingsRevision = 's1'
        Width = 270; Height = 178; Unit = 'mm'; UnitsPerPixel = 0.1; RotationDegrees = 0; TransformKind = 'Similarity'
        PixelOriginX = 0; PixelOriginY = 0; PhysicalOriginX = 0; PhysicalOriginY = 0; PixelXAxisSign = 1; PixelYAxisSign = 1
    }
}
$metricSettings = Join-Path $output 'metric-recipe.json'
$metricRecipe | ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8 $metricSettings
$metricBundle = Join-Path $output 'metric.bundle'
$null = Run-Sample 'teach-metric' @('slot', 'teach', $reference, $metricSettings, $metricBundle) 0
$capture = @{
    Version = 1; AcquisitionId = 'fixture-shot'; InputSha256 = (Get-FileHash -LiteralPath $reference).Hash
    CameraId = 'fixture-camera'; SettingsRevision = 's1'; CalibrationId = 'fixture-cal'; CalibrationRevision = 'r1'
    CapturedAtUtc = '2026-06-01T00:00:00Z'; Width = 270; Height = 178
}
$capturePath = Join-Path $output 'acquisition.json'
$capture | ConvertTo-Json | Set-Content -Encoding utf8 $capturePath
$physical = Run-Sample 'metric' @('slot','inspect',$metricBundle,$reference,'--acquisition',$capturePath) 0
if ($physical.Status -ne 'MeasuredPass' -or $null -eq $physical.WidthMm -or [Math]::Abs($physical.WidthMm - 2) -gt 0.06) {
    throw 'The valid synthetic acquisition did not supply the expected millimeter measurement.'
}
$capture.CapturedAtUtc = $metricRecipe.Calibration.ValidUntilUtc
$stalePath = Join-Path $output 'expired-acquisition.json'
$capture | ConvertTo-Json | Set-Content -Encoding utf8 $stalePath
$expired = Run-Sample 'expired' @('slot','inspect',$metricBundle,$reference,'--acquisition',$stalePath) 2
$unbound = Run-Sample 'unbound' @('slot','inspect',$metricBundle,$reference) 2
foreach ($result in @($expired, $unbound)) {
    if ($result.Status -ne 'MeasuredNotEvaluated' -or $result.Outcome.Decision -ne 'NotEvaluated' -or
        $null -ne $result.WidthMm -or $null -eq $result.WidthPx) { throw 'Unavailable physical calibration must preserve only the pixel measurement.' }
}
