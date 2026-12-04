param(
    [Parameter(Mandatory)][string]$SampleAssembly,
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$manifest = Join-Path $FixtureDirectory 'manifest.json'
$selfTest = Join-Path $FixtureDirectory 'test-only-dummy-import.json'
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a fresh output directory.' }
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
function Save($name, $value) {
    $path = Join-Path $OutputDirectory $name
    [IO.File]::WriteAllText($path, ($value | ConvertTo-Json -Depth 14))
    return $path
}
function Import-Case($name, [string[]]$files, $expectedError) {
    $destination = Join-Path $OutputDirectory $name
    $reply = & dotnet $SampleAssembly slot benchmark $manifest $destination @files 2> "$destination.stderr"
    $code = $LASTEXITCODE
    $reply | Set-Content "$destination.stdout" -Encoding UTF8
    if ($expectedError) {
        if ($code -eq 0 -or (Test-Path $destination) -or ($reply | ConvertFrom-Json).Message -notlike "*$expectedError*") {
            throw "Incorrect rejection for $name. Read $destination.stdout"
        }
    } elseif ($code -ne 0) { throw "CLI failed for $name. Read $destination.stdout" }
}
$baseline = Get-Content $selfTest -Raw -Encoding UTF8 | ConvertFrom-Json
if ($baseline.RunKind -ne 'ImporterSelfTest') { throw 'Expected a synthetic importer fixture.' }
$pins = foreach ($engine in 'HALCON','Euresys Open eVision') {
    $recipe = if ($engine -eq 'HALCON') { $baseline.RecipeSha256 } else { (Get-FileHash (Save 'dummy-recipe.json' $engine)).Hash }
    $runtime = if ($engine -eq 'HALCON') { $baseline.RuntimeSha256 } else { (Get-FileHash (Save 'dummy-runtime.json' "$engine TEST ONLY")).Hash }
    [ordered]@{ Engine = $engine; EngineVersion = $baseline.EngineVersion; RecipeSha256 = $recipe; RuntimeSha256 = $runtime
        HardwareId = 'TEST_ONLY'; ThreadPolicy = 'TEST_ONLY'; Backend = 'TEST_ONLY' }
}
$lock = Save 'lock.json' ([ordered]@{ Version = 2; ManifestSha256 = (Get-FileHash $manifest).Hash
    LockedAt = [DateTimeOffset]::UtcNow.ToString('o'); Providers = $pins })
$lockHash = (Get-FileHash $lock).Hash
$files = foreach ($pin in $pins) {
    $run = Get-Content $selfTest -Raw -Encoding UTF8 | ConvertFrom-Json
    $run.Version = 2
    foreach ($key in $pin.Keys) { $run | Add-Member NoteProperty $key $pin[$key] -Force }
    Save ($pin.Engine.Replace(' ','-') + '.json') ([ordered]@{ LockSha256 = $lockHash; Run = $run })
}
Import-Case 'multiple' (@('--providers',$lock) + $files) $null
$report = Get-Content "$OutputDirectory/multiple/providers.json" -Raw | ConvertFrom-Json
if ($report.ExternalExecutionCount -ne 0 -or $report.ExecutionPairs.Count -ne 0 -or $report.Providers.Count -ne 3) { throw 'Incorrect provider denominator.' }
foreach ($lane in $report.Providers) {
    if ($lane.Engine -eq 'Cognex VisionPro') {
        if ($lane.Status -ne 'NotProvided' -or $lane.SubmittedRows -ne 0) { throw 'Missing provider misclassified.' }
    } elseif ($lane.Status -ne 'ImporterSelfTest' -or $null -ne $lane.Execution -or
        $lane.ImporterSelfTest.Cases -ne $baseline.Rows.Count -or
        (Get-FileHash "$OutputDirectory/multiple/$($lane.Input)").Hash -ne $lane.FileSha256) { throw 'Self-test evidence mismatch.' }
}
Import-Case 'none' @('--providers',$lock) $null
$none = Get-Content "$OutputDirectory/none/providers.json" -Raw | ConvertFrom-Json
if (@($none.Providers | Where-Object Status -eq 'NotProvided').Count -ne 3) { throw 'Expected all providers absent.' }
Import-Case 'legacy' @($selfTest) $null
if ((Get-Content "$OutputDirectory/legacy/summary.json" -Raw | ConvertFrom-Json).ExternalProvenance.RunKind -ne 'ImporterSelfTest') { throw 'v1 regression.' }
Import-Case 'duplicate' @('--providers',$lock,$files[0],$files[0]) 'Duplicate provider'
$faults = @(
    @('unknown', { $entry.Run.Engine = 'Unknown' }, 'registered provider'),
    @('missing', { $entry.Run.Rows = @($entry.Run.Rows | Select-Object -Skip 1) }, 'one row per manifest case'),
    @('repeated-case', { $entry.Run.Rows[0] = $entry.Run.Rows[1] }, 'case ID or image'),
    @('runtime', { $entry.Run.RuntimeSha256 = $lockHash }, 'identity'),
    @('recipe', { $entry.Run.RecipeSha256 = $lockHash }, 'identity'),
    @('wrong-lock', { $entry.LockSha256 = $baseline.RuntimeSha256 }, 'lock digest'),
    @('wrong-kind', { $entry.Run.RunKind = 'Simulator' }, 'RunKind'),
    @('wrong-section', { $entry.Run.SectionId = 'other' }, 'section'),
    @('wrong-unit', { $entry.Run.Unit = 'mm' }, 'unit')
)
foreach ($fault in $faults) {
    $entry = Get-Content $files[0] -Raw | ConvertFrom-Json
    & $fault[1]
    $bad = Save ($fault[0] + '.json') $entry
    Import-Case $fault[0] @('--providers',$lock,$bad) $fault[2]
}
[ordered]@{ Passed = 4 + $faults.Count; ExternalExecutions = 0; ManifestSha256 = (Get-FileHash $manifest).Hash
    HostSha256 = (Get-FileHash $SampleAssembly).Hash; ReportSha256 = (Get-FileHash "$OutputDirectory/multiple/providers.json").Hash } |
    ConvertTo-Json | Set-Content "$OutputDirectory/checks.json" -Encoding UTF8
