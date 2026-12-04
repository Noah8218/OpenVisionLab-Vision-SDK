using System.Text.Json.Serialization;

namespace OpenVisionLab.InspectionQualification;

internal static class AlarmAttribution
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Study
    {
        public required string Schema { get; init; }
        public required Frame[] Frames { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Frame
    {
        public required string CaptureId { get; init; }
        public required string SourceSha256 { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required bool Measured { get; init; }
        public required bool? Alarm { get; init; }
        public required int[][] Prediction { get; init; }
        public required int[][] Trigger { get; init; }
        public required int[][]? Reference { get; init; }
    }

    private sealed record Pixels(long TP, long FP, long FN, long TN)
    {
        public double? IoU => TP + FP + FN == 0 ? null : TP / (double)(TP + FP + FN);

        internal Pixels Plus(Pixels b) =>
            new(checked(TP + b.TP), checked(FP + b.FP), checked(FN + b.FN), checked(TN + b.TN));
    }

    private sealed record Row(string CaptureId, string SourceSha256, int Width, int Height, bool Measured, bool? Alarm,
        long PredictionPixels, long TriggerPixels, long? ReferencePixels, Pixels? Prediction, Pixels? Trigger);

    internal static object Evaluate(byte[] bytes)
    {
        var study = Program.Read<Study>(bytes);
        if (study.Schema != "OpenVisionLab.AlarmAttributionStudy/1" || study.Frames is not { Length: > 0 })
            throw new InvalidDataException("Expected an alarm attribution study with at least one frame.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Row>();
        long knownPixels = 0;
        var allPredictions = new Pixels(0, 0, 0, 0);
        var allTriggers = new Pixels(0, 0, 0, 0);
        foreach (var f in study.Frames)
        {
            if (f == null || string.IsNullOrWhiteSpace(f.CaptureId) || f.CaptureId != f.CaptureId.Trim() ||
                !ids.Add(f.CaptureId) || f.SourceSha256 is not { Length: 64 } || !f.SourceSha256.All(Uri.IsHexDigit) ||
                f.Width < 1 || f.Height < 1 || f.Measured != f.Alarm.HasValue)
                throw new InvalidDataException("Invalid or duplicate capture, dimensions, hash or decision state.");
            long predicted = Area(f.Prediction, f, nameof(f.Prediction));
            long triggered = Area(f.Trigger, f, nameof(f.Trigger));
            if ((!f.Measured && predicted != 0) || (f.Alarm == true) != (triggered > 0) ||
                (triggered > 0 && Intersection(f.Prediction, f.Trigger) != triggered))
                throw new InvalidDataException("Invalid prediction or trigger for " + f.CaptureId);
            long? reference = null;
            Pixels? prediction = null, trigger = null;
            if (f.Reference != null)
            {
                long truth = Area(f.Reference, f, nameof(f.Reference));
                long size = (long)f.Width * f.Height;
                knownPixels = checked(knownPixels + size);
                Pixels Score(int[][] mask, long n)
                {
                    long tp = Intersection(mask, f.Reference);
                    long fp = n - tp, fn = truth - tp;
                    return new Pixels(tp, fp, fn, size - truth - fp);
                }
                reference = truth;
                prediction = Score(f.Prediction, predicted);
                trigger = Score(f.Trigger, triggered);
                allPredictions = allPredictions.Plus(prediction);
                allTriggers = allTriggers.Plus(trigger);
            }
            rows.Add(new Row(f.CaptureId, f.SourceSha256, f.Width, f.Height, f.Measured, f.Alarm, predicted, triggered,
                reference, prediction, trigger));
        }
        int measured = rows.Count(r => r.Measured);
        var alarms = rows.Where(r => r.Alarm == true).ToArray();
        int anyHit = alarms.Count(r => r.Prediction?.TP > 0);
        int triggerHit = alarms.Count(r => r.Trigger?.TP > 0);
        return new
        {
            Schema = "OpenVisionLab.AlarmAttribution/1", InputSha256 = Program.Hash(bytes),
            Submitted = rows.Count, Measured = measured, Unmeasured = rows.Count - measured, MeasurementCoverage = measured / (double)rows.Count,
            KnownNormal = rows.Count(r => r.ReferencePixels == 0), KnownDefective = rows.Count(r => r.ReferencePixels > 0),
            UnknownReference = rows.Count(r => r.ReferencePixels == null), KnownReferencePixels = knownPixels,
            Alarms = alarms.Length, AlarmsOnKnownNormal = alarms.Count(r => r.ReferencePixels == 0),
            AlarmsOnKnownDefective = alarms.Count(r => r.ReferencePixels > 0), AlarmsWithUnknownReference = alarms.Count(r => r.ReferencePixels == null),
            AlarmsWithAnyPredictionOverlap = anyHit, AlarmsWithTriggerOverlap = triggerHit,
            AlarmsWithOnlyNontriggerOverlap = anyHit - triggerHit, NonAlarmsWithPredictionOverlap = rows.Count(r => r.Alarm == false && r.Prediction?.TP > 0),
            AllSubmittedKnownReference = new { Prediction = allPredictions, Trigger = allTriggers }, Rows = rows
        };
    }

    // Sorted native row spans [y, start, end). No full image is allocated.
    private static long Area(int[][] mask, Frame frame, string name)
    {
        if (mask == null) throw new InvalidDataException("Missing " + name + " mask for " + frame.CaptureId);
        long count = 0;
        int previousY = -1, previousEnd = 0;
        foreach (var run in mask)
        {
            if (run is not { Length: 3 } || run[0] < 0 || run[0] >= frame.Height || run[1] < 0 ||
                run[1] >= run[2] || run[2] > frame.Width || run[0] < previousY || (run[0] == previousY && run[1] < previousEnd))
                throw new InvalidDataException("Invalid " + name + " run for " + frame.CaptureId);
            count += run[2] - run[1];
            previousY = run[0];
            previousEnd = run[2];
        }
        return count;
    }

    private static long Intersection(int[][] a, int[][] b)
    {
        long area = 0;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            int[] x = a[i], y = b[j];
            if (x[0] < y[0]) { i++; continue; }
            if (y[0] < x[0]) { j++; continue; }
            area += Math.Max(0, Math.Min(x[2], y[2]) - Math.Max(x[1], y[1]));
            if (x[2] <= y[2]) i++;
            if (y[2] <= x[2]) j++;
        }
        return area;
    }
}
