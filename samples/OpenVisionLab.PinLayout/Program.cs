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

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: PinLayout <recipe.json> <observations.json>");
    return 2;
}

try
{
    var recipe = Read<Recipe>(args[0]);
    var input = Read<Observations>(args[1]);
    Console.WriteLine(JsonSerializer.Serialize(Inspect(recipe, input), json));
    return 0;
}
catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

T Read<T>(string file) where T : class => JsonSerializer.Deserialize<T>(File.ReadAllText(file), json)
    ?? throw new InvalidDataException("Expected one JSON object.");

static object Inspect(Recipe recipe, Observations input)
{
    if (string.IsNullOrWhiteSpace(recipe.ReferenceFrame) || string.IsNullOrWhiteSpace(input.ImageFrame))
        throw new ArgumentException("Name the reference and current-image pixel frames.");
    if (!FiniteLimit(recipe.AssociationRadiusPx) || !FiniteLimit(recipe.BodyTolerancePx) || !FiniteLimit(recipe.TipTolerancePx))
        throw new ArgumentException("The association radius and both tolerances must be finite and nonnegative.");
    Point2d nominalTipRef = recipe.NominalTipRefPx.ToPoint();
    var drawing = Points(recipe.Sites, "drawing sites");
    var bodies = Points(input.Bodies, "bodies");
    var tips = Points(input.Tips, "tips");
    if (drawing.Count == 0 || bodies.Keys.Any(drawing.ContainsKey) || tips.Keys.Any(id => !bodies.ContainsKey(id)))
        throw new ArgumentException("Supply named drawing sites and distinct observation IDs. Each tip must share a measured body ID.");
    if (input.CheckedEmptySiteIds == null || input.CheckedEmptySiteIds.Any(id => id == null || !drawing.ContainsKey(id)))
        throw new ArgumentException("Checked-empty IDs must be drawing-site IDs.");
    var checkedEmpty = input.CheckedEmptySiteIds.ToHashSet(StringComparer.Ordinal);
    if (checkedEmpty.Count != input.CheckedEmptySiteIds.Length)
        throw new ArgumentException("Checked-empty IDs must be unique.");

    ArgumentNullException.ThrowIfNull(input.FixturePoses);
    var fixturePoses = input.FixturePoses.Select(p => new MatchingCoordinateTransform(
        p.ReferenceAnchorPx.ToPoint(), p.ImageAnchorPx.ToPoint(), p.AngleDegrees, p.Scale)).ToArray();
    var layout = fixturePoses.Length == 0 ? null : FeatureLayoutInspection.Measure(drawing, bodies, recipe.AssociationRadiusPx, fixturePoses);
    if (layout != null && checkedEmpty.Any(id => layout.Sites[id].CandidateIds.Count != 0))
        throw new ArgumentException("A checked-empty site also has a body candidate.");

    Dictionary<string, PinLayoutSiteEvidence>? pins = null;
    int? poseIndex = null;
    if (layout?.BestPoseIndices.Count == 1)
    {
        poseIndex = layout.BestPoseIndices[0];
        var pose = fixturePoses[poseIndex.Value];
        var nominalTipPx = pose.TransformPoint(nominalTipRef) - pose.TransformPoint(new Point2d(0, 0));
        pins = PinRowInspection.Evaluate(layout, tips, nominalTipPx, recipe.BodyTolerancePx, recipe.TipTolerancePx)
            .ToDictionary(pin => pin.Body.Id, StringComparer.Ordinal);
    }

    return new
    {
        recipe.ReferenceFrame, input.ImageFrame, unit = "px", axes = "X right, Y down",
        fixtureState = layout == null ? "Unobserved" : poseIndex.HasValue ? "Resolved" : "Ambiguous",
        poseIndex, bestPoseIndices = layout?.BestPoseIndices,
        unmatchedObservationIds = layout?.UnmatchedObservationIds,
        sites = recipe.Sites.Select(sample =>
        {
            var site = layout?.Sites[sample.Id];
            var pin = pins?.GetValueOrDefault(sample.Id);
            string state = !poseIndex.HasValue ? "Unresolved" : site!.Status switch
            {
                FeatureRowSiteStatus.Missing => checkedEmpty.Contains(sample.Id) ? "Missing" : "Unobserved",
                _ => site.Status.ToString()
            };
            return new
            {
                siteId = sample.Id, bodyState = state, observationId = site?.ObservationId,
                candidateIds = site?.CandidateIds ?? Array.Empty<string>(),
                expectedBodyPx = PixelPoint.From(site?.ExpectedImagePoint), observedBodyPx = PixelPoint.From(site?.ObservedPoint),
                imageErrorPx = PixelPoint.From(site?.ImageErrorPx), relativeTipErrorPx = PixelPoint.From(pin?.RelativeTipErrorPx),
                bodyDisplaced = pin?.BodyDisplaced, tipBent = pin?.TipBent
            };
        }).ToArray()
    };
}

static Dictionary<string, Point2d> Points(NamedPoint[] values, string name)
{
    ArgumentNullException.ThrowIfNull(values);
    if (values.Any(point => string.IsNullOrWhiteSpace(point.Id))) throw new ArgumentException($"Name every element of {name}.");
    return values.ToDictionary(point => point.Id, point => new PixelPoint(point.X, point.Y).ToPoint(), StringComparer.Ordinal);
}

static bool FiniteLimit(double value) => double.IsFinite(value) && value >= 0;

sealed record Recipe([property: JsonRequired] string ReferenceFrame, [property: JsonRequired] NamedPoint[] Sites,
    [property: JsonRequired] PixelPoint NominalTipRefPx, [property: JsonRequired] double AssociationRadiusPx,
    [property: JsonRequired] double BodyTolerancePx, [property: JsonRequired] double TipTolerancePx);
sealed record Observations([property: JsonRequired] string ImageFrame, [property: JsonRequired] FixturePose[] FixturePoses,
    [property: JsonRequired] NamedPoint[] Bodies, [property: JsonRequired] NamedPoint[] Tips, [property: JsonRequired] string[] CheckedEmptySiteIds);
readonly record struct FixturePose([property: JsonRequired] PixelPoint ReferenceAnchorPx, [property: JsonRequired] PixelPoint ImageAnchorPx,
    [property: JsonRequired] double AngleDegrees, [property: JsonRequired] double Scale);
readonly record struct NamedPoint([property: JsonRequired] string Id, [property: JsonRequired] double X, [property: JsonRequired] double Y);
readonly record struct PixelPoint([property: JsonRequired] double X, [property: JsonRequired] double Y)
{
    internal Point2d ToPoint() => double.IsFinite(X) && double.IsFinite(Y) ? new Point2d(X, Y) :
        throw new ArgumentException("Coordinates must be finite.");

    internal static PixelPoint? From(Point2d? point) => point is Point2d p ? new PixelPoint(p.X, p.Y) : null;
}
