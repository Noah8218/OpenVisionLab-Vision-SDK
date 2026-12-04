using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FirstInspection;

internal static class SlotCommand
{
    internal const string Usage = "slot teach <reference-gray8-image> <slot-recipe.json> <new-bundle> | slot load <bundle> | slot inspect <bundle> <gray8-image> [--acquisition <acquisition.json>] [--cancel-after-ms N] | slot benchmark <manifest.json> <new-output-dir> [halcon-results.json | --providers <lock.json> [submission.json ...]] | slot audit-splits <new-report.json> <manifest.json> <manifest.json> [...]. CPU, fixed scale; millimeter width requires matching Host calibration approval and frame identity.";

    internal static int Run(List<string> args, CancellationTokenSource cancellation, int? cancelAfterMs, string commandId, string shotId, string? acquisitionPath)
    {
        CancellationToken token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        string action = args.Count > 1 ? args[1] : "";
        if (cancelAfterMs.HasValue && action is not ("inspect" or "benchmark" or "audit-splits")) throw new ArgumentException("Slot --cancel-after-ms requires inspect, benchmark or audit-splits.");
        void Write(object report) => HostOutcome.Write(report, commandId, shotId, SlotRecipe.Json);
        if (action == "audit-splits" && args.Count >= 5)
        {
            if (cancelAfterMs.HasValue) cancellation.CancelAfter(cancelAfterMs.Value);
            return SlotSplitAudit.Run(args[2], args.Skip(3), token, Write);
        }
        bool providers = args.Count >= 5 && args[4] == "--providers";
        if (action == "benchmark" && (providers ? args.Count is >= 6 and <= 9 : args.Count is 4 or 5))
        {
            if (cancelAfterMs.HasValue) cancellation.CancelAfter(cancelAfterMs.Value);
            Write(SlotBenchmark.Run(args[2], args[3], args.Count == 5 ? args[4] : null, token,
                providers ? args.Skip(5).ToArray() : null));
            return 0;
        }
        if (action == "teach" && args.Count == 5)
            return Teach(args[2], args[3], args[4], token, Write);
        if (action == "load" && args.Count == 3)
        {
            SlotBundle bundle = SlotBundle.Open(args[2], token);
            using var matcher = bundle.RestoreMatcher(token);
            token.ThrowIfCancellationRequested();
            Write(new
            {
                Status = "LoadedOnly", ProbePerformed = false, InspectionPerformed = false, Units = "px",
                bundle.Header, bundle.Recipe, bundle.BundleSha256, Packages = Program.PackageIdentities()
            });
            return 0;
        }
        if (action == "inspect" && args.Count == 4)
        {
            if (cancelAfterMs.HasValue) cancellation.CancelAfter(cancelAfterMs.Value);
            SlotBundle bundle = SlotBundle.Open(args[2], token);
            using Mat image = ReadGray8(args[3], out string inputHash, token);
            SlotAcquisition? acquisition = acquisitionPath == null ? null :
                SlotBundle.ReadJson<SlotAcquisition>(SlotBundle.ReadBytes(acquisitionPath, SlotBundle.MaxRecipeBytes, token));
            SlotInspection result = SlotInspection.Inspect(bundle, image, inputHash, acquisition, token);
            token.ThrowIfCancellationRequested();
            Write(result);
            return result.Status == "Measured" ? 0 : HostOutcome.ExitCode(result.Outcome);
        }
        throw new ArgumentException(Usage);
    }

    private static int Teach(string reference, string recipePath, string destination, CancellationToken token, Action<object> write)
    {
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Slot bundle destination already exists; choose a new name.");
        byte[] recipeBytes = SlotBundle.ReadBytes(recipePath, SlotBundle.MaxRecipeBytes, token);
        SlotRecipe recipe = SlotBundle.ReadJson<SlotRecipe>(recipeBytes);
        using Mat image = ReadGray8(reference, out string imageHash, token);
        recipe.Validate(image.Width, image.Height, imageHash);
        using Mat template = new(image, recipe.DatumRoi.ToRect());
        using EdgeBasedTemplateMatchingTool matcher = recipe.CreateMatcher();
        matcher.SetTemplateImage(template);
        EdgeTemplateModelArtifact model = matcher.PrepareLearnedModel(imageHash, token);
        using VisionToolResult locate = matcher.Execute(image, token);
        if (!locate.Success || matcher.results.Count != 1)
        {
            bool missing = locate.ErrorCode is VisionToolErrorCode.MatchingNoResult or VisionToolErrorCode.MatchingAmbiguous;
            HostOutcome outcome = (missing ? HostOutcome.NotMeasured() : HostOutcome.Faulted())
                .WithFailure("TeachDatum", locate.ErrorName, locate.Exception?.GetType().Name, locate.Message);
            write(new { Status = "TeachRejected", RecipeRevision = recipe.Revision, InputSha256 = imageHash, locate.ErrorName, locate.Message, Outcome = outcome, WidthPx = (double?)null });
            return HostOutcome.ExitCode(outcome);
        }
        MatchingResult matched = matcher.results.Single();
        SlotPose pose = SlotPose.From(matched);
        if (!SlotRecipe.PointInFrame(pose.X - recipe.DatumRoi.X, pose.Y - recipe.DatumRoi.Y, template.Width, template.Height) ||
            !double.IsFinite(pose.Angle) || pose.Angle < recipe.MinAngleDegrees || pose.Angle > recipe.MaxAngleDegrees || pose.Scale != 1)
            throw new InvalidDataException("Reference datum matched outside its taught crop or fixed-scale angle domain.");
        var check = new SlotInspection();
        if (check.CheckDatum(recipe, matcher, model, image, matched, token))
            check.MeasureEdges(recipe, image, MatchingCoordinateTransform.FromMatches(matched, matched), token);
        if (!check.WidthPx.HasValue)
        {
            write(new { Status = "TeachRejected", RecipeRevision = recipe.Revision, InputSha256 = imageHash, ReferencePose = pose, SelfCheck = check, check.Outcome, WidthPx = (double?)null });
            return HostOutcome.ExitCode(check.Outcome);
        }
        byte[] modelBytes = EdgeTemplateModelArtifactCodec.Encode(model, token);
        SlotBundle saved = SlotBundle.SaveNew(destination, image.Width, image.Height, imageHash, pose, recipeBytes, modelBytes, token);
        write(new
        {
            Status = "Taught", Bundle = Path.GetFullPath(destination), saved.BundleSha256, saved.Header,
            RecipeRevision = recipe.Revision, SelfCheck = check, Packages = Program.PackageIdentities()
        });
        return 0;
    }

    internal static Mat ReadGray8(string path, out string inputHash, CancellationToken token)
    {
        byte[] bytes = SlotBundle.ReadBytes(path, 64 * 1024 * 1024, token);
        inputHash = SlotBundle.Hash(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        Mat image = Mat.FromStream(stream, ImreadModes.Unchanged);
        try
        {
            if (image.Empty() || image.Type() != MatType.CV_8UC1 ||
                (long)image.Width * image.Height > EdgeTemplateModelArtifactCodec.MaximumPixelCount)
                throw new InvalidDataException("Slot inspection requires a nonempty original CV_8UC1 frame within the pixel limit.");
            token.ThrowIfCancellationRequested();
            return image;
        }
        catch { image.Dispose(); throw; }
    }
}
