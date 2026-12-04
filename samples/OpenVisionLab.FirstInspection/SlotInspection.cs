using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FirstInspection;

internal sealed class SlotInspection
{
    public string Status { get; private set; } = "NotMeasured";
    public HostOutcome Outcome { get; private set; } = HostOutcome.NotMeasured();
    public string Units => "px";
    public string CoordinateFrame => "current-input-image";
    public string? RecipeRevision { get; private init; }
    public string? InputSha256 { get; private init; }
    public string? ReferenceImageSha256 { get; private init; }
    public string? RecipeSha256 { get; private init; }
    public string? ModelSha256 { get; private init; }
    public string? BundleSha256 { get; private init; }
    public SlotPose? ReferencePose { get; private init; }
    public double? MinimumWidthPx { get; private init; }
    public double? MaximumWidthPx { get; private init; }
    public double? MinimumWidthMm { get; private init; }
    public double? MaximumWidthMm { get; private init; }
    public string? DecisionUnit { get; private set; }
    public SlotPhysicalEvidence Physical { get; private set; } = new("NotEvaluated", "NoSourcePixelWidth", null, null, null);
    public double? WidthMm => Physical.WidthMm;
    public SlotPose? Pose { get; private set; }
    public string? MatchingError { get; private set; }
    public Dictionary<string, double>? MatchingEvidence { get; private set; }
    public IReadOnlyList<SlotRegionObservation>? DatumRegions { get; private set; }
    public List<object>? EdgePairs { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public object? SectionConsensus { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public object? WallWitness { get; private set; }
    public SlotPoint? SectionCenter { get; private set; }
    public SlotPoint? SectionDirection { get; private set; }
    public List<object> Edges { get; } = new(2);
    private IReadOnlyList<object>? selectedSectionEdges;
    internal IReadOnlyList<object> OverlayEdges => selectedSectionEdges ?? Edges;
    public string? GeometryStatus { get; private set; }
    public int? RejectedEdge { get; private set; }
    public double? WidthPx { get; private set; }
    public SlotPoint? LeftIntersection { get; private set; }
    public SlotPoint? RightIntersection { get; private set; }

    internal static SlotInspection ForFrame(SlotBundle bundle, Mat image, string inputHash)
    {
        if (image.Width != bundle.Header.Width || image.Height != bundle.Header.Height)
            throw new InvalidDataException("Slot input resolution differs from the taught frame.");
        return new SlotInspection
        {
            RecipeRevision = bundle.Recipe.Revision, InputSha256 = inputHash, ReferenceImageSha256 = bundle.Header.ReferenceImageSha256,
            RecipeSha256 = bundle.Header.RecipeSha256, ModelSha256 = bundle.Header.ModelSha256, BundleSha256 = bundle.BundleSha256,
            ReferencePose = bundle.Header.ReferencePose, MinimumWidthPx = bundle.Recipe.MinimumWidthPx, MaximumWidthPx = bundle.Recipe.MaximumWidthPx,
            MinimumWidthMm = bundle.Recipe.MinimumWidthMm, MaximumWidthMm = bundle.Recipe.MaximumWidthMm
        };
    }

    internal static SlotInspection Inspect(SlotBundle bundle, Mat image, string inputHash, SlotAcquisition? acquisition, CancellationToken token)
    {
        var report = ForFrame(bundle, image, inputHash);
        using EdgeBasedTemplateMatchingTool matcher = bundle.RestoreMatcher(token);
        using VisionToolResult located = matcher.Execute(image, token);
        report.MatchingError = located.ErrorName;
        report.MatchingEvidence = located.Metrics.Where(m => double.IsFinite(m.Value) &&
            (m.Key.StartsWith("UniqueMatch.", StringComparison.Ordinal) || m.Key.StartsWith("PoseMatch.", StringComparison.Ordinal)))
            .ToDictionary(m => m.Key, m => m.Value);
        if (!located.Success || matcher.results.Count != 1)
        {
            bool empty = located.ErrorCode is VisionToolErrorCode.MatchingNoResult or VisionToolErrorCode.MatchingAmbiguous;
            report.Reject("Datum", located.ErrorName, located.Message, !empty, located.Exception);
            return report;
        }
        MatchingResult current = matcher.results.Single();
        if (double.IsFinite(current.Score)) report.MatchingEvidence["SelectedScorePercent"] = current.Score;
        SlotPose reference = bundle.Header.ReferencePose;
        SlotRecipe recipe = bundle.Recipe;
        if (!SlotRecipe.PointInFrame(current.Center.X, current.Center.Y, image.Width, image.Height) ||
            !double.IsFinite(current.Angle) || current.Scale != 1)
        {
            report.Reject("Datum", "InvalidPose", "Matcher returned an invalid fixed-scale pose.");
            return report;
        }
        report.Pose = SlotPose.From(current);
        MatchingCoordinateTransform map = MatchingCoordinateTransform.FromMatches(reference.ToMatch(), current);
        double dx = current.Center.X - reference.X, dy = current.Center.Y - reference.Y;
        if (Math.Sqrt(dx * dx + dy * dy) > recipe.MaxTranslationPx ||
            map.AngleDegrees < recipe.MinAngleDegrees || map.AngleDegrees > recipe.MaxAngleDegrees)
        {
            report.Reject("Datum", "PoseOutsideRange", "Matched motion exceeds the recipe translation or rotation limit.");
            return report;
        }
        if (report.CheckDatum(recipe, matcher, bundle.Model, image, current, token))
            report.MeasureEdges(recipe, image, map, token, acquisition);
        return report;
    }

    internal bool CheckDatum(SlotRecipe recipe, EdgeBasedTemplateMatchingTool matcher, EdgeTemplateModelArtifact model,
        Mat image, MatchingResult pose, CancellationToken token)
    {
        var required = recipe.DatumSupport;
        if (required == null) return true;
        var support = matcher.EvaluateFeatureSupport(image, model, new Point2d(pose.Center.X, pose.Center.Y), pose.Angle, pose.Scale,
            false, cancellationToken: token);
        DatumRegions = required.Regions.Select(region =>
        {
            var rect = region.ToRect();
            var points = support.Points.Where(p => rect.Contains(p.TemplatePoint)).ToArray();
            int observed = points.Count(p => p.Status == EdgeFeatureSupportStatus.Observed &&
                p.AlignedCosine >= required.MinimumAlignedCosine && p.InterpolatedUnitMagnitude >= required.MinimumMagnitude);
            return new SlotRegionObservation(region, points.Length, observed, points.Length >= required.MinimumPointsPerRegion &&
                observed >= points.Length * required.MinimumRegionFraction);
        }).ToArray();
        if (DatumRegions.All(r => r.Accepted)) return true;
        Reject("Datum", "MissingRegionSupport", "At least one independently required datum feature lacked directional support at the proposed pose.");
        return false;
    }

    internal void MeasureEdges(SlotRecipe recipe, Mat image, MatchingCoordinateTransform map, CancellationToken token, SlotAcquisition? acquisition = null)
    {
        var (center, direction) = SlotSection.Transform(map, recipe.Section.X, recipe.Section.Y, recipe.Section.AngleDegrees);
        SectionCenter = SlotPoint.From(center);
        SectionDirection = SlotPoint.From(direction);
        if (!SlotRecipe.PointInFrame(center.X, center.Y, image.Width, image.Height))
        {
            Reject("SectionWidth", "SectionOutsideFrame", "The taught section center moved outside the input frame.");
            return;
        }
        CaliperSectionWidth? measurement;
        if (recipe.EdgePairSearch != null)
        {
            measurement = FindEdgePair(recipe, image, map, center, direction, token);
            if (measurement == null) return;
        }
        else
        {
            var left = MeasureEdge("Left", recipe.Left, image, map, token);
            if (Status == "Faulted") return;
            var right = MeasureEdge("Right", recipe.Right, image, map, token);
            if (Outcome.FailureStage != null || left == null || right == null) return;
            measurement = CaliperSectionWidth.Measure(left, right, center, direction, recipe.MaxNonparallelDegrees);
        }
        GeometryStatus = measurement.Status.ToString();
        RejectedEdge = measurement.RejectedEdge;
        if (!measurement.IsMeasured)
        {
            Reject("SectionWidth", GeometryStatus, "The two observed edges do not establish a supported section width.");
            return;
        }
        WidthPx = measurement.WidthPx;
        LeftIntersection = SlotPoint.From(measurement.FirstIntersection!.Value);
        RightIntersection = SlotPoint.From(measurement.SecondIntersection!.Value);
        Physical = SlotPhysicalEvidence.Evaluate(recipe.Calibration, acquisition, InputSha256, image.Width, image.Height, WidthPx!.Value);
        DecisionUnit = recipe.MinimumWidthMm.HasValue ? "mm" : recipe.MinimumWidthPx.HasValue ? "px" : null;
        if (DecisionUnit == null || (DecisionUnit == "mm" && !WidthMm.HasValue))
        {
            Outcome = HostOutcome.Frame("Completed", true, "NotEvaluated");
            Status = DecisionUnit == null ? "Measured" : "MeasuredNotEvaluated";
            return;
        }
        bool accepted = DecisionUnit == "mm"
            ? WidthMm!.Value >= recipe.MinimumWidthMm!.Value && WidthMm.Value <= recipe.MaximumWidthMm!.Value
            : WidthPx.Value >= recipe.MinimumWidthPx!.Value && WidthPx.Value <= recipe.MaximumWidthPx!.Value;
        Outcome = HostOutcome.Completed(true, accepted);
        Status = accepted ? "MeasuredPass" : "MeasuredFail";
    }

    private CaliperSectionWidth? FindEdgePair(SlotRecipe recipe, Mat image, MatchingCoordinateTransform map,
        Point2d center, Point2d direction, CancellationToken token)
    {
        var policy = recipe.EdgePairSearch!;
        var full = MeasurePairs(recipe, image, map, center, direction, token, null);
        if (Status == "Faulted") return null;
        if (policy.WallWitness is { } witness) return FindWitnessedPair(witness, map, token, full);
        if (full.Count == 0)
        {
            Reject("SectionWidth", "NoSupportedEdgePair", "No pair of observed edges met the section and local-support limits.");
            return null;
        }
        if (Equivalent(full, policy.EquivalentIntersectionPx)) return full[0].Width;
        if (policy.CommonSectionStations is int count)
        {
            var selected = RefitSharedBand(recipe, image, map, center, direction, token, full, count);
            if (Status == "Faulted") return null;
            if (selected != null)
            {
                selectedSectionEdges = new[] { selected.Left.Snapshot, selected.Right.Snapshot };
                return selected.Width;
            }
        }
        Reject("SectionWidth", "AmbiguousEdgePairs", "Multiple locally supported edge pairs meet the geometric limits.");
        return null;
    }

    private CaliperSectionWidth? FindWitnessedPair(SlotWallWitness witness, MatchingCoordinateTransform map, CancellationToken token, List<EdgePair> full)
    {
        Dictionary<EdgeTrial, SlotWallWitnessTrial> Evaluate(IEnumerable<EdgeTrial> trials, IEnumerable<SlotWallWitnessProbe> probes) =>
            trials.Distinct().ToDictionary(trial => trial,
                trial => SlotWallWitnessTrial.Evaluate(trial.Selection.ToString(), trial.Fit, probes, witness, map, token));
        var left = Evaluate(full.Select(p => p.Left), witness.Stations.Select(s => s.Left));
        var right = Evaluate(full.Select(p => p.Right), witness.Stations.Select(s => s.Right));
        var supported = full.Where(p => left[p.Left].Supported && right[p.Right].Supported).ToList();
        var distinct = new List<EdgePair>();
        foreach (var pair in supported)
            if (!distinct.Any(other => SameRetainedObservations(pair.Left.Fit, other.Left.Fit) &&
                                      SameRetainedObservations(pair.Right.Fit, other.Right.Fit)))
                distinct.Add(pair);

        EdgePair? selected = distinct.Count == 1 ? distinct[0] : null;
        string reason = selected != null ? "SelectedWallWitnessPair" : full.Count == 0 ? "NoSupportedEdgePair" :
            supported.Count == 0 ? "InsufficientWallWitnessSupport" : "AmbiguousWallWitnessPairs";
        WallWitness = new { Reason = reason, CandidatePairs = full.Count, SupportedPairs = supported.Count,
            DistinctSupportedPairs = distinct.Count, UsedSharedBand = false,
            LeftSelection = selected?.Left.Selection.ToString(), RightSelection = selected?.Right.Selection.ToString(),
            LeftCandidates = left.Values.ToArray(), RightCandidates = right.Values.ToArray() };
        if (selected != null)
        {
            selectedSectionEdges = new[] { selected.Left.Snapshot, selected.Right.Snapshot };
            return selected.Width;
        }
        string message = full.Count == 0 ? "No pair of observed edges met the section and local-support limits." : supported.Count == 0 ?
            "No measured edge pair agrees with both taught wall witnesses at every bound station." :
            "Multiple distinct edge pairs agree with both taught wall witnesses.";
        Reject("SectionWidth", reason, message);
        return null;
    }

    private EdgePair? RefitSharedBand(SlotRecipe recipe, Mat image, MatchingCoordinateTransform map,
        Point2d center, Point2d direction, CancellationToken token, List<EdgePair> full, int count)
    {
        // Every admitted full fit must retain exactly the same observations
        // throughout the smaller band before a local refit is meaningful.
        var first = SharedBand(full.Select(p => p.Left.Fit), count);
        var second = SharedBand(full.Select(p => p.Right.Fit), count);
        if (first == null || second == null)
        {
            SectionConsensus = new { StationsPerEdge = count, FullMeasuredPairs = full.Count, Reason = "IncompleteOrDifferentLocalObservations" };
            return null;
        }
        var local = new SlotInspection();
        var narrowed = local.MeasurePairs(recipe, image, map, center, direction, token, count);
        if (local.Status == "Faulted") { Status = local.Status; Outcome = local.Outcome; return null; }
        var localFirst = SharedBand(narrowed.Select(p => p.Left.Fit), count);
        var localSecond = SharedBand(narrowed.Select(p => p.Right.Fit), count);
        bool agrees = localFirst != null && localSecond != null &&
            SameObservations(first, localFirst) && SameObservations(second, localSecond) &&
            Equivalent(narrowed, recipe.EdgePairSearch!.EquivalentIntersectionPx);
        var selected = agrees ? narrowed[0] : null;
        SectionConsensus = new { StationsPerEdge = count, FullMeasuredPairs = full.Count, LocalMeasuredPairs = narrowed.Count,
            Reason = agrees ? "SharedObservationsRefit" : "LocalFitNotCorroborated",
            LeftSelection = selected?.Left.Selection.ToString(), RightSelection = selected?.Right.Selection.ToString(), local.Edges, local.EdgePairs };
        return selected;
    }

    private sealed record EdgeTrial(CaliperSelection Selection, CaliperMeasurementEvidence Fit, object Snapshot);
    private sealed record EdgePair(EdgeTrial Left, EdgeTrial Right, CaliperSectionWidth Width);

    private static bool SameRetainedObservations(CaliperMeasurementEvidence a, CaliperMeasurementEvidence b) =>
        ReferenceEquals(a, b) || (a.UsedPointIds.SequenceEqual(b.UsedPointIds) && a.UsedPointIds.All(id =>
            a.Stations[id].EdgePoint is Point2d first && b.Stations[id].EdgePoint is Point2d second && first.X == second.X && first.Y == second.Y));

    private static bool Equivalent(List<EdgePair> measured, double tolerance)
    {
        for (int i = 0; i < measured.Count; i++)
        for (int j = 0; j < i; j++)
            if (measured[i].Width.FirstIntersection!.Value.DistanceTo(measured[j].Width.FirstIntersection!.Value) > tolerance ||
                measured[i].Width.SecondIntersection!.Value.DistanceTo(measured[j].Width.SecondIntersection!.Value) > tolerance) return false;
        return measured.Count != 0;
    }

    private static bool SameObservations(Point2d[] a, Point2d[] b)
    {
        // Coordinates from the same sampler and the same station are reproducible. A tolerance
        // here would merge two observed walls precisely where the recipe requires agreement.
        return a.Length == b.Length && a.Zip(b).All(p => p.First.X == p.Second.X && p.First.Y == p.Second.Y);
    }

    private static Point2d[]? SharedBand(IEnumerable<CaliperMeasurementEvidence> fits, int count)
    {
        Point2d[]? shared = null;
        foreach (var fit in fits.Distinct())
        {
            int start = (fit.Stations.Count - count) / 2;
            var retained = fit.UsedPointIds.ToHashSet();
            var points = new Point2d[count];
            for (int i = 0; i < count; i++)
            {
                var station = fit.Stations[start + i];
                if (!retained.Contains(station.StationId) || station.EdgePoint is not Point2d point) return null;
                points[i] = point;
            }
            if (shared != null && !SameObservations(shared, points)) return null;
            shared = points;
        }
        return shared;
    }

    private List<EdgePair> MeasurePairs(SlotRecipe recipe, Mat image, MatchingCoordinateTransform map,
        Point2d center, Point2d direction, CancellationToken token, int? stationCount)
    {
        var policy = recipe.EdgePairSearch!;
        bool captureProfiles = policy.WallWitness != null && !stationCount.HasValue;
        var selections = new[] { CaliperSelection.Strongest, CaliperSelection.First, CaliperSelection.Last };
        List<EdgeTrial> Observe(string side, SlotEdge edge)
        {
            var found = new List<EdgeTrial>();
            foreach (var selection in selections)
            {
                var probe = new SlotInspection();
                var fit = probe.MeasureEdge(side, edge, image, map, token, selection, stationCount, captureProfiles);
                Edges.AddRange(probe.Edges);
                if (probe.Status == "Faulted") { Outcome = probe.Outcome; Status = probe.Status; break; }
                if (probe.Outcome.FailureStage == null && fit != null) found.Add(new(selection, fit, probe.Edges[0]));
            }
            return found;
        }
        var left = Observe("Left", recipe.Left);
        if (Status == "Faulted") return new();
        var right = Observe("Right", recipe.Right);
        if (Status == "Faulted") return new();
        EdgePairs = new List<object>();
        var measured = new List<EdgePair>();
        foreach (var a in left)
        foreach (var b in right)
        {
            var result = CaliperSectionWidth.Measure(a.Fit, b.Fit, center, direction, recipe.MaxNonparallelDegrees, policy.MaximumLocalSupportPx);
            EdgePairs.Add(new { LeftSelection = a.Selection.ToString(), RightSelection = b.Selection.ToString(), Reason = result.Status.ToString(),
                result.WidthPx, result.FirstSupportDistancePx, result.SecondSupportDistancePx });
            if (result.IsMeasured) measured.Add(new(a, b, result));
        }
        return measured;
    }

    private CaliperMeasurementEvidence? MeasureEdge(string side, SlotEdge taught, Mat image, MatchingCoordinateTransform map, CancellationToken token,
        CaliperSelection selection = CaliperSelection.Strongest, int? stationCount = null, bool captureProfiles = false)
    {
        token.ThrowIfCancellationRequested();
        RotatedCaliperToolProperty settings = taught.MappedSettings(map);
        settings.Selection = selection;
        if (stationCount.HasValue) settings.StationCount = stationCount.Value;
        using var tool = new RotatedCaliperTool { CaptureStationProfiles = captureProfiles };
        tool.SetProperty(settings);
        using VisionToolResult run = tool.Execute(image, token);
        CaliperMeasurementEvidence? evidence = run.CaliperMeasurement;
        Edges.Add(new
        {
            Side = side, Selection = selection.ToString(), settings.CenterX, settings.CenterY, TangentAngleDegrees = settings.AngleDegrees,
            Polarity = settings.Polarity.ToString(), settings.ScanLength, run.Success, run.ErrorName, run.Message,
            QualityReason = evidence?.Reason,
            QualityLimits = new { settings.MinimumPointCount, settings.MaximumRmsResidual, settings.MaximumResidual },
            Acceptance = evidence?.Acceptance.ToString(), Line = evidence?.Line, UsedPointIds = evidence?.UsedPointIds,
            ExcludedPointIds = evidence?.ExcludedPointIds, RmsResidual = evidence?.RmsResidual, MaxResidual = evidence?.MaxResidual,
            Stations = evidence?.Stations.Select(s => new
            {
                s.StationId, Center = SlotPoint.From(s.StationCenter), Normal = SlotPoint.From(s.ScanNormal),
                Status = s.Status.ToString(), s.ValidSamples, s.ExpectedSamples, s.ValidProfileBins, s.Contrast,
                Point = s.EdgePoint.HasValue ? SlotPoint.From(s.EdgePoint.Value) : null
            }).ToArray()
        });
        if (!run.Success || evidence == null)
        {
            bool ordinary = run.ErrorCode is VisionToolErrorCode.CaliperNoEdge or VisionToolErrorCode.CaliperGeometryDegenerate;
            if (!ordinary || Outcome.FailureStage == null) Reject(side, run.ErrorName, run.Message, !ordinary, run.Exception);
            return null;
        }
        if (Outcome.FailureStage == null && evidence.Stations.Any(station => station.ValidSamples != station.ExpectedSamples))
            Reject(side, "IncompleteScanFootprint", "Part of the declared edge scan fell outside the input frame.");
        return evidence;
    }

    private void Reject(string stage, string code, string message, bool faulted = false, Exception? exception = null)
    {
        Status = faulted ? "Faulted" : "NotMeasured";
        Outcome = (faulted ? HostOutcome.Faulted() : HostOutcome.NotMeasured()).WithFailure(stage, code, exception?.GetType().Name, message);
    }
}

internal sealed record SlotRegionObservation(SlotRect Region, int ModelPoints, int SupportedPoints, bool Accepted);
