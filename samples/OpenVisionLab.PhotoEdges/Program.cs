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
var upper = FitEdge("upper", 117, 32, CaliperPolarity.Falling);
var lower = FitEdge("lower", 327, 24, CaliperPolarity.Rising);
SaveImage("lines.png", overlay);
var metrics = new
{
    width = gray.Width, height = gray.Height, edgePixels = Cv2.CountNonZero(edges.ResultImage),
    lines = new[] { upper, lower }
};
string json = JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(Path.Combine(output, "results.json"), json);
Console.WriteLine(json);
return 0;

object FitEdge(string name, int y, int scanLength, CaliperPolarity polarity)
{
    // Each station samples across the edge. Only accepted fits are drawn.
    var settings = new RotatedCaliperToolProperty
    {
        Shape = CaliperShape.Line, CenterX = 306, CenterY = y, AngleDegrees = 0,
        StationCount = 15, StationPitch = 32, ScanLength = scanLength, ScanSampleCount = scanLength + 1,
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
        Point Pixel(double x, double yCoord) => new((int)Math.Round(x), (int)Math.Round(yCoord));
        Cv2.Line(overlay, Pixel(endpoints[0][0], endpoints[0][1]), Pixel(endpoints[1][0], endpoints[1][1]),
            new Scalar(0, 224, 255), 3, LineTypes.AntiAlias);
        foreach (var pt in points)
        {
            Cv2.Circle(overlay, Pixel(pt.X, pt.Y), 4, new Scalar(18, 30, 36), -1, LineTypes.AntiAlias);
            Cv2.Circle(overlay, Pixel(pt.X, pt.Y), 3, new Scalar(255, 236, 41), -1, LineTypes.AntiAlias);
        }
    }
    return new { name, status = result.Acceptance.ToString(), reason = result.Reason, stations = settings.StationCount,
        used = points.Length, rmsPx = result.RmsResidual, endpoints };
}

void SaveImage(string name, Mat image)
{
    if (!Cv2.ImWrite(Path.Combine(output, name), image))
        throw new IOException($"Could not write {name}.");
}
