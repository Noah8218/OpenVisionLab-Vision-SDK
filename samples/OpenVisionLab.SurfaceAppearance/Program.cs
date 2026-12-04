using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;

var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    WriteIndented = true
};

if (args.Length != 3 || args[0] is not ("spot" or "scratch"))
{
    Console.Error.WriteLine("Usage: SurfaceAppearance <spot|scratch> <Gray8 image> <application recipe.json>");
    return 2;
}

try
{
    using var frame = Cv2.ImRead(args[1], ImreadModes.Unchanged);
    if (frame.Empty() || frame.Dims != 2 || frame.Type() != MatType.CV_8UC1)
        throw new InvalidDataException("Expected a readable, nonempty single-channel 8-bit image (CV_8UC1).");
    string recipe = File.ReadAllText(args[2]);
    object result = args[0] == "spot"
        ? InspectSpots(frame, ReadRecipe<SpotRecipe>(recipe))
        : InspectScratches(frame, ReadRecipe<ScratchRecipe>(recipe));
    Console.WriteLine(JsonSerializer.Serialize(result, json));
    return 0;
}
catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or JsonException or OpenCVException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

T ReadRecipe<T>(string text) where T : class =>
    JsonSerializer.Deserialize<T>(text, json) ?? throw new InvalidDataException("Expected a recipe object.");

static object InspectSpots(Mat frame, SpotRecipe recipe)
{
    Rect region = InspectRegion(frame, recipe.RegionPx);
    using var field = new Mat(frame, region);
    var result = LocalSpotInspection.Measure(field,
        exclusionRadiusPx: recipe.ExclusionRadiusPx,
        backgroundRadiusPx: recipe.BackgroundRadiusPx,
        minimumContrast: recipe.MinimumContrastGray8,
        minimumAreaPx: recipe.MinimumAreaPx);
    return new
    {
        operation = "spot",
        status = result.ValidPixels == 0 ? "Unmeasured" : result.Spots.Count == 0 ? "NoResponses" : "Responses",
        inspectedRegionPx = Box(region),
        result.ValidPixels,
        spots = result.Spots.Select(spot => new
        {
            spot.Bright,
            spot.AreaPx,
            centerPx = new { x = spot.Center.X + region.X, y = spot.Center.Y + region.Y },
            boundsPx = Box(new Rect(spot.Bounds.X + region.X, spot.Bounds.Y + region.Y, spot.Bounds.Width, spot.Bounds.Height))
        }).ToArray()
    };
}

static object InspectScratches(Mat frame, ScratchRecipe recipe)
{
    Rect region = InspectRegion(frame, recipe.RegionPx);
    using var field = new Mat(frame, region);
    var result = DirectionalScratchInspection.MeasureWithCoverage(field,
        flankDistancePx: recipe.FlankDistancePx,
        axialSupportPx: recipe.AxialSupportPx,
        directionCount: recipe.DirectionCount,
        minimumContrast: recipe.MinimumContrastGray8,
        minimumLengthPx: recipe.MinimumLengthPx,
        minimumAspect: recipe.MinimumAspect);
    return new
    {
        operation = "scratch",
        status = result.ValidPixels == 0 ? "Unmeasured" : result.Responses.Count == 0 ? "NoResponses" : "Responses",
        inspectedRegionPx = Box(region),
        result.ValidPixels,
        scratches = result.Responses.Select(response => new
        {
            response.Bright,
            response.LengthPx,
            response.WidthPx,
            response.AngleDegrees,
            centerPx = new { x = response.Center.X + region.X, y = response.Center.Y + region.Y }
        }).ToArray()
    };
}

static object Box(Rect box) => new { x = box.X, y = box.Y, width = box.Width, height = box.Height };

static Rect InspectRegion(Mat frame, ImageRegion? requested)
{
    if (requested == null) return new Rect(0, 0, frame.Cols, frame.Rows);
    if (requested.X < 0 || requested.Y < 0 || requested.Width <= 0 || requested.Height <= 0 ||
        (long)requested.X + requested.Width > frame.Cols || (long)requested.Y + requested.Height > frame.Rows)
        throw new ArgumentException("The requested region must be nonempty and inside the input image.");
    return new Rect(requested.X, requested.Y, requested.Width, requested.Height);
}

sealed record ImageRegion(int X, int Y, int Width, int Height);

sealed class SpotRecipe
{
    public ImageRegion? RegionPx { get; init; }
    public required int ExclusionRadiusPx { get; init; }
    public required int BackgroundRadiusPx { get; init; }
    public required double MinimumContrastGray8 { get; init; }
    public required int MinimumAreaPx { get; init; }
}

sealed class ScratchRecipe
{
    public ImageRegion? RegionPx { get; init; }
    public required double FlankDistancePx { get; init; }
    public required double AxialSupportPx { get; init; }
    public required int DirectionCount { get; init; }
    public required double MinimumContrastGray8 { get; init; }
    public required double MinimumLengthPx { get; init; }
    public required double MinimumAspect { get; init; }
}
