using OpenCvSharp;
using OpenVisionLab.Vision2D.Blob;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

if (args.Length > 1)
{
    Console.Error.WriteLine("Usage: PhotoBlobs [output.png]");
    return 2;
}

var photo = Path.Combine(AppContext.BaseDirectory, "pcb2-0939.jpg");
using var gray = Cv2.ImRead(photo, ImreadModes.Grayscale | ImreadModes.IgnoreOrientation);
if (gray.Empty())
{
    Console.Error.WriteLine($"Could not read {photo}");
    return 1;
}

var region = new Rect(340, 338, 688, 390);
var settings = new BlobToolProperty
{
    USE_ROI = true, CvROI = region,
    USE_THRESHOLD = true, THRESHOLD = 170, THRESHOLD_TYPES = ThresholdTypes.Binary,
    MIN_AREA = 300, MAX_AREA = 2000,
    FillFractionGateEnabled = true, MinimumFillFraction = 0.47,
    EccentricityGateEnabled = true, MaximumEccentricity = 0.83
};

using var tool = new BlobTool();
tool.SetProperty(settings);
using var result = tool.Execute(gray);
if (!result.Success)
{
    Console.Error.WriteLine($"{result.ErrorName}: {result.Message}");
    return 1;
}

var candidates = tool.candidates;
var kept = candidates.Where(c => c.Accepted).ToList();
var areaCount = candidates.Count(c => c.Area >= settings.MIN_AREA && c.Area <= settings.MAX_AREA);
Console.WriteLine($"Components: {candidates.Count}; within area limits: {areaCount}; within shape limits: {kept.Count}");

using var overlay = new Mat();
Cv2.CvtColor(gray, overlay, ColorConversionCodes.GRAY2BGR);
foreach (var blob in kept)
{
    var box = blob.Bounding;
    Cv2.Rectangle(overlay, new Rect(box.X, box.Y, box.Width, box.Height), new Scalar(70, 225, 70), 3);
}

var output = args.Length == 1 ? args[0] : "blob-result.png";
using var crop = new Mat(overlay, region);
if (!Cv2.ImWrite(output, crop))
    throw new IOException($"Could not write {output}");
return 0;
