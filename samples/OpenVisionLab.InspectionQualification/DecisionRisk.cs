namespace OpenVisionLab.InspectionQualification;

internal static class DecisionRisk
{
    private sealed record Trial(string CaptureId, string? LotId, string? PartId, bool? Primary, bool? Measured,
        string Disposition, decimal? Reference, decimal? ReferenceHalfWidth);
    private sealed record Study(string Schema, string Metric, string Unit, decimal? Lower, decimal? Upper, Trial[] Trials);
    private sealed record Classified(Trial Trial, string Truth);
    private sealed record Rate(int Events, int IndependentParts, double? Fraction, double? Lower95, double? Upper95,
        int PendingDecisions, double? MaximumPossibleFinalFraction, double? FinalFraction);

    internal static object Evaluate(byte[] bytes)
    {
        var study = Program.Read<Study>(bytes);
        if (study.Schema != "OpenVisionLab.PartDecisionStudy/1" || string.IsNullOrWhiteSpace(study.Metric)
            || string.IsNullOrWhiteSpace(study.Unit) || study.Lower == null || study.Upper == null
            || study.Lower > study.Upper || study.Trials is not { Length: > 0 })
            throw new InvalidDataException("Supply a scalar metric, one unit, ordered inclusive limits and trials.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<Classified>();
        foreach (var t in study.Trials)
        {
            if (t == null || string.IsNullOrWhiteSpace(t.CaptureId) || !ids.Add(t.CaptureId) || !t.Primary.HasValue || !t.Measured.HasValue
                || t.Disposition is not ("Pass" or "Fail" or "Review" or "NotDecided")
                || t.Reference.HasValue != t.ReferenceHalfWidth.HasValue || t.ReferenceHalfWidth < 0
                || (t.Primary == true && (!Program.KnownIdentifier(t.LotId) || !Program.KnownIdentifier(t.PartId))))
                throw new InvalidDataException("Invalid trial, incomplete reference interval, duplicate capture or unidentified primary.");
            string truth = "Unknown";
            if (t.Reference is decimal value && t.ReferenceHalfWidth is decimal uncertainty)
            {
                decimal low = value - uncertainty, high = value + uncertainty;
                truth = low >= study.Lower && high <= study.Upper ? "Good"
                    : high < study.Lower || low > study.Upper ? "Bad" : "Boundary";
            }
            all.Add(new Classified(t, truth));
        }
        var independent = new List<Classified>();
        int missingPrimary = 0;
        var known = all.Where(r => Program.KnownIdentifier(r.Trial.LotId) && Program.KnownIdentifier(r.Trial.PartId))
            .GroupBy(r => (r.Trial.LotId!.Trim(), r.Trial.PartId!.Trim()));
        foreach (var part in known)
        {
            var primary = part.Where(r => r.Trial.Primary == true).ToArray();
            if (primary.Length > 1) throw new InvalidDataException("Multiple primary observations for one physical part.");
            if (primary.Length == 0) { missingPrimary++; continue; }
            independent.Add(primary[0]);
        }
        var good = independent.Where(r => r.Truth == "Good").ToArray();
        var bad = independent.Where(r => r.Truth == "Bad").ToArray();
        return new
        {
            Schema = "OpenVisionLab.PartDecisionRisk/1", InputSha256 = Program.Hash(bytes), study.Metric, study.Unit, study.Lower, study.Upper,
            Captures = all.Count, DistinctKnownParts = known.Count(), KnownPartsWithoutPrimary = missingPrimary,
            UnknownIdentityCaptures = all.Count(r => !Program.KnownIdentifier(r.Trial.LotId) || !Program.KnownIdentifier(r.Trial.PartId)),
            IndependentPrimaryParts = independent.Count, BoundaryParts = independent.Count(r => r.Truth == "Boundary"),
            UnknownReferenceParts = independent.Count(r => r.Truth == "Unknown"),
            FalseAcceptOnBad = Interval(bad, "Pass"),
            FalseRejectOnGood = Interval(good, "Fail"),
            IntervalMethod = "Wilson score, two-sided nominal 95%, one preselected observation per part; independence of sampled parts required.",
            CountsByTruth = new[] { "Good", "Bad", "Boundary", "Unknown" }.Select(truth =>
            {
                var group = independent.Where(r => r.Truth == truth).ToArray();
                return new { Truth = truth, Parts = group.Length, NotMeasured = group.Count(r => r.Trial.Measured == false),
                    Pass = group.Count(r => r.Trial.Disposition == "Pass"), Fail = group.Count(r => r.Trial.Disposition == "Fail"),
                    Review = group.Count(r => r.Trial.Disposition == "Review"), NotDecided = group.Count(r => r.Trial.Disposition == "NotDecided") };
            }),
            Rows = all.Select(r => new { r.Trial.CaptureId, r.Trial.LotId, r.Trial.PartId, r.Trial.Primary, r.Trial.Measured,
                r.Trial.Disposition, r.Trial.Reference, r.Trial.ReferenceHalfWidth, r.Truth })
        };
    }

    private static Rate Interval(Classified[] rows, string errorDisposition)
    {
        int parts = rows.Length, events = rows.Count(r => r.Trial.Disposition == errorDisposition);
        int pending = rows.Count(r => r.Trial.Disposition is "Review" or "NotDecided");
        if (parts == 0) return new(0, 0, null, null, null, 0, null, null);
        const double z = 1.959963984540054;
        double p = (double)events / parts, correction = z * z / parts;
        double center = (p + correction / 2) / (1 + correction);
        double margin = z / (1 + correction) * Math.Sqrt((p * (1 - p) + correction / 4) / parts);
        return new(events, parts, p, events == 0 ? 0 : Math.Max(0, center - margin),
            events == parts ? 1 : Math.Min(1, center + margin), pending,
            (double)(events + pending) / parts, pending == 0 ? p : null);
    }
}
