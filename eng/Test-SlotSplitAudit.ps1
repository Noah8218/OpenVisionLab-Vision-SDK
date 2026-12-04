#requires -Version 7.0
param([Parameter(Mandatory)][string]$SampleAssembly,[Parameter(Mandatory)][string]$BenchmarkManifest,[Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
if(Test-Path $OutputDirectory){throw 'Choose a fresh output directory.'}
[IO.Directory]::CreateDirectory($OutputDirectory)|Out-Null
$template=Get-Content $BenchmarkManifest -Encoding utf8 -Raw | ConvertFrom-Json -AsHashtable
$template.Bundle=[IO.Path]::GetFullPath($template.Bundle,[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($BenchmarkManifest)))
function Pgm($name,$header,[byte[]]$pixels){
    $p=Join-Path $OutputDirectory "$name.pgm"
    [IO.File]::WriteAllBytes($p,[byte[]]([Text.Encoding]::ASCII.GetBytes($header)+$pixels))
    $p
}
$a=Pgm 'A' "P5`n3 2`n255`n" @(10,20,30,40,50,60)
$b=Pgm 'B' "P5`n# alternate encoding`n3 2`n255`n" @(10,20,30,40,50,60)
$c=Pgm 'C' "P5`n3 2`n255`n" @(10,20,30,40,50,61)
$shape=Pgm 'shape' "P5`n2 3`n255`n" @(10,20,30,40,50,60)
function Manifest($name,$split,$files,$lot=$name,$part=$name,$mount=$name){
    $m=$template.Clone();$m.Split=$split
    $m.Cases=@(foreach($p in $files){@{Id=[IO.Path]::GetFileNameWithoutExtension($p);Image=$p;ImageSha256=(Get-FileHash $p).Hash;PartId=$part;LotId=$lot;SessionId=$name;RemountId=$mount;TruthClass='Unknown'}})
    $path=Join-Path $OutputDirectory "$name.json"
    ConvertTo-Json $m -Depth 9|Set-Content $path -Encoding utf8NoBOM
    $path
}
function Audit($id,$manifests,$code,$expectedStatus){
    $path=Join-Path $OutputDirectory "$id.report.json"
    $argsList=@('slot','audit-splits',$path)+$manifests
    $reply=& dotnet $SampleAssembly @argsList 2> "$path.stderr"
    $observed=$LASTEXITCODE
    $reply|Set-Content "$path.stdout" -Encoding utf8NoBOM
    if($observed -ne $code -or ($reply|ConvertFrom-Json).Status -ne $expectedStatus){throw "Unexpected CLI outcome: $id"}
    if(Test-Path $path){return (Get-Content $path -Raw|ConvertFrom-Json)}
}
$train=Manifest 'training' 'Train' @($a,$b)
$overlap=Manifest 'validation' 'Validation' @($b,$c,$shape)
$clean=Manifest 'other' 'Validation' @($c,$shape)
$paired=Audit mixed @($train,$overlap) 2 'CrossSplitPixelOverlap'
if($paired.ManifestCases -ne 5 -or $paired.UniqueEncodedFiles -ne 4 -or $paired.UniqueDecodedFrames -ne 3 -or
    $paired.CrossSplitGroups -ne 1 -or $paired.DuplicateGroups[0].Cases -ne 3 -or $paired.DuplicateGroups[0].UniqueFileHashes -ne 2){throw 'Mixed overlaps or shape domain differ.'}
$separate=Audit disjoint @($train,$clean) 0 'NoCrossSplitPixelOverlap'
if($separate.UniqueDecodedFrames -ne 3 -or $separate.DuplicateGroups.Count -ne 1 -or $separate.DuplicateGroups[0].Splits.Count -ne 1){throw 'Within-split repeat classified as leakage.'}
$repeatPart=Manifest 'new-exposure' 'Validation' @($c) 'training' 'training' 'new-mount'
$same=Audit physical @($train,$repeatPart) 2 'CrossSplitPhysicalOverlap'
if($same.CrossSplitGroups -ne 0 -or $same.CrossSplitParts.Count -ne 1 -or $same.CrossSplitRemounts.Count -ne 0){throw 'Recaptured part incorrectly grouped.'}
$sameMount=Manifest 'new-camera' 'Validation' @($c) 'training' 'training' 'training'
$mount=Audit remount @($train,$sameMount) 2 'CrossSplitPhysicalOverlap'
if($mount.CrossSplitRemounts.Count -ne 1){throw 'Shared mounting missed.'}
$another=Manifest 'next-part' 'Validation' @($c) 'training' 'part-2' 'new-mount'
$lot=Audit lot @($train,$another) 2 'CrossSplitPhysicalOverlap'
if($lot.CrossSplitLots.Count -ne 1 -or $lot.CrossSplitParts.Count -ne 0){throw 'Lot-only contamination was missed.'}
$unknown=Manifest 'unspecified' 'Validation' @($c) 'unknown-lot' 'unknown-part' $null
$unverified=Audit unknown @($train,$unknown) 0 'NoCrossSplitPixelOverlap'
if($unverified.PhysicalStatus -ne 'IncompleteProvenance' -or $unverified.IncompleteProvenanceCases -ne 1 -or $unverified.IncompleteProvenanceRows[0].Id -ne 'C'){throw 'Unknown physical origin must remain explicit.'}
$sparse=Manifest 'sparse' 'Validation' @($c) ' unknown ' $null '  '
$sparseResult=Audit missing @($train,$sparse) 0 'NoCrossSplitPixelOverlap'
if($sparseResult.IncompleteProvenanceCases -ne 1 -or $sparseResult.CrossSplitLots.Count -ne 0 -or $sparseResult.Rows[2].LotId -cne 'unknown'){throw 'Whitespace and missing provenance did not remain unverified.'}
$trimmed=Manifest 'spaces' 'Validation' @($c) ' training ' ' training  ' '  training'
$trimmedResult=Audit trim @($train,$trimmed) 2 'CrossSplitPhysicalOverlap'
if($trimmedResult.CrossSplitRemounts.Count -ne 1){throw 'Padding changed the physical identity.'}
& dotnet $SampleAssembly slot benchmark $sparse "$OutputDirectory/invalid-benchmark" > "$OutputDirectory/benchmark.stdout" 2> "$OutputDirectory/benchmark.stderr"
if($LASTEXITCODE -ne 3){throw 'Normal benchmark mode accepted absent part provenance.'}
$before=(Get-FileHash "$OutputDirectory/disjoint.report.json").Hash
$null=Audit disjoint @($train,$clean) 3 'InvalidInputOrSettings'
if((Get-FileHash "$OutputDirectory/disjoint.report.json").Hash -ne $before){throw 'Existing report overwritten.'}
$null=Audit duplicateManifest @($train,$train) 3 'InvalidInputOrSettings'
$invalid=Get-Content $clean -Raw|ConvertFrom-Json -AsHashtable
$invalid.Cases[0].ImageSha256=(Get-FileHash $a).Hash
$bad=Join-Path $OutputDirectory 'tampered.json';ConvertTo-Json $invalid -Depth 8|Set-Content $bad -Encoding utf8NoBOM
$null=Audit badHash @($train,$bad) 3 'InvalidInputOrSettings'
& dotnet $SampleAssembly slot audit-splits "$OutputDirectory/cancel.report.json" $train $clean --cancel-before > "$OutputDirectory/cancel.stdout" 2> "$OutputDirectory/cancel.stderr"
if($LASTEXITCODE -eq 0 -or @('badHash','duplicateManifest','cancel'|Where-Object {Test-Path "$OutputDirectory/$_.report.json"}).Count){throw 'Rejected/canceled audit published a report.'}
@{Passed=13;HostSha256=(Get-FileHash $SampleAssembly).Hash;ReportSha256=(Get-FileHash "$OutputDirectory/mixed.report.json").Hash}|ConvertTo-Json|Set-Content "$OutputDirectory/checks.json" -Encoding utf8NoBOM
