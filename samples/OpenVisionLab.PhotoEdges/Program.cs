using System.Text.Json;
using OpenCvSharp;
using OpenVisionLab.Vision2D;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

if (args.Length > 2)
{
    Console.Error.WriteLine("Usage: PhotoEdges [input image] [output directory]");
    return 2;
}

string input = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "input.png");
string output = args.Length > 1 ? args[1] : Path.Combine("artifacts", "photo-edges");
using var photo = Cv2.ImRead(input, ImreadModes.Color | ImreadModes.IgnoreOrientation);
if (photo.Empty())
{
    Console.Error.WriteLine($"Cannot read {input}.");
    return 2;
}

Directory.CreateDirectory(output);
using var gray = new Mat();
Cv2.CvtColor(photo, gray, ColorConversionCodes.BGR2GRAY);
using var detector = new EdgeDetectionTool();
detector.SetProperty(new EdgeDetectionToolProperty
{
    EdgeType = EdgeDetectionToolType.Canny,
    CannyThresholdLow = 70,
    CannyThresholdHigh = 150,
    CannyApertureSize = 3,
    UseL2Gradient = true
});
using var edges = detector.Execute(gray);
if (!edges.Success)
    throw new InvalidOperationException(edges.Message);
SaveImage("edges.png", edges.ResultImage);

using var overlay = photo.Clone();
const int stationPitch = 32;
var upper = FitEdge("upper", 117, 32, CaliperPolarity.Falling);
var lower = FitEdge("lower", 327, 24, CaliperPolarity.Rising);
SaveImage("lines.png", overlay);
var sectionCenter = new Point2d(306, 222);
var sectionDirection = new Point2d(0, 1);
var pair = CaliperEdgePairSelection.Select(new[] { upper.Fit }, new[] { lower.Fit },
    sectionCenter, sectionDirection, maximumParallelAngleDegrees: 3,
    maximumSupportDistancePx: stationPitch / 2.0, equivalentIntersectionPx: 0.35);
var gap = pair.Measurement;
DrawGap(overlay, gap);
SaveImage("gap.png", overlay);
var metrics = new
{
    width = gray.Width, height = gray.Height, edgePixels = Cv2.CountNonZero(edges.ResultImage),
    lines = new[] { upper.Metrics, lower.Metrics },
    gap = new
    {
        sectionCenter = XY(sectionCenter), direction = XY(sectionDirection),
        status = pair.Status.ToString(), widthPx = gap?.WidthPx,
        upperIntersection = XY(gap?.FirstIntersection), lowerIntersection = XY(gap?.SecondIntersection)
    }
};
string json = JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(Path.Combine(output, "results.json"), json);
Console.WriteLine(json);
return 0;

(CaliperMeasurementEvidence Fit, object Metrics) FitEdge(string name, int y, int scanLength, CaliperPolarity polarity)
{
    // Each station samples across the edge. Only accepted fits are drawn.
    var settings = new RotatedCaliperToolProperty
    {
        Shape = CaliperShape.Line, CenterX = 306, CenterY = y, AngleDegrees = 0,
        StationCount = 15, StationPitch = stationPitch, ScanLength = scanLength, ScanSampleCount = scanLength + 1,
        TangentWidth = 4, TangentSampleCount = 5, ContrastWindowSamples = 2,
        Polarity = polarity, MinimumContrast = 40, Selection = CaliperSelection.Strongest,
        QualityGateEnabled = true, MinimumPointCount = 8, MaximumRmsResidual = 1, MaximumResidual = 2,
        OutlierRemovalEnabled = true, OutlierResidualCutoff = 1.5, MaximumOutlierIterations = 3
    };
    var result = RotatedCaliperTool.Measure(gray, settings);
    var points = result.UsedPointIds.Select(id => result.Stations[id].EdgePoint!.Value).ToArray();
    double[][]? endpoints = null;
    if (result.Acceptance == CaliperAcceptance.Accepted && result.Line is { } line)
    {
        // Project just the supported span onto Normal dot P = SignedDistance.
        double[] LineAt(double x) => new[] { x, (line.SignedDistance - line.NormalX * x) / line.NormalY };
        endpoints = new[] { LineAt(points.Min(point => point.X)), LineAt(points.Max(point => point.X)) };
        Cv2.Line(overlay, Pixel(endpoints[0][0], endpoints[0][1]), Pixel(endpoints[1][0], endpoints[1][1]),
            new Scalar(0, 224, 255), 3, LineTypes.AntiAlias);
        foreach (var pt in points)
        {
            Cv2.Circle(overlay, Pixel(pt.X, pt.Y), 4, new Scalar(18, 30, 36), -1, LineTypes.AntiAlias);
            Cv2.Circle(overlay, Pixel(pt.X, pt.Y), 3, new Scalar(255, 236, 41), -1, LineTypes.AntiAlias);
        }
    }
    return (result, new { name, status = result.Acceptance.ToString(), reason = result.Reason, stations = settings.StationCount,
        used = points.Length, rmsPx = result.RmsResidual, endpoints });
}

static double[]? XY(Point2d? point) => point is { } p ? new[] { p.X, p.Y } : null;

static Point Pixel(double x, double y) => new((int)Math.Round(x), (int)Math.Round(y));

static void DrawGap(Mat image, CaliperSectionWidth? gap)
{
    string label = "No measurement";
    Point labelOrigin = new(16, 36);
    if (gap?.FirstIntersection is Point2d first && gap.SecondIntersection is Point2d second &&
        gap.WidthPx is double width)
    {
        Point a = Pixel(first.X, first.Y), b = Pixel(second.X, second.Y);
        var accent = new Scalar(64, 128, 255);
        Cv2.Line(image, a, b, Scalar.Black, 6, LineTypes.AntiAlias);
        Cv2.Line(image, a, b, accent, 3, LineTypes.AntiAlias);
        foreach (Point p in new[] { a, b })
        {
            Cv2.Circle(image, p, 6, Scalar.Black, -1, LineTypes.AntiAlias);
            Cv2.Circle(image, p, 4, accent, -1, LineTypes.AntiAlias);
        }
        label = FormattableString.Invariant($"{width:F2} px");
        labelOrigin = Pixel(first.X + 15, (first.Y + second.Y) / 2);
    }
    Cv2.PutText(image, label, labelOrigin, HersheyFonts.HersheySimplex, 0.9,
        Scalar.Black, 5, LineTypes.AntiAlias);
    Cv2.PutText(image, label, labelOrigin, HersheyFonts.HersheySimplex, 0.9,
        Scalar.White, 2, LineTypes.AntiAlias);
}

void SaveImage(string name, Mat image)
{
    if (!Cv2.ImWrite(Path.Combine(output, name), image))
        throw new IOException($"Could not write {name}.");
}
