namespace OpenVisionLab.InspectionQualification;

internal static class PolicyReplay
{
    private sealed record SideObservation(string Side, string Reason, double? AngleDegrees);
    private sealed record Capture(string Id, string SourceSha256, string? AcquisitionDate, string? SequenceGroup,
        long? SequenceIndex, string InputStatus, SideObservation[]? Parts);
    private sealed record Batch(string Schema, Capture[] Captures);
    private sealed record ActionRecord(string CaptureId, string SourceSha256, string Policy, string Truth,
        string FinalDecision, decimal? ElapsedMs);
    private sealed record Observations(string Schema, string BatchSha256, ActionRecord[] Records);

    internal static object Evaluate(byte[] bytes, byte[]? observationBytes)
    {
        var batch = Program.Read<Batch>(bytes);
        if (batch.Schema != "OpenVisionLab.RingInspection.Batch/1" || batch.Captures is not { Length: > 0 })
            throw new InvalidDataException("Expected a RingInspection batch.");
        string sha = Program.Hash(bytes);
        var byId = new Dictionary<string, Capture>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var ordinals = new HashSet<(string?, string, long)>();
        foreach (var c in batch.Captures)
        {
            if (c == null || string.IsNullOrWhiteSpace(c.Id) || !byId.TryAdd(c.Id, c)
                || c.SourceSha256 is not { Length: 64 } || !c.SourceSha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Expected unique capture IDs and source digests.");
            if ((c.SequenceGroup != null || c.SequenceIndex != null) && (string.IsNullOrWhiteSpace(c.SequenceGroup)
                || c.SequenceIndex is not >= 0 || !ordinals.Add((c.AcquisitionDate, c.SequenceGroup, c.SequenceIndex.Value))))
                throw new InvalidDataException("Invalid or duplicate capture ordinal.");
            if (c.InputStatus == "Decoded")
            {
                if (c.Parts is not { Length: 2 } || c.Parts.Any(p => p == null || (p.Side != "Left" && p.Side != "Right")
                    || string.IsNullOrWhiteSpace(p.Reason) || p.AngleDegrees.HasValue != (p.Reason == "Measured")
                    || (p.AngleDegrees.HasValue && (!double.IsFinite(p.AngleDegrees.Value) || p.AngleDegrees is < -180 or >= 180)))
                    || c.Parts[0].Side == c.Parts[1].Side)
                    throw new InvalidDataException("Inconsistent measured sides: " + c.Id);
                counts[c.Id] = c.Parts.Count(p => p.AngleDegrees.HasValue);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(c.InputStatus) || (c.Parts is { Length: > 0 } sides
                    && (sides.Length != 2 || sides.Any(p => p == null || p.Side is not ("Left" or "Right")
                        || p.Reason != c.InputStatus || p.AngleDegrees != null) || sides[0].Side == sides[1].Side)))
                    throw new InvalidDataException("Invalid decode-failure record: " + c.Id);
                counts[c.Id] = 0;
            }
        }

        string[] policies = ["Stop", "Recapture", "ManualReview"];
        var records = new Dictionary<(string, string), ActionRecord>();
        var knownTruth = new Dictionary<string, string>(StringComparer.Ordinal);
        if (observationBytes != null)
        {
            var evidence = Program.Read<Observations>(observationBytes);
            if (evidence.Schema != "OpenVisionLab.PolicyObservations/1"
                || !string.Equals(evidence.BatchSha256, sha, StringComparison.OrdinalIgnoreCase) || evidence.Records == null)
                throw new InvalidDataException("Observations must refer to the exact batch.");
            foreach (var o in evidence.Records)
            {
                if (o == null || !byId.TryGetValue(o.CaptureId, out var c)
                    || !string.Equals(c.SourceSha256, o.SourceSha256, StringComparison.OrdinalIgnoreCase)
                    || !policies.Contains(o.Policy) || o.Truth is not ("Good" or "Bad" or "Unknown")
                    || o.FinalDecision is not ("Pass" or "Fail" or "Pending") || o.ElapsedMs is <= 0
                    || !records.TryAdd((o.Policy, o.CaptureId), o))
                    throw new InvalidDataException("Invalid or duplicate observed policy outcome.");
                if (o.Truth != "Unknown")
                {
                    if (knownTruth.TryGetValue(o.CaptureId, out string? label) && label != o.Truth)
                        throw new InvalidDataException("Conflicting reference labels for capture: " + o.CaptureId);
                    knownTruth[o.CaptureId] = o.Truth;
                }
            }
        }

        var reports = new List<object>();
        bool ordered = batch.Captures.All(c => c.SequenceGroup != null);
        foreach (string policy in policies)
        {
            if (policy == "Stop" && !ordered)
            {
                reports.Add(new { Policy = policy, Available = false, Reason = "MissingSequenceOrder" });
                continue;
            }
            int entered = 0, automatic = 0, stops = 0, retried = 0, routed = 0, held = 0;
            int observed = 0, timed = 0, decided = 0, released = 0, referenced = 0, escaped = 0;
            decimal elapsed = 0;
            foreach (var group in batch.Captures.GroupBy(c => (c.AcquisitionDate, c.SequenceGroup)))
            {
                bool stopped = false;
                foreach (var c in group.OrderBy(c => c.SequenceIndex))
                {
                    records.TryGetValue((policy, c.Id), out var o);
                    if (stopped)
                    {
                        if (o != null) throw new InvalidDataException("A stopped group contains a later observed decision.");
                        held++;
                        continue;
                    }
                    entered++;
                    if (counts[c.Id] == 2) automatic++;
                    else if (policy == "Stop") { stops++; stopped = true; }
                    else if (policy == "Recapture") retried++;
                    else routed++;

                    if (o == null) continue;
                    if (stopped && o.FinalDecision != "Pending")
                        throw new InvalidDataException("The capture that halted the group cannot be released or rejected automatically.");
                    observed++;
                    if (o.ElapsedMs.HasValue) { elapsed += o.ElapsedMs.Value; timed++; }
                    if (o.FinalDecision is "Pass" or "Fail") decided++;
                    if (o.FinalDecision != "Pass") continue;
                    released++;
                    if (knownTruth.TryGetValue(c.Id, out string? truth))
                    {
                        referenced++;
                        if (truth == "Bad") escaped++;
                    }
                }
            }
            reports.Add(new { Policy = policy, Available = true, Entered = entered, BothAnglesAvailable = automatic,
                StopEvents = stops, HeldAfterStop = held, RecapturesRequested = retried, ManualReviewsRequested = routed,
                ObservedDispositionRecords = observed, ObservedFinalDecisions = decided, ObservedReleased = released,
                ReleasesWithReference = referenced, KnownEscapesAmongReferencedReleases = referenced > 0 ? (int?)escaped : null,
                TotalEscapes = decided == entered && referenced == released ? (int?)escaped : null,
                ElapsedObservations = timed, ObservedSerialDecisionsPerSecond = timed == entered && elapsed > 0 ? (decimal?)(1000m * decided / elapsed) : null });
        }
        return new { Schema = "OpenVisionLab.PolicyReplay/1", BatchSha256 = sha,
            ObservationSha256 = observationBytes == null ? null : Program.Hash(observationBytes),
            Frames = counts.Count, Both = counts.Values.Count(n => n == 2), One = counts.Values.Count(n => n == 1),
            Neither = counts.Values.Count(n => n == 0), Policies = reports };
    }
}
