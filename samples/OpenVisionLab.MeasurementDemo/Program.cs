using System.Text.Json;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

if (args.Length > 1)
{
    Console.Error.WriteLine("Usage: OpenVisionLab.MeasurementDemo [output-directory]");
    return 2;
}

Demo.Run(Path.GetFullPath(args.FirstOrDefault() ?? "measurement-demo-output"));
return 0;

internal static class Demo
{
    private const int Width = 160, Height = 120, LeftBoundaryX = 70, SectionY = 60, StationCount = 9;
    private const int OverlayScale = 3;
    private const double FocalLengthPx = 200, WorkingDepthMm = 100, GridSpacingMm = 7;
    private const double NominalScaleMmPerPx = WorkingDepthMm / FocalLengthPx;
    private static readonly Point2d Principal = new((Width - 1) / 2d, (Height - 1) / 2d);
    private static readonly Scalar LeftColor = new(238, 225, 38);
    private static readonly Scalar RightColor = new(32, 158, 255);
    private static readonly Scalar SectionColor = new(42, 240, 255);

    internal static void Run(string output)
    {
        Directory.CreateDirectory(output);

        var poses = new[]
        {
            new CameraPose(.32, .11, -2, 0, 110),
            new CameraPose(-.29, .27, 6, -1, 105),
            new CameraPose(.16, -.38, -6, 2, 105),
            new CameraPose(-.38, -.26, 2, 4, 110)
        };
        var workingPose = new CameraPose(0, 0, 0, 0, WorkingDepthMm);
        Point2d[] grid = (from y in Enumerable.Range(-3, 7)
                          from x in Enumerable.Range(-4, 9)
                          select new Point2d(x * GridSpacingMm, y * GridSpacingMm)).ToArray();
        PlanarCalibrationCorrespondence[][] intrinsicViews = poses.Select(pose => ObserveGrid(grid, pose)).ToArray();
        PlanarCalibrationCorrespondence[] workingPlane = ObserveGrid(grid, workingPose);
        var teaching = PlanarCalibrationTeaching.Teach(new Size(Width, Height), intrinsicViews, workingPlane);
        Require(Near(teaching.ReprojectionRmsPx, 0, .001) && Near(teaching.WorkingPlaneFitRmsMm, 0, .001),
            "Synthetic calibration fits must agree with the pinhole input.");

        var frames = new[]
        {
            MeasureSlot(output, "normal", 20, teaching.Calibration),
            MeasureSlot(output, "wide", 24, teaching.Calibration),
            MeasureSlot(output, "missing", null, teaching.Calibration)
        };
        var corner = MeasureCorners(output);
        var (calibrationImage, calibrationOverlay) = RenderCalibration(output, workingPlane, teaching);
        var calibration = new
        {
            label = "Synthetic pinhole correspondences",
            imageSize = new[] { Width, Height },
            nominalScaleMmPerPx = NominalScaleMmPerPx,
            gridSpacingMm = GridSpacingMm,
            camera = new { focalLengthPx = new[] { FocalLengthPx, FocalLengthPx }, principalPointPx = XY(Principal), k1 = 0, k2 = 0 },
            intrinsicViews = poses.Select((pose, i) => new { id = $"tilt-{i + 1}", pose, points = Describe(intrinsicViews[i]) }),
            workingPlane = new
            {
                id = "fronto-parallel", pose = workingPose, points = Describe(workingPlane),
                image = calibrationImage, overlay = calibrationOverlay
            },
            fit = new
            {
                teaching.IntrinsicViewCount, teaching.IntrinsicPointCount, teaching.WorkingPlanePointCount,
                teaching.ReprojectionRmsPx, teaching.WorkingPlaneFitRmsMm,
                focalLengthPx = XY(teaching.FocalLengthPx), principalPointPx = XY(teaching.PrincipalPointPx),
                teaching.K1, teaching.K2, teaching.IdealPixelToMillimeters,
                validPixelHull = teaching.Calibration.ValidPixelHull.Select(XY)
            }
        };

        string resultsPath = Path.Combine(output, "results.json");
        string temporaryPath = resultsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new { frames, corner, calibration },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
        File.Move(temporaryPath, resultsPath, overwrite: true);
        Console.WriteLine(resultsPath);
    }

    private static FrameResult MeasureSlot(string output, string id, int? expectedWidthPx, PlanarPixelCalibration calibration)
    {
        using var source = new Mat(Height, Width, MatType.CV_8UC1, Scalar.All(200));
        int darkWidth = expectedWidthPx ?? Width - LeftBoundaryX;
        Cv2.Rectangle(source, new Rect(LeftBoundaryX, 22, darkWidth, 76), Scalar.All(28), Cv2.FILLED);
        string image = SavePng(source, output, id);

        var left = RotatedCaliperTool.Measure(source, Scan(LeftBoundaryX, CaliperPolarity.Falling));
        var right = RotatedCaliperTool.Measure(source, Scan(92, CaliperPolarity.Rising));
        var pair = CaliperEdgePairSelection.Select(new[] { left }, new[] { right },
            new Point2d(80, SectionY), new Point2d(1, 0), 3, 2, .35);
        var measured = pair.Measurement;
        Point2d[] leftPoints = StationPoints(left), rightPoints = StationPoints(right);
        Require(leftPoints.Length == StationCount && leftPoints.All(p => Near(p.X, LeftBoundaryX - .5, .02)),
            $"{id}: expected all left-wall station detections.");

        using var overlay = new Mat();
        PrepareOverlay(source, overlay);
        foreach (var point in leftPoints)
            Mark(overlay, point, LeftColor);
        foreach (var point in rightPoints)
            Mark(overlay, point, RightColor);

        double? widthMm = null;
        double[][]? intersections = null;
        string widthLabel = "Width unavailable";
        if (expectedWidthPx is int expected)
        {
            double expectedRightX = LeftBoundaryX + expected - .5;
            Require(pair.Status == CaliperEdgePairStatus.Measured && measured?.WidthPx is double widthPx &&
                Near(widthPx, expected, .02) && rightPoints.Length == StationCount &&
                rightPoints.All(p => Near(p.X, expectedRightX, .02)), $"{id}: expected width and right-wall detections.");
            Point2d first = measured!.FirstIntersection!.Value, second = measured.SecondIntersection!.Value;
            Require(Near(first.X, LeftBoundaryX - .5, .02) && Near(second.X, expectedRightX, .02) &&
                Near(first.Y, SectionY, .02) && Near(second.Y, SectionY, .02), $"{id}: unexpected section intersections.");
            var metricStatus = calibration.MeasureDistanceMillimeters(first, second, out widthMm);
            Require(metricStatus == PlanarCalibrationStatus.Measured && widthMm is double mm &&
                Near(mm, expected * NominalScaleMmPerPx, .002), $"{id}: unexpected calibrated width.");
            intersections = new[] { XY(first), XY(second) };
            Cv2.Line(overlay, OverlayPoint(first), OverlayPoint(second), Scalar.Black, 4, LineTypes.AntiAlias);
            Cv2.Line(overlay, OverlayPoint(first), OverlayPoint(second), SectionColor, 2, LineTypes.AntiAlias);
            Mark(overlay, first, SectionColor);
            Mark(overlay, second, SectionColor);
            widthLabel = FormattableString.Invariant($"{measured.WidthPx:F2} px / {widthMm:F3} mm");
        }
        else
        {
            Require(pair.Status == CaliperEdgePairStatus.NoSupportedPair && rightPoints.Length == 0 && measured is null,
                "Missing wall must preserve the left detections and return no pair.");
        }

        string status = $"Slot {id}  |  {pair.Status}";
        Caption(overlay, status, $"{widthLabel}  |  Left {leftPoints.Length} / Right {rightPoints.Length}");
        string overlayFile = SavePng(overlay, output, id + "-overlay");
        Console.WriteLine($"{status}  |  {widthLabel}");
        return new FrameResult(id, image, overlayFile, leftPoints.Select(XY).ToArray(), rightPoints.Select(XY).ToArray(),
            intersections, measured?.WidthPx, widthMm, pair.Status.ToString());
    }

    private static RotatedCaliperToolProperty Scan(double x, CaliperPolarity polarity) => new()
    {
        Shape = CaliperShape.Line, CenterX = x, CenterY = SectionY, AngleDegrees = -90,
        StationCount = StationCount, StationPitch = 7, ScanLength = 14, ScanSampleCount = 15,
        Polarity = polarity, QualityGateEnabled = true, MinimumPointCount = 7,
        MaximumRmsResidual = .5, MaximumResidual = 1
    };

    private static object MeasureCorners(string output)
    {
        using var source = new Mat(Height, Width, MatType.CV_8UC1, Scalar.All(24));
        Cv2.Rectangle(source, new Rect(19, 16, 44, 30), Scalar.All(238), Cv2.FILLED);
        Cv2.Rectangle(source, new Rect(93, 20, 43, 27), Scalar.All(208), Cv2.FILLED);
        Cv2.Rectangle(source, new Rect(22, 70, 41, 32), Scalar.All(180), Cv2.FILLED);
        Cv2.Rectangle(source, new Rect(94, 72, 45, 29), Scalar.All(152), Cv2.FILLED);
        string image = SavePng(source, output, "corner");
        using var tool = new CornerTool();
        var runs = new[] { 4, 12 }.Select(cap =>
        {
            tool.Configure(maxCorners: cap, qualityLevel: .01, minimumDistancePx: 8);
            using var result = tool.Execute(source);
            Require(result.Success && tool.results.Count == cap, $"Corner cap {cap}: {result.ErrorCode} ({tool.results.Count} points).");
            using var overlay = new Mat();
            PrepareOverlay(source, overlay);
            foreach (var corner in tool.results)
                Cv2.Circle(overlay, OverlayPoint(corner.Center), 7, LeftColor, 2, LineTypes.AntiAlias);
            Caption(overlay, $"Corner max {cap}", $"{tool.results.Count} detected");
            return new
            {
                cap,
                overlay = SavePng(overlay, output, $"corner-{cap}-overlay"),
                points = tool.results.Select(c => XY(c.Center)).ToArray()
            };
        }).ToArray();
        Require(runs[0].points.All(p => runs[1].points.Any(q => p.SequenceEqual(q))),
            "The larger corner result must retain the lower cap's points.");
        Console.WriteLine($"Corners  |  {runs[0].points.Length} and {runs[1].points.Length} detected");
        return new { image, runs };
    }

    private static (string Image, string Overlay) RenderCalibration(string output,
        PlanarCalibrationCorrespondence[] points, PlanarCalibrationTeachingResult teaching)
    {
        using var source = new Mat(Height, Width, MatType.CV_8UC1, Scalar.All(32));
        foreach (var point in points)
        {
            var pixel = point.DistortedPixel;
            // Fixed-point drawing retains half-pixel centers on the working plane.
            Cv2.Circle(source, new Point((int)(2 * pixel.X), (int)(2 * pixel.Y)), 4, Scalar.All(220),
                Cv2.FILLED, LineTypes.AntiAlias, 1);
        }

        using var overlay = new Mat();
        PrepareOverlay(source, overlay);
        var hull = teaching.Calibration.ValidPixelHull;
        Cv2.Polylines(overlay, new[] { hull.Select(OverlayPoint).ToArray() }, true, SectionColor, 2, LineTypes.AntiAlias);
        string residuals = FormattableString.Invariant(
            $"RMS {teaching.ReprojectionRmsPx:E2} px reprojection / {teaching.WorkingPlaneFitRmsMm:E2} mm plane");
        Caption(overlay, $"Working plane  |  {points.Length} sites and valid hull", residuals);
        Console.WriteLine($"Calibration  |  {residuals}");
        return (SavePng(source, output, "calibration"), SavePng(overlay, output, "calibration-overlay"));
    }

    private static PlanarCalibrationCorrespondence[] ObserveGrid(Point2d[] grid, CameraPose pose)
    {
        double cx = Math.Cos(pose.TiltXRadians), sx = Math.Sin(pose.TiltXRadians);
        double cy = Math.Cos(pose.TiltYRadians), sy = Math.Sin(pose.TiltYRadians);
        return grid.Select(site =>
        {
            // Apply X tilt, Y tilt and translation before pinhole projection.
            double z = sx * site.Y;
            double depth = pose.DepthMm - sy * site.X + cy * z;
            double px = Principal.X + FocalLengthPx * (pose.TranslateXMm + cy * site.X + sy * z) / depth;
            double py = Principal.Y + FocalLengthPx * (pose.TranslateYMm + cx * site.Y) / depth;
            return new PlanarCalibrationCorrespondence(site, new Point2d(px, py));
        }).ToArray();
    }

    private static object[] Describe(PlanarCalibrationCorrespondence[] points) => points.Select((p, i) => new
    {
        id = $"R{i / 9 + 1}C{i % 9 + 1}", boardMm = XY(p.BoardPointMm), pixel = XY(p.DistortedPixel)
    }).ToArray();

    private static void PrepareOverlay(Mat source, Mat overlay)
    {
        using var enlarged = new Mat();
        using var color = new Mat();
        Cv2.Resize(source, enlarged, new Size(Width * OverlayScale, Height * OverlayScale),
            interpolation: InterpolationFlags.Nearest);
        Cv2.CvtColor(enlarged, color, ColorConversionCodes.GRAY2BGR);
        Cv2.CopyMakeBorder(color, overlay, 0, 60, 0, 0, BorderTypes.Constant, new Scalar(30, 25, 22));
    }

    private static Point OverlayPoint(Point2d point) => new(
        (int)Math.Round((point.X + .5) * OverlayScale - .5),
        (int)Math.Round((point.Y + .5) * OverlayScale - .5));

    private static void Mark(Mat overlay, Point2d point, Scalar color)
    {
        Point center = OverlayPoint(point);
        Cv2.Circle(overlay, center, 5, Scalar.Black, Cv2.FILLED, LineTypes.AntiAlias);
        Cv2.Circle(overlay, center, 3, color, Cv2.FILLED, LineTypes.AntiAlias);
    }

    private static void Caption(Mat overlay, string title, string detail)
    {
        int bottom = Height * OverlayScale;
        Cv2.PutText(overlay, title, new Point(12, bottom + 23), HersheyFonts.HersheySimplex, .62, Scalar.White, 1, LineTypes.AntiAlias);
        Cv2.PutText(overlay, detail, new Point(12, bottom + 46), HersheyFonts.HersheySimplex, .46, Scalar.White, 1, LineTypes.AntiAlias);
    }

    private static string SavePng(Mat source, string output, string name)
    {
        string file = name + ".png";
        File.WriteAllBytes(Path.Combine(output, file), source.ToBytes(".png"));
        return file;
    }

    private static Point2d[] StationPoints(CaliperMeasurementEvidence fit) =>
        fit.Stations.Where(s => s.EdgePoint.HasValue).Select(s => s.EdgePoint!.Value).ToArray();

    private static double[] XY(Point2d p) => new[] { p.X, p.Y };
    private static bool Near(double value, double expected, double tolerance) => Math.Abs(value - expected) <= tolerance;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private readonly record struct CameraPose(double TiltXRadians, double TiltYRadians,
        double TranslateXMm, double TranslateYMm, double DepthMm);

    private sealed record FrameResult(string Id, string Image, string Overlay, double[][] Left, double[][] Right,
        double[][]? Intersections, double? WidthPx, double? WidthMm, string Status);
}
