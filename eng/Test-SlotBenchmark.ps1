#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SampleAssembly,
    [Parameter(Mandatory)][string] $OutputDirectory,
    # Optional output of Test-FixturedSlotSample.ps1. Its selected inputs are copied, not modified.
    [string] $FixtureDirectory
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$dll = (Resolve-Path -LiteralPath $SampleAssembly).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Select a new directory for the benchmark fixtures and reports.' }
[IO.Directory]::CreateDirectory($output) | Out-Null
$inputs = Join-Path $output 'inputs'
if ($FixtureDirectory) {
    $original = (Resolve-Path -LiteralPath $FixtureDirectory).Path
    [IO.Directory]::CreateDirectory($inputs) | Out-Null
    foreach ($name in 'slot.bundle','reference.pgm','clockwise.pgm','wide.pgm','missing-edge.pgm','ambiguous.pgm') {
        $source = Join-Path $original $name
        $copy = Join-Path $inputs $name
        [IO.File]::Copy($source, $copy, $false)
        if ((Get-Item -LiteralPath $source).Length -ne (Get-Item -LiteralPath $copy).Length -or
            (Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
            throw "Copied fixture differs from its source: $name"
        }
    }
} else {
    & (Join-Path $PSScriptRoot 'Test-FixturedSlotSample.ps1') -SampleAssembly $dll -OutputDirectory $inputs
}

function Write-Json([string] $Path, $Value) {
    [IO.File]::WriteAllText($Path, (ConvertTo-Json -InputObject $Value -Depth 12), [Text.UTF8Encoding]::new($false))
}
function Read-Json([string] $Path) { Get-Content -Raw -Encoding utf8 -LiteralPath $Path | ConvertFrom-Json }
function Require([bool] $Condition, [string] $Message) { if (-not $Condition) { throw $Message } }
function Pose([int] $Dx, [int] $Dy, [double] $Angle) {
    [ordered]@{ ReferenceX = 72; ReferenceY = 69; CurrentX = 72 + $Dx; CurrentY = 69 + $Dy; ClockwiseDegrees = $Angle }
}

# Independently authored truth uses the fixture generator's part frame and edges, never a matcher output.
# Move only the locator ink +13 px, leaving the original physical slot in place. Add a separate part-frame
# witness outside the locator search and the caliper scans. This exercises wrong-correspondence diagnosis.
$originalPixels = [IO.File]::ReadAllBytes((Join-Path $inputs 'reference.pgm'))
$header = [Text.Encoding]::ASCII.GetBytes("P5`n270 178`n255`n")
Require ($originalPixels.Length -eq $header.Length + 270 * 178 -and
    [Text.Encoding]::ASCII.GetString($originalPixels, 0, $header.Length) -ceq [Text.Encoding]::ASCII.GetString($header)) 'Unexpected synthetic P5 layout.'
$blank = [byte[]]$originalPixels.Clone()
for ($i = $header.Length; $i -lt $blank.Length; $i++) { $blank[$i] = 201 }
[IO.File]::WriteAllBytes((Join-Path $inputs 'blank.pgm'), $blank)
$decoy = [byte[]]$originalPixels.Clone()
for ($y = 41; $y -lt 97; $y++) {
    $row = $header.Length + $y * 270
    for ($x = 43; $x -lt 43 + 58 + 13; $x++) { $decoy[$row + $x] = 201 }
    [Buffer]::BlockCopy($originalPixels, $row + 43, $decoy, $row + 43 + 13, 58)
}
for ($y = 23; $y -le 27; $y++) {
    for ($x = 242; $x -le 246; $x++) { $decoy[$header.Length + $y * 270 + $x] = 75 }
}
[IO.File]::WriteAllBytes((Join-Path $inputs 'decoy.pgm'), $decoy)

function New-Case([string] $Id, [string] $Image, [string] $Class, $Width, $TruthPose, [string] $TruthSource) {
    $case = [ordered]@{
        Id = $Id; PartId = "synthetic-$Id"; LotId = 'synthetic-lot'; SessionId = 'synthetic-session'
        Image = "inputs/$Image"; ImageSha256 = (Get-FileHash -LiteralPath (Join-Path $inputs $Image)).Hash
        TruthClass = $Class
    }
    if ($null -ne $Width) { $case.TruthWidthPx = $Width }
    if ($null -ne $TruthPose) { $case.Pose = $TruthPose }
    if ($TruthSource) { $case.TruthSource = $TruthSource }
    return $case
}
$cases = @(
    New-Case 'S01' 'clockwise.pgm' 'Good' 20 (Pose 7 -4 6) 'Authored width 20 px and +6 degrees; fixture limits [18,22] px.'
    New-Case 'S02' 'wide.pgm' 'Bad' 24 (Pose -4 6 -6) 'Authored width 24 px and -6 degrees; fixture limits [18,22] px.'
    New-Case 'S03' 'missing-edge.pgm' 'Unknown' $null (Pose 0 0 0) 'Authored identity placement; opposing edge beyond the taught scan. No judged width.'
    New-Case 'S04' 'blank.pgm' 'Absent' $null $null 'Constant-gray image: no part, no datum and no dimensional truth.'
    New-Case 'S05' 'ambiguous.pgm' 'Unknown' $null $null 'Two copies of the taught ink; unique datum truth not assigned.'
    New-Case 'S06' 'decoy.pgm' 'Good' 20 (Pose 0 0 0) 'Stationary 20 px slot and separate stationary witness; distractor ink shifted right by 13 px.'
)
$dummyRecipe = Join-Path $output 'test-only-dummy-recipe.txt'
$dummyRuntime = Join-Path $output 'test-only-dummy-runtime.txt'
[IO.File]::WriteAllText($dummyRecipe, 'Schema fixture only; no external engine or recipe was executed.')
[IO.File]::WriteAllText($dummyRuntime, 'Importer self-test identity only. This is not a HALCON binary or an execution record.')
$manifest = [ordered]@{
    Version = 1; DatasetId = 'authored-slot-benchmark'; ConditionId = 'original-gray8'; Split = 'analytic-test'
    SectionId = 'slot-horizontal-110'; Unit = 'px'; Bundle = 'inputs/slot.bundle'
    BundleSha256 = (Get-FileHash -LiteralPath (Join-Path $inputs 'slot.bundle')).Hash; Cases = $cases
    ExpectedHalconRecipeSha256 = (Get-FileHash -LiteralPath $dummyRecipe).Hash
    ExpectedHalconRuntimeSha256 = (Get-FileHash -LiteralPath $dummyRuntime).Hash
}
$manifestPath = Join-Path $output 'manifest.json'
Write-Json $manifestPath $manifest

function Run-Benchmark([string] $Name, [string] $ManifestPath, [string] $ExternalPath, [int] $ExpectedCode) {
    $destination = Join-Path $output $Name
    $arguments = @('slot','benchmark',$ManifestPath,$destination)
    if ($ExternalPath) { $arguments += $ExternalPath }
    $stdout = & dotnet $dll @arguments 2> (Join-Path $output "$Name.stderr.log")
    $code = $LASTEXITCODE
    [IO.File]::WriteAllLines((Join-Path $output "$Name.stdout.log"), [string[]]$stdout)
    if ($code -ne $ExpectedCode) { throw "$Name exited $code; expected $ExpectedCode. See $Name.stdout.log and $Name.stderr.log." }
    if ($ExpectedCode -ne 0) { Require (-not (Test-Path -LiteralPath (Join-Path $destination 'summary.json'))) "$Name published a successful summary on rejection." }
    return $destination
}

$sdk = Run-Benchmark 'sdk-only' $manifestPath '' 0
$rows = Read-Json (Join-Path $sdk 'rows.json')
$stats = Read-Json (Join-Path $sdk 'summary.json')
Require ($rows.Count -eq 6 -and $stats.ManifestCaseCount -eq 6) 'Every declared case must survive into the comparison.'
Require ($null -eq $stats.Halcon -and $null -eq $stats.DetectedVsHalcon -and $null -eq $stats.ExternalProvenance) 'SDK-only run invented an external engine.'
Require ($stats.SdkDetected.Cases -eq 6 -and $stats.SdkDetected.Attempted -eq 6 -and $stats.SdkAtTruthPose.Attempted -eq 4 -and
    $stats.SdkAtTruthPose.NotRun -eq 2) 'Absent truth poses must be counted distinctly from a failed execution.'
Require ($stats.SdkDetected.WidthAccuracy.TruthAvailable -eq 3 -and $stats.SdkAtTruthPose.WidthAccuracy.Paired -eq 3) 'Truth-width denominator or paired truth-lane count differs.'
$byId = @{}; foreach ($row in $rows) { $byId.Add($row.Id, $row) }
foreach ($case in $cases) {
    $row = $byId[$case.Id]
    Require ($row.ImageSha256 -ceq $case.ImageSha256 -and $row.TruthClass -ceq $case.TruthClass -and $null -eq $row.Halcon) "Lost case identity: $($case.Id)"
    $ev = Join-Path $sdk $row.EvidenceDirectory
    Require ((Test-Path -LiteralPath (Join-Path $ev 'detected.json')) -and (Test-Path -LiteralPath (Join-Path $ev 'detected.png'))) "Missing detected evidence: $($case.Id)"
    if ($case.Contains('Pose')) {
        Require ((Test-Path -LiteralPath (Join-Path $ev 'at-truth-pose.json')) -and (Test-Path -LiteralPath (Join-Path $ev 'at-truth-pose.png'))) "Missing supplied-pose evidence: $($case.Id)"
    } else {
        Require ($null -eq $row.AtTruthPose -and $null -eq $row.PositionErrorPx -and $null -eq $row.AtTruthPoseMs -and
            -not (Test-Path -LiteralPath (Join-Path $ev 'at-truth-pose.json'))) "Fictitious truth evidence: $($case.Id)"
    }
    Require ($null -ne $row.ReadMs -and $row.ReadMs -ge 0 -and $null -ne $row.DetectedMs -and $row.DetectedMs -ge 0) 'Read and inspection timer boundaries missing.'
}
foreach ($id in 'S01','S02') {
    $row = $byId[$id]; $truth = $row.TruthWidthPx
    Require ($null -ne $row.Detected.WidthPx -and $null -ne $row.AtTruthPose.WidthPx -and
        [Math]::Abs($row.Detected.WidthPx - $truth) -lt 0.6 -and [Math]::Abs($row.AtTruthPose.WidthPx - $truth) -lt 0.6) "Independent width not reproduced: $id"
    Require ($null -ne $row.PositionErrorPx -and $row.PositionErrorPx -lt 1.5 -and $null -ne $row.AngleErrorDegrees -and $row.AngleErrorDegrees -lt 1) "Clockwise pose sign or reference pivot differs: $id"
}
Require ($byId['S01'].Detected.Decision -ceq 'Pass' -and $byId['S02'].Detected.Decision -ceq 'Fail') 'Nominal and over-limit slot judgments differ.'
Require ($null -eq $byId['S04'].Detected.WidthPx -and $null -eq $byId['S05'].Detected.WidthPx -and
    $null -eq $byId['S03'].AtTruthPose.WidthPx) 'Absent, ambiguous or missing wall evidence produced a width.'
Require ($byId['S06'].PositionErrorPx -gt 10 -and $null -eq $byId['S06'].Detected.WidthPx -and
    $null -ne $byId['S06'].AtTruthPose.WidthPx -and [Math]::Abs($byId['S06'].AtTruthPose.WidthPx - 20) -lt 0.6) 'Shifted distractor must separate locator failure from the known-pose caliper.'
Require ((Test-Path -LiteralPath (Join-Path $sdk 'report.html')) -and $stats.DetectedVsTruthPose.SecondOnlyMeasured -eq 1) 'Missing inspection report or truth-only width.'
$request = Read-Json (Join-Path $sdk 'external-request.json')
Require ($request.Cases.Count -eq 6 -and $request.ManifestSha256 -ceq (Get-FileHash -LiteralPath $manifestPath).Hash -and
    $request.ExpectedHalconRecipeSha256 -ceq $manifest.ExpectedHalconRecipeSha256 -and $request.ExpectedHalconRuntimeSha256 -ceq $manifest.ExpectedHalconRuntimeSha256) 'External request lost a frozen identity.'
foreach ($item in $request.Cases) {
    Require ((($item.PSObject.Properties.Name | Sort-Object) -join ',') -ceq 'Id,ImageSha256' -and
        $item.ImageSha256 -ceq $byId[$item.Id].ImageSha256) 'External request must expose only blinded case IDs and input hashes per case.'
}

# Exercise the import format with deliberate synthetic false decisions and variable timings.
# No HALCON installation, invocation, quality claim, or runtime measurement is involved.
$dummyRows = @(
    for ($i = $cases.Count - 1; $i -ge 0; $i--) {
        $c = $cases[$i]
        $o = [ordered]@{ Id = $c.Id; ImageSha256 = $c.ImageSha256; Status = 'NotMeasured'; Decision = 'NotEvaluated'; WidthPx = $null; ElapsedMs = [double]($i + 1); Reason = 'TEST_ONLY_UNMEASURED' }
        if ($c.Id -in 'S01','S02','S06') {
            $o.Status = 'Measured'
            $o.WidthPx = if ($c.Id -eq 'S01') { 23.0 } else { 20.0 }
            $o.Decision = if ($c.Id -eq 'S01') { 'Fail' } else { 'Pass' }
            $o.Remove('Reason')
        } elseif ($c.Id -eq 'S05') { $o.Status = 'Faulted'; $o.Reason = 'TEST_ONLY_FAULT' }
        $o
    }
)
$dummy = [ordered]@{ Version = 1; Engine = 'HALCON'; EngineVersion = 'TEST_ONLY_DUMMY_NO_ENGINE'; RunId = 'TEST_ONLY_IMPORT_NOT_A_VENDOR_RUN'
    RunKind = 'ImporterSelfTest'; RuntimeSha256 = (Get-FileHash -LiteralPath $dummyRuntime).Hash
    TimingScope = 'InspectionOnDecodedFrame'; DatasetId = $manifest.DatasetId; ConditionId = $manifest.ConditionId; Split = $manifest.Split
    SectionId = $manifest.SectionId; Unit = 'px'; ManifestSha256 = (Get-FileHash -LiteralPath $manifestPath).Hash
    RecipeSha256 = (Get-FileHash -LiteralPath $dummyRecipe).Hash; Rows = $dummyRows }
$dummyPath = Join-Path $output 'test-only-dummy-import.json'
Write-Json $dummyPath $dummy
$imported = Run-Benchmark 'test-only-import' $manifestPath $dummyPath 0
$importStats = Read-Json (Join-Path $imported 'summary.json')
$importRows = Read-Json (Join-Path $imported 'rows.json')
Require ([IO.File]::ReadAllText((Join-Path $imported 'report.html')).Contains('HALCON 실측 결과는 없습니다')) 'The HTML report must identify the importer self-test as synthetic.'
Require ($importStats.Halcon.Cases -eq 6 -and $importStats.Halcon.Measured -eq 3 -and $importStats.Halcon.NotMeasured -eq 2 -and
    $importStats.Halcon.Faulted -eq 1 -and $importStats.Halcon.FalseAcceptsOnBad -eq 1 -and $importStats.Halcon.FalseRejectsOnGood -eq 1 -and
    $importStats.ExternalProvenance.RunId -ceq $dummy.RunId -and $importStats.ExternalProvenance.RunKind -ceq 'ImporterSelfTest' -and
    $importStats.ExternalProvenance.RuntimeSha256 -ceq $dummy.RuntimeSha256) 'Contradictory dummy decisions, self-test classification or provenance disappeared from the importer.'
Require ($importStats.Halcon.WidthAccuracy.Paired -eq 3 -and $importStats.Halcon.WidthAccuracy.AbsoluteErrorPx.P50 -eq 3 -and
    $importStats.Halcon.WidthAccuracy.AbsoluteErrorPx.P95 -eq 4 -and $importStats.Halcon.InspectionMs.P50 -eq 3 -and
    $importStats.Halcon.InspectionMs.P95 -eq 6 -and $importStats.ExternalProvenance.FileSha256 -eq (Get-FileHash -LiteralPath $dummyPath).Hash) 'Synthetic nearest-rank percentiles or imported byte identity differ.'
foreach ($row in $importRows) {
    $expected = $dummyRows | Where-Object { $_.Id -ceq $row.Id }
    Require ($null -ne $row.Halcon -and $row.Halcon.Decision -ceq $expected.Decision -and $row.Halcon.ElapsedMs -eq $expected.ElapsedMs) 'External observations must join by case ID and hash, regardless of order.'
}
foreach ($name in 'wrong-image-hash','wrong-manifest-hash','partial','duplicate','wrong-unit','wrong-common-decision','invalid-runtime-hash','different-pinned-runtime') {
    $broken = Read-Json $dummyPath
    switch ($name) {
        'wrong-image-hash'    { $broken.Rows[0].ImageSha256 = '0' * 64 }
        'wrong-manifest-hash' { $broken.ManifestSha256 = '0' * 64 }
        'partial'             { $broken.Rows = $broken.Rows[0..($broken.Rows.Count - 2)] }
        'duplicate'           { $broken.Rows[1] = $broken.Rows[0] }
        'wrong-unit'          { $broken.Unit = 'mm' }
        'wrong-common-decision' { ($broken.Rows | Where-Object Id -CEQ 'S02').Decision = 'Fail' }
        'invalid-runtime-hash'  { $broken.RuntimeSha256 = 'invalid-digest' }
        'different-pinned-runtime' { $broken.RuntimeSha256 = '0' * 64 }
    }
    $path = Join-Path $output "$name-import.json"
    Write-Json $path $broken
    $null = Run-Benchmark "reject-$name" $manifestPath $path 3
}
$damagedManifest = Read-Json $manifestPath
$damagedManifest.Cases[0].ImageSha256 = '0' * 64
$damagedPath = Join-Path $output 'wrong-source-manifest.json'
Write-Json $damagedPath $damagedManifest
$null = Run-Benchmark 'reject-wrong-source' $damagedPath '' 3
Write-Output "Passed 6 analytic cases, 1 synthetic-only import, 8 invalid imports and 1 invalid source manifest. Evidence: $output"
