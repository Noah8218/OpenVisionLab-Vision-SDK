using System.Globalization;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Tool;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string images = Path.Combine(AppContext.BaseDirectory, "images");
string templatePath = args.Length >= 2 ? args[0] : Path.Combine(images, "inductor.png");
string[] frames = args.Length >= 2
    ? args[1..]
    : new[] { "board.png", "rotated.png", "covered.png" }.Select(name => Path.Combine(images, name)).ToArray();
if (args.Length == 1)
{
    Console.Error.WriteLine("Supply both a template and a search image, or omit both to run the three examples.");
    return 2;
}

using var matcher = new EdgeBasedTemplateMatchingTool { TeachingGridSize = 4, UsePoseRefinement = true };
matcher.SetProperty(new EdgeBasedTemplateMatchingToolProperty
{
    SCORE_MIN = 0.63, NUM_MATCH = 1,
    USE_UNIQUE_MATCH_VALIDATION = true, UNIQUE_MATCH_MIN_SCORE_MARGIN = 0.045,
    CANNY_LOW = 30, CANNY_HIGH = 90, CONTOUR_RETRIEVAL_MODE = RetrievalModes.List,
    MAX_TEMPLATE_POINTS = 300, MIN_GRADIENT_MAGNITUDE = 7,
    USE_FIND_ANGLE = true, FIND_ANGLE_MIN = -24, FIND_ANGLE_MAX = 24, FIND_ANGLE = 2,
    SEARCH_STEP = 2, USE_POSITION_REFINE = true, USE_SUBPIXEL_REFINE = true,
    USE_FIND_SCALE = false, USE_HYBRID_VERIFY = false, USE_DRAW_IMAGE = true
});
using var template = ReadGray(templatePath);
matcher.SetTemplateImage(template);
matcher.SetLearnedModel(matcher.PrepareLearnedModel("reference"));

string output = Path.Combine(Environment.CurrentDirectory, "photo-matches");
Directory.CreateDirectory(output);
for (int i = 0; i < frames.Length; i++)
{
    string name = Path.GetFileName(frames[i]);
    using var frame = ReadGray(frames[i]);
    using var result = matcher.Execute(frame);
    if (result.Success)
    {
        var match = matcher.results.Single();
        Console.WriteLine($"{name}  ({match.Center.X:F2}, {match.Center.Y:F2}) px  {match.Angle:F2} deg  {match.Score:F3}/100");
    }
    else if (result.ErrorCode == VisionToolErrorCode.MatchingNoResult)
    {
        Console.WriteLine($"{name}  {result.ErrorCode}");
    }
    else
    {
        throw new InvalidOperationException(result.Message, result.Exception);
    }

    string file = Path.Combine(output, $"{i + 1:D2}-{Path.GetFileNameWithoutExtension(name)}.png");
    if (!Cv2.ImWrite(file, result.Success ? result.ResultImage : frame))
        throw new IOException($"Could not write {file}");
}
Console.WriteLine($"Images: {output}");
return 0;

static Mat ReadGray(string path)
{
    var image = Cv2.ImRead(path, ImreadModes.Grayscale | ImreadModes.IgnoreOrientation);
    if (!image.Empty()) return image;
    image.Dispose();
    throw new InvalidDataException($"Could not read {path}");
}
