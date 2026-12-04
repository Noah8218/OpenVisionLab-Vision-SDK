#requires -Version 7.0
param([Parameter(Mandatory)][string]$SampleAssembly,[Parameter(Mandatory)][string]$Manifest,
      [Parameter(Mandatory)][string]$ProviderFixture,[Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
if(Test-Path $OutputDirectory){throw 'Choose a fresh output directory.'}
[IO.Directory]::CreateDirectory($OutputDirectory)|Out-Null
function Json($name,$value){
    $p=Join-Path $OutputDirectory $name;$value|ConvertTo-Json -Depth 12|Set-Content $p -Encoding utf8NoBOM;return $p
}
function Read($path){Get-Content $path -Raw -Encoding utf8|ConvertFrom-Json -AsHashtable}
function Import($id,$files,$expected){
    $path=Join-Path $OutputDirectory $id
    $reply=& dotnet $SampleAssembly slot benchmark $Manifest $path --providers @files 2> "$path.stderr"
    $code=$LASTEXITCODE;$reply|Set-Content "$path.stdout" -Encoding utf8NoBOM
    if($expected){
        if($code -eq 0 -or (Test-Path $path) -or ($reply|ConvertFrom-Json).Message -notlike "*$expected*"){throw "Unexpected rejection: $id"}
    }elseif($code -ne 0){throw "Import failed: $id"}else{return (Read "$path/providers.json")}
}
$previous=Read "$ProviderFixture/lock.json"
$cognex=$previous.Providers[0].Clone();$cognex.Engine='Cognex VisionPro';$cognex.HardwareId='SYNTHETIC_ALTERNATE_HOST'
$cognex.RuntimeSha256=(Get-FileHash (Json 'dummy-cognex-runtime.json' @{Fixture='Cognex importer self-test; no runtime'})).Hash
$cognex.RecipeSha256=(Get-FileHash (Json 'dummy-cognex-recipe.json' @{Fixture='Cognex importer self-test; no production recipe'})).Hash
$previous.Providers=@($previous.Providers)+@($cognex)
foreach($provider in $previous.Providers){
    $provider.Timing=@{WarmupIterations=2;WarmupScope='PerCase';MeasuredIterations=3;RowStatistic='Median'}
}
$cognex.Timing.WarmupIterations=4
$lock=Json 'timed.lock.json' $previous
$envelopes=@(foreach($provider in $previous.Providers){
    $name=if($provider.Engine -eq 'Euresys Open eVision'){'Euresys-Open-eVision'}else{'HALCON'}
    $e=Read "$ProviderFixture/$name.json";if($e.Run.RunKind -ne 'ImporterSelfTest'){throw 'Expected already labeled importer self-test.'}
    $e.Timing=$provider.Timing;$e.LockSha256=(Get-FileHash $lock).Hash
    foreach($field in 'Engine','HardwareId','RecipeSha256','RuntimeSha256'){$e.Run[$field]=$provider[$field]}
    if($provider.Engine -eq 'Euresys Open eVision'){
        foreach($row in $e.Run.Rows){$row.ElapsedMs+=2}
        $excluded=$e.Run.Rows|Where-Object Id -eq 'S02'
        $excluded.WidthPx=$null;$excluded.Decision='NotEvaluated';$excluded.Status='NotMeasured';$excluded.Reason='Synthetic missing observation'
        [Array]::Reverse($e.Run.Rows)
    }
    Json ($provider.Engine.Replace(' ','-')+'.json') $e
})
$report=Import 'three' (@($lock)+$envelopes) $null
$request=Read "$OutputDirectory/three/external-request.json"
$summary=Read "$OutputDirectory/three/summary.json"
$identity=Read "$OutputDirectory/three/provenance.json"
$html=Get-Content "$OutputDirectory/three/report.html" -Raw -Encoding utf8
if($request.Version -ne 2 -or $request.LockSha256 -ne (Get-FileHash $lock).Hash -or $request.Contains('ExpectedHalconRecipeSha256') -or
    $summary.Contains('Halcon') -or $summary.ProviderComparison.SubmittedProviders -ne 3 -or $identity.ProviderLockSha256 -ne $request.LockSha256 -or
    !$html.Contains('Cognex VisionPro') -or !$html.Contains('Euresys Open eVision') -or !$html.Contains('가져오기 자체시험 (합성)')){throw 'v2 request or human/machine report missing exchange identity.'}
foreach($row in (Read "$OutputDirectory/three/rows.json")){
    if($row.Providers.Count -ne 3 -or @($row.Providers|Where-Object {$_.SubmissionKind -ne 'ImporterSelfTest' -or
        $_.Observation.Id -ne $row.Id -or $_.Observation.ImageSha256 -ne $row.ImageSha256}).Count){throw 'Per-case provider join differs.'}
}
if($report.ExternalExecutionCount -ne 0 -or $report.ExecutionPairs.Count -ne 0 -or $report.ImporterSelfTestPairs.Count -ne 3){throw 'Synthetic timing entered execution comparison.'}
$pair=$report.ImporterSelfTestPairs|Where-Object {$_.First -eq 'HALCON' -and $_.Second -eq 'Euresys Open eVision'}
if($pair.Timing.Status -ne 'Comparable' -or $pair.Timing.BothMeasuredSameDecision -ne 2 -or $pair.Widths.BothMeasured -ne 2 -or
   $pair.Timing.FirstMinusSecondMs.P50 -ne -2 -or $pair.Timing.FirstMinusSecondMs.P95 -ne -2){throw 'Paired timing scope or identity join differs.'}
foreach($other in $report.ImporterSelfTestPairs|Where-Object Second -eq 'Cognex VisionPro'){
    if($other.Timing.Status -ne 'NotComparable' -or $null -ne $other.Timing.FirstMinusSecondMs -or
       $other.Timing.Differences -notcontains 'HardwareId' -or $other.Timing.Differences -notcontains 'TimingProtocol'){throw 'Environment mismatch generated timing.'}
}
$legacy=Import 'omitted' @("$ProviderFixture/lock.json","$ProviderFixture/HALCON.json","$ProviderFixture/Euresys-Open-eVision.json") $null
foreach($row in (Read "$OutputDirectory/omitted/rows.json")){
    $absent=$row.Providers|Where-Object Engine -eq 'Cognex VisionPro'
    if($absent.SubmissionKind -ne 'NotProvided' -or $null -ne $absent.Observation){throw 'Missing provider produced a case observation.'}
}
if($legacy.ImporterSelfTestPairs[0].Timing.Differences -notcontains 'ProtocolNotProvided' -or $null -ne $legacy.ImporterSelfTestPairs[0].Timing.FirstMinusSecondMs){throw 'Missing warmup treated as known.'}
$bad=Read $envelopes[0];$bad.Timing.WarmupIterations++
Import 'changed' @($lock,(Json 'changed.input.json' $bad)) 'Timing protocol differs'
$badLock=Read $lock;$badLock.Providers[0].Timing.RowStatistic='Single'
Import 'invalid' @((Json 'invalid.lock.json' $badLock)) 'Invalid v2 timing'
$badLock=Read $lock;$badLock.Providers[0].Timing.Remove('WarmupIterations')
Import 'missing' @((Json 'missing.lock.json' $badLock)) 'required'
$empty=Read $envelopes[1]
foreach($row in $empty.Run.Rows){$row.Status='NotMeasured';$row.WidthPx=$null;$row.Decision='NotEvaluated';$row.Reason='Synthetic unmeasured'}
$none=Import 'no-pairs' @($lock,$envelopes[0],(Json 'unmeasured.json' $empty)) $null
if($none.ImporterSelfTestPairs[0].Timing.Status -ne 'NoPairedMeasurements' -or $null -ne $none.ImporterSelfTestPairs[0].Timing.FirstMinusSecondMs){throw 'Empty paired sample manufactured timing.'}
@{Passed=6;ActualVendorExecutions=0;ImporterSelfTestPairs=3;MatchedTimingCases=2;HostSha256=(Get-FileHash $SampleAssembly).Hash
    ReportSha256=(Get-FileHash "$OutputDirectory/three/providers.json").Hash}|ConvertTo-Json|Set-Content "$OutputDirectory/checks.json" -Encoding utf8NoBOM
