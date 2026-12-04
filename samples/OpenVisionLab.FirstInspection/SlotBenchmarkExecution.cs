using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;

namespace OpenVisionLab.FirstInspection;

internal sealed record SlotBenchmarkExecution(
    SlotInspection Detected, SlotInspection? AtTruthPose, BenchmarkPoseTruth? PoseTruth,
    SlotPoint? ProjectedReferenceDatum, double? PositionErrorPx, double? SignedAngleErrorDegrees, double? AngleErrorDegrees,
    double DetectedMs, double? AtTruthPoseMs, double ReadMs, string DetectedOverlay, string? AtTruthPoseOverlay)
{
    public string TimingScope => "ReadMs covers frame I/O, hashing, decoding and verification. DetectedMs covers matcher restoration and normal inspection. AtTruthPoseMs covers frame report initialization and measurement at the supplied pose. All three timers stop before overlay rendering and export.";
    public string MachineDecision => "NotProvided";

    internal static SlotBenchmarkExecution Run(SlotBundle bundle, string imagePath, string expectedSha256, BenchmarkPoseTruth? truth,
        string caseDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        using Mat image = SlotCommand.ReadGray8(imagePath, out string inputHash, token);
        if (!string.Equals(inputHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Benchmark frame content differs from its manifest SHA-256.");
        if (image.Width != bundle.Header.Width || image.Height != bundle.Header.Height)
            throw new InvalidDataException("Benchmark frame resolution differs from the taught reference frame.");
        double readMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        // The production slot path sees only the real frame and its locked model. No ground truth enters its search.
        started = Stopwatch.GetTimestamp();
        SlotInspection detected = SlotInspection.Inspect(bundle, image, inputHash, null, token);
        double detectedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        MatchingCoordinateTransform? detectedMap = detected.Pose == null ? null :
            MatchingCoordinateTransform.FromMatches(bundle.Header.ReferencePose.ToMatch(), detected.Pose.ToMatch());
        SlotInspection? atTruth = null;
        MatchingCoordinateTransform? truthMap = null;
        SlotPoint? projectedDatum = null;
        double? positionError = null, signedAngleError = null, truthMs = null;
        if (truth != null)
        {
            if (!SlotRecipe.PointInFrame(truth.ReferenceX, truth.ReferenceY, bundle.Header.Width, bundle.Header.Height) ||
                !double.IsFinite(truth.CurrentX) || !double.IsFinite(truth.CurrentY) || !double.IsFinite(truth.ClockwiseDegrees))
                throw new InvalidDataException("Benchmark truth needs an in-frame reference datum, finite current position and finite clockwise angle.");
            Point2d referenceDatum = new(truth.ReferenceX, truth.ReferenceY), currentDatum = new(truth.CurrentX, truth.CurrentY);
            double clockwise = Math.IEEERemainder(truth.ClockwiseDegrees, 360);
            // MatchingCoordinateTransform maps positive angles counterclockwise in image pixels.
            truthMap = new MatchingCoordinateTransform(referenceDatum, currentDatum, -clockwise, 1);
            if (detectedMap != null)
            {
                Point2d predicted = detectedMap.TransformPoint(referenceDatum);
                projectedDatum = SlotPoint.From(predicted);
                double dx = predicted.X - currentDatum.X, dy = predicted.Y - currentDatum.Y;
                positionError = Math.Sqrt(dx * dx + dy * dy);
                if (!double.IsFinite(positionError.Value)) throw new InvalidDataException("Benchmark truth position error exceeds the pixel range.");
                signedAngleError = Math.IEEERemainder(-detectedMap.AngleDegrees - clockwise, 360);
            }
            started = Stopwatch.GetTimestamp();
            atTruth = SlotInspection.ForFrame(bundle, image, inputHash);
            token.ThrowIfCancellationRequested();
            atTruth.MeasureEdges(bundle.Recipe, image, truthMap, token);
            truthMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        string detectedOverlay = "detected.png";
        string? truthOverlay = atTruth == null ? null : "at-truth-pose.png";
        Directory.CreateDirectory(caseDirectory);
        var created = new List<string>(2);
        try
        {
            SaveOverlay(bundle.Recipe, image, detected, detectedMap, projectedDatum, "detected",
                Path.Combine(caseDirectory, detectedOverlay), created, token);
            if (atTruth != null && truthMap != null && truth != null)
                SaveOverlay(bundle.Recipe, image, atTruth, truthMap, new SlotPoint(truth.CurrentX, truth.CurrentY), "truth pose",
                    Path.Combine(caseDirectory, truthOverlay!), created, token);
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            foreach (string path in created) File.Delete(path);
            throw;
        }
        return new SlotBenchmarkExecution(detected, atTruth, truth, projectedDatum, positionError, signedAngleError,
            signedAngleError.HasValue ? Math.Abs(signedAngleError.Value) : null, detectedMs, truthMs, readMs, detectedOverlay, truthOverlay);
    }

    private static void SaveOverlay(SlotRecipe recipe, Mat source, SlotInspection report, MatchingCoordinateTransform? map,
        SlotPoint? datum, string pathLabel, string path, List<string> created, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using Mat view = new();
        Cv2.CvtColor(source, view, ColorConversionCodes.GRAY2BGR);
        int stroke = view.Width >= 1200 ? 2 : 1;
        Scalar amber = new(0, 200, 255), good = new(40, 220, 80), missing = new(40, 40, 235), discarded = new(210, 60, 210);
        if (map != null)
        {
            var roi = recipe.DatumRoi;
            Point2d[] corners = map.TransformRoi(new Rect2d(roi.X, roi.Y, roi.Width, roi.Height));
            for (int i = 0; i < corners.Length; i++) DrawLine(view, corners[i], corners[(i + 1) % corners.Length], amber, stroke);
        }
        else
        {
            Rect search = recipe.SearchRoi?.ToRect() ?? new Rect(0, 0, source.Width, source.Height);
            Cv2.Rectangle(view, search, new Scalar(155, 155, 155), stroke);
        }
        if (datum != null) Dot(view, new Point2d(datum.X, datum.Y), amber, 4 * stroke);
        // A local refit draws the two station sets that produced its intersections.
        foreach (object raw in report.OverlayEdges)
        {
            token.ThrowIfCancellationRequested();
            JsonElement edge = JsonSerializer.SerializeToElement(raw, SlotRecipe.Json);
            JsonElement stations = edge.GetProperty("Stations");
            if (stations.ValueKind != JsonValueKind.Array) continue;
            double halfScan = edge.GetProperty("ScanLength").GetDouble() / 2;
            JsonElement ids = edge.GetProperty("UsedPointIds");
            var used = ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray().Select(x => x.GetInt32()).ToHashSet() : new HashSet<int>();
            var fitPoints = new List<Point2d>(used.Count);
            foreach (JsonElement station in stations.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                Point2d center = ReadPoint(station.GetProperty("Center")), normal = ReadPoint(station.GetProperty("Normal"));
                JsonElement hit = station.GetProperty("Point");
                bool observed = hit.ValueKind == JsonValueKind.Object;
                DrawLine(view, new Point2d(center.X - normal.X * halfScan, center.Y - normal.Y * halfScan),
                    new Point2d(center.X + normal.X * halfScan, center.Y + normal.Y * halfScan), observed ? new Scalar(220, 160, 30) : missing, stroke);
                if (!observed) continue;
                Point2d point = ReadPoint(hit);
                bool included = used.Contains(station.GetProperty("StationId").GetInt32());
                if (included) fitPoints.Add(point);
                Dot(view, point, included ? good : discarded, 2 * stroke);
            }
            JsonElement line = edge.GetProperty("Line");
            if (line.ValueKind == JsonValueKind.Object && fitPoints.Count >= 2)
            {
                double cx = line.GetProperty("CenterX").GetDouble(), cy = line.GetProperty("CenterY").GetDouble();
                double tx = -line.GetProperty("NormalY").GetDouble(), ty = line.GetProperty("NormalX").GetDouble();
                var along = fitPoints.Select(p => (p.X - cx) * tx + (p.Y - cy) * ty);
                double lo = along.Min(), hi = along.Max();
                DrawLine(view, new Point2d(cx + lo * tx, cy + lo * ty), new Point2d(cx + hi * tx, cy + hi * ty), good, stroke);
            }
        }
        if (report.LeftIntersection is { } left && report.RightIntersection is { } right)
        {
            Point2d a = new(left.X, left.Y), b = new(right.X, right.Y);
            Scalar section = new(255, 255, 0);
            DrawLine(view, a, b, section, stroke); Dot(view, a, section, 3 * stroke); Dot(view, b, section, 3 * stroke);
        }
        string reason = report.Outcome.FailureStage != null ? report.Outcome.FailureStage + "/" + report.Outcome.ErrorCode
            : report.WidthPx.HasValue ? report.WidthPx.Value.ToString("F3", CultureInfo.InvariantCulture) + " px" : "";
        string[] captions = { pathLabel + " / " + report.Status, reason };
        for (int i = 0; i < captions.Length; i++)
        {
            if (captions[i].Length == 0) continue;
            double font = view.Width >= 900 ? 0.75 : 0.42;
            int y = (i + 1) * (int)Math.Ceiling(font * 31);
            Cv2.PutText(view, captions[i], new Point(3, y), HersheyFonts.HersheySimplex, font, Scalar.Black, stroke + 2, LineTypes.AntiAlias);
            Cv2.PutText(view, captions[i], new Point(3, y), HersheyFonts.HersheySimplex, font, Scalar.White, stroke, LineTypes.AntiAlias);
        }
        token.ThrowIfCancellationRequested();
        byte[] bytes = view.ToBytes(".png");
        token.ThrowIfCancellationRequested();
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created.Add(path);
        output.Write(bytes);
    }

    private static Point2d ReadPoint(JsonElement p) => new(p.GetProperty("X").GetDouble(), p.GetProperty("Y").GetDouble());
    private static Point Raster(Point2d p) => new((int)Math.Round(p.X), (int)Math.Round(p.Y));
    private static void Dot(Mat view, Point2d p, Scalar color, int radius)
    {
        if (SlotRecipe.PointInFrame(p.X, p.Y, view.Width, view.Height))
            Cv2.Circle(view, Raster(p), radius, color, 1, LineTypes.AntiAlias);
    }

    private static void DrawLine(Mat view, Point2d a, Point2d b, Scalar color, int width)
    {
        if (a.X >= int.MinValue && a.X <= int.MaxValue && a.Y >= int.MinValue && a.Y <= int.MaxValue &&
            b.X >= int.MinValue && b.X <= int.MaxValue && b.Y >= int.MinValue && b.Y <= int.MaxValue)
            Cv2.Line(view, Raster(a), Raster(b), color, width, LineTypes.AntiAlias);
    }
}
