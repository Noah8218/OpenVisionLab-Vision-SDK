#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Assembly,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$cli = (Get-Command dotnet).Source
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new output directory.' }
$root = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$results = [Collections.Generic.List[string]]::new()
function Save($name,$o) { $p = Join-Path $root "$name.json"; [IO.File]::WriteAllText($p,($o | ConvertTo-Json -Depth 12)); return $p }
function Run($name,$arguments,[int]$code=0) {
    & $cli $Assembly @arguments *> (Join-Path $root "$name.log")
    if ($LASTEXITCODE -ne $code) { throw "$name returned $LASTEXITCODE; expected $code." }
}
function Check($name,[bool]$value) { if (!$value) { throw "Failed: $name" };$results.Add($name) }
function Trial($capture,$part,$primary,$measured,$decision,$v,$u) {
    return @{CaptureId=$capture;LotId='L';PartId=$part;Primary=$primary;Measured=$measured;Disposition=$decision;Reference=$v;ReferenceHalfWidth=$u}
}
$risk = @{Schema='OpenVisionLab.PartDecisionStudy/1';Metric='slot width';Unit='mm';Lower=9;Upper=11;Trials=@(
    (Trial 'a1' 'a' $true $true 'Fail' 10 0.1), (Trial 'a2' 'a' $false $true 'Pass' 10 0.1),
    (Trial 'b' 'b' $true $false 'Review' 11 0), (Trial 'c' 'c' $true $true 'Pass' 6 1),
    (Trial 'd' 'd' $true $false 'NotDecided' 12 0.1), (Trial 'e' 'e' $true $true 'Pass' 9 0.1),
    (Trial 'f' 'f' $true $false 'Review' $null $null), (Trial 'u' 'unknown-part' $false $true 'Pass' 9 0),
    (Trial 'g' 'g' $false $false 'NotDecided' 10 0))}
$inputFile=Save 'risk-study' $risk
$out=Join-Path $root 'risk-output.json'; Run 'risk' @('risk',$inputFile,$out);$r=Get-Content $out -Raw|ConvertFrom-Json
Check 'risk-independent-denominators' ($r.Captures -eq 9 -and $r.IndependentPrimaryParts -eq 6 -and $r.UnknownIdentityCaptures -eq 1 -and $r.KnownPartsWithoutPrimary -eq 1 -and $r.FalseAcceptOnBad.Events -eq 1 -and $r.FalseAcceptOnBad.IndependentParts -eq 2 -and $r.FalseRejectOnGood.Events -eq 1 -and $r.FalseRejectOnGood.IndependentParts -eq 2)
Check 'risk-interval-and-threshold-boundary' ($r.BoundaryParts -eq 1 -and $r.UnknownReferenceParts -eq 1 -and [Math]::Abs($r.FalseAcceptOnBad.Lower95 - 0.0945312057) -lt 0.000001 -and [Math]::Abs($r.FalseAcceptOnBad.Upper95 - 0.9054687943) -lt 0.000001)
$good=$r.CountsByTruth|Where-Object Truth -eq Good
Check 'risk-human-review-and-unmeasured' ($good.Parts -eq 2 -and $good.NotMeasured -eq 1 -and $good.Review -eq 1)
Check 'risk-pending-is-not-final' ($r.FalseAcceptOnBad.PendingDecisions -eq 1 -and $null -eq $r.FalseAcceptOnBad.FinalFraction -and $r.FalseAcceptOnBad.MaximumPossibleFinalFraction -eq 1)
$risk.Trials[1].Primary=$true
Run 'risk-double-primary' @('risk',(Save 'double-primary' $risk),(Join-Path $root 'invalid-risk.json')) 1
Check 'risk-double-primary-rejected' (!(Test-Path (Join-Path $root 'invalid-risk.json')))
$risk.Trials=@(Trial 'only' 'a' $true $true 'Pass' 10 0)
$zero=Join-Path $root 'zero-output.json';Run 'zero' @('risk',(Save 'zero-study' $risk),$zero)
$r=Get-Content $zero -Raw | ConvertFrom-Json
Check 'risk-zero-denominator' ($null -eq $r.FalseAcceptOnBad.Fraction -and $r.FalseRejectOnGood.Lower95 -eq 0 -and $r.FalseRejectOnGood.Upper95 -gt 0)
$risk.Trials[0].PartId='  Unknown  '
Run 'risk-unknown-primary' @('risk',(Save 'unknown-primary' $risk),(Join-Path $root 'unknown-primary-out.json')) 1
Check 'risk-unknown-primary-rejected' (!(Test-Path (Join-Path $root 'unknown-primary-out.json')))
$duplicate = Join-Path $root 'duplicate-threshold.json'
[IO.File]::WriteAllText($duplicate,'{"Schema":"OpenVisionLab.PartDecisionStudy/1","Lower":9,"Lower":11}')
Run 'risk-duplicate-threshold' @('risk',$duplicate,(Join-Path $root 'duplicate-output.json')) 1
Check 'risk-ambiguous-limits-rejected' (!(Test-Path (Join-Path $root 'duplicate-output.json')))

function Capture($id,$index,$valid) {
    $angle=if ($valid) { 0 } else { $null };$reason=if ($valid) { 'Measured' } else { 'LowCorrelation' }
    return @{Id=$id;SourceSha256=('A'*64);AcquisitionDate='2026-12-03';SequenceGroup='series';SequenceIndex=$index;InputStatus='Decoded';Parts=@(@{Side='Left';Reason='Measured';AngleDegrees=20},@{Side='Right';Reason=$reason;AngleDegrees=$angle})}
}
$batch=@{Schema='OpenVisionLab.RingInspection.Batch/1';Captures=@((Capture 'first' 0 $true),(Capture 'second' 1 $false),(Capture 'third' 2 $true))}
$bf=Save 'batch' $batch
$obs=@{Schema='OpenVisionLab.PolicyObservations/1';BatchSha256=(Get-FileHash $bf).Hash;Records=@(
   @{CaptureId='first';SourceSha256=('A'*64);Policy='ManualReview';Truth='Good';FinalDecision='Pass';ElapsedMs=7},
   @{CaptureId='second';SourceSha256=('A'*64);Policy='ManualReview';Truth='Bad';FinalDecision='Pass';ElapsedMs=86},
   @{CaptureId='third';SourceSha256=('A'*64);Policy='ManualReview';Truth='Bad';FinalDecision='Fail';ElapsedMs=7})}
$po=Join-Path $root 'policy-output.json'
Run 'policy' @('policy',$bf,$po,(Save 'observations' $obs))
$r=Get-Content $po -Raw|ConvertFrom-Json
$stop=$r.Policies|Where-Object Policy -eq Stop;$manual=$r.Policies|Where-Object Policy -eq ManualReview;$retry=$r.Policies|Where-Object Policy -eq Recapture
Check 'policy-halt-and-queue' ($stop.Entered -eq 2 -and $stop.HeldAfterStop -eq 1 -and $stop.StopEvents -eq 1 -and $null -eq $stop.TotalEscapes)
Check 'policy-decisions-are-observed' ($manual.BothAnglesAvailable -eq 2 -and $manual.ObservedSerialDecisionsPerSecond -eq 30 -and $manual.TotalEscapes -eq 1 -and $retry.RecapturesRequested -eq 1 -and $null -eq $retry.TotalEscapes -and $null -eq $retry.ObservedSerialDecisionsPerSecond)
$mixedTruth=$obs.Clone()
$mixedTruth.Records=@($obs.Records)+@(@{CaptureId='first';SourceSha256=('A'*64);Policy='Recapture';Truth='Bad';FinalDecision='Pass';ElapsedMs=7})
Run 'conflicting-truth' @('policy',$bf,(Join-Path $root 'truth-conflict-out.json'),(Save 'truth-conflict' $mixedTruth)) 1
Check 'policy-truth-preserved-across-actions' (!(Test-Path (Join-Path $root 'truth-conflict-out.json')))
$fault = @{Id='decode';SourceSha256=('A'*64);AcquisitionDate='2026-12-03';SequenceGroup='series';SequenceIndex=3;InputStatus='ImageShapeMismatch';Parts=@(
    @{Side='Left';Reason='ImageShapeMismatch';AngleDegrees=$null},@{Side='Right';Reason='ImageShapeMismatch';AngleDegrees=$null})}
$faultBatch=Save 'fault-batch' @{Schema=$batch.Schema;Captures=@($fault)}
$faultOut=Join-Path $root 'fault-out.json';Run 'decode-fault' @('policy',$faultBatch,$faultOut)
Check 'policy-preserves-producer-fault' ((Get-Content -Raw $faultOut|ConvertFrom-Json).Neither -eq 1)
$obs.BatchSha256='B'*64
Run 'unbound-outcome' @('policy',$bf,(Join-Path $root 'wrong.json'),(Save 'wrong-observations' $obs)) 1
Check 'policy-source-binding' (!(Test-Path (Join-Path $root 'wrong.json')))
$cost=@{Schema='OpenVisionLab.ReplacementCost/1';Item='fixture';Currency='KRW';Period='test';Kind='Scenario';LaborPerHour=10;
    Commercial=@{License=100;TeachingHours=2;IntegrationHours=1;MaintenanceHours=2;Reviews=5;CostPerReview=1};
    Sdk=@{License=0;TeachingHours=3;IntegrationHours=2;MaintenanceHours=2;Reviews=10;CostPerReview=1}}
function Cost($name) { $path=Join-Path $root ($name+'-out.json'); Run $name @('cost',(Save ($name+'-in') $cost),$path);return Get-Content $path -Raw | ConvertFrom-Json }
$r=Cost 'scenario';Check 'cost-scenario-only' ($r.Savings -eq 75 -and $r.Assessment -eq 'ScenarioOnly')
$cost.Kind='Field';$r=Cost 'missing';Check 'cost-missing-evidence' ($null -eq $r.Savings -and $r.Assessment -eq 'InsufficientEvidence')
$cost.QuoteId='TEST-QUOTE';$cost.CostRecord='TEST-COST';$cost.QualificationRecord='TEST-Q';$cost.MetrologyPassed=$true;$cost.DecisionRiskPassed=$true;$cost.TaktPassed=$false
$r=Cost 'failed-gate';Check 'cost-no-adoption-after-failed-takt' ($null -eq $r.Savings -and $r.Assessment -eq 'QualificationFailed')
$cost.TaktPassed=$true;$r=Cost 'gates';Check 'cost-review-only' ($r.Savings -eq 75 -and $r.Assessment -eq 'EligibleForAdoptionReview')
$cost.QuoteId=' unknown ';$r=Cost 'sentinel';Check 'cost-rejects-missing-record-id' ($null -eq $r.Savings -and $r.Assessment -eq 'InsufficientEvidence')
function AlarmFrame($id,$measured,$alarm,[string]$prediction,[string]$trigger,[string]$reference) {
    return @{CaptureId=$id;SourceSha256=('A'*64);Width=6;Height=2;Measured=$measured;Alarm=$alarm
        Prediction=(ConvertFrom-Json -NoEnumerate $prediction);Trigger=(ConvertFrom-Json -NoEnumerate $trigger)
        Reference=(ConvertFrom-Json -NoEnumerate $reference)}
}
$alarmStudy=@{Schema='OpenVisionLab.AlarmAttributionStudy/1';Frames=@(
    (AlarmFrame 'spurious-big' $true $true '[[0,0,4],[1,1,2]]' '[[0,0,4]]' '[[1,1,3]]'),
    (AlarmFrame 'true-trigger' $true $true '[[0,0,2],[0,2,4]]' '[[0,1,3]]' '[[0,1,3]]'),
    (AlarmFrame 'unmeasured' $false $null '[]' '[]' '[[0,1,4]]'),
    (AlarmFrame 'unknown' $true $true '[[0,5,6]]' '[[0,5,6]]' 'null'),
    (AlarmFrame 'normal' $true $true '[[1,5,6]]' '[[1,5,6]]' '[]'),
    (AlarmFrame 'below-image-gate' $true $false '[[0,2,3]]' '[]' '[[0,2,3]]'))}
$af=Save 'alarm-study' $alarmStudy
$ao=Join-Path $root 'alarm-report.json'; Run 'alarm' @('alarm',$af,$ao)
$r=Get-Content $ao -Raw|ConvertFrom-Json
Check 'alarm-spurious-trigger-attribution' ($r.AlarmsWithAnyPredictionOverlap -eq 2 -and $r.AlarmsWithTriggerOverlap -eq 1 -and
    $r.AlarmsWithOnlyNontriggerOverlap -eq 1 -and $r.NonAlarmsWithPredictionOverlap -eq 1 -and $r.Rows[0].Trigger.TP -eq 0)
Check 'alarm-denominators-and-unknown-truth' ($r.Submitted -eq 6 -and $r.Measured -eq 5 -and $r.KnownReferencePixels -eq 60 -and
    $r.KnownDefective -eq 4 -and $r.KnownNormal -eq 1 -and $r.Alarms -eq 4 -and $r.AlarmsOnKnownNormal -eq 1 -and
    $r.AlarmsWithUnknownReference -eq 1 -and $null -eq $r.Rows[3].Prediction -and $r.Rows[2].Prediction.FN -eq 3)
$p=$r.AllSubmittedKnownReference.Prediction; $t=$r.AllSubmittedKnownReference.Trigger
Check 'alarm-full-map-and-trigger-micro-counts' ($p.TP -eq 4 -and $p.FP -eq 7 -and $p.FN -eq 4 -and $p.TN -eq 45 -and
    $t.TP -eq 2 -and $t.FP -eq 5 -and $t.FN -eq 6 -and $t.TN -eq 47 -and [Math]::Abs($t.IoU-2/13) -lt 1e-12)
$emptyStudy=@{Schema=$alarmStudy.Schema;Frames=@(AlarmFrame 'empty' $true $false '[]' '[]' '[]')}
$emptyIn=Save 'alarm-empty' $emptyStudy;$emptyOut=Join-Path $root 'alarm-empty-out.json'
Run 'alarm-empty' @('alarm',$emptyIn,$emptyOut)
Check 'alarm-zero-union' ($null -eq (Get-Content -Raw $emptyOut|ConvertFrom-Json).AllSubmittedKnownReference.Prediction.IoU)

foreach($case in 'uncontained-trigger','out-of-bounds','overlap','unsorted','unmeasured-alarm','unknown-not-supplied','duplicate-id','alarm-empty-trigger') {
    $frame=AlarmFrame 'a' $true $true '[[0,0,2],[0,3,5]]' '[[0,0,1]]' '[]'
    $bad=@{Schema=$alarmStudy.Schema;Frames=@($frame)}
    switch ($case) {
        'uncontained-trigger' { $frame.Trigger=ConvertFrom-Json -NoEnumerate '[[0,1,4]]' }
        'out-of-bounds' { $frame.Reference=ConvertFrom-Json -NoEnumerate '[[2,5,6]]' }
        'overlap' { $frame.Prediction=ConvertFrom-Json -NoEnumerate '[[0,0,4],[0,3,5]]' }
        'unsorted' { $frame.Reference=ConvertFrom-Json -NoEnumerate '[[1,3,5],[0,0,2]]' }
        'unmeasured-alarm' { $frame.Measured=$false }
        'unknown-not-supplied' { $frame.Remove('Reference') }
        'duplicate-id' { $bad.Frames=@($frame,$frame) }
        'alarm-empty-trigger' { $frame.Trigger=@() }
    }
    $invalid=Join-Path $root ("alarm-"+$case+"-out.json")
    Run ("alarm-"+$case) @('alarm',(Save ("alarm-"+$case) $bad),$invalid) 1
    Check ("alarm-rejects-"+$case) (!(Test-Path -LiteralPath $invalid))
}
# Send the original bytes so the same source hash and full report must be returned in stream mode.
$start=[Diagnostics.ProcessStartInfo]::new($cli)
$start.UseShellExecute=$false; $start.RedirectStandardInput=$true; $start.RedirectStandardOutput=$true
foreach($arg in @($Assembly,'alarm','-','-')) { $start.ArgumentList.Add($arg) }
$proc=[Diagnostics.Process]::Start($start)
try {
    $bytes=[IO.File]::ReadAllBytes($af);$proc.StandardInput.BaseStream.Write($bytes,0,$bytes.Length);$proc.StandardInput.Close()
    $response=$proc.StandardOutput.ReadToEnd();$proc.WaitForExit()
    Check 'alarm-identical-stream-and-file' ($proc.ExitCode -eq 0 -and $response.TrimEnd() -ceq [IO.File]::ReadAllText($ao))
} finally { $proc.Dispose() }
$null=Save 'checks' @{Status='Passed';Checks=$results.ToArray();Count=$results.Count;Kind='Synthetic'}
"$($results.Count) qualification checks passed."
# A deliberately rejected last input must not leak its native exit code to the calling CI step.
exit 0
