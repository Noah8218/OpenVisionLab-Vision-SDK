using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FirstInspection;

// The recipe is expressed in original reference-image pixels. Matching changes position and angle only.
internal sealed class SlotRecipe
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public required int Version { get; init; }
    public required string Revision { get; init; }
    public required SlotRect DatumRoi { get; init; }
    public SlotRect? SearchRoi { get; init; }
    public int MinAngleDegrees { get; init; } = -10;
    public int MaxAngleDegrees { get; init; } = 10;
    public double AngleStepDegrees { get; init; } = 2;
    public double MinimumScore { get; init; } = 0.75;
    public SlotDatumSupport? DatumSupport { get; init; }
    public double MaxTranslationPx { get; init; } = 32;
    public required SlotSection Section { get; init; }
    public required SlotEdge Left { get; init; }
    public required SlotEdge Right { get; init; }
    public double MaxNonparallelDegrees { get; init; } = 3;
    public SlotEdgePairSearch? EdgePairSearch { get; init; }
    public double? MinimumWidthPx { get; init; }
    public double? MaximumWidthPx { get; init; }
    public SlotCalibration? Calibration { get; init; }
    public double? MinimumWidthMm { get; init; }
    public double? MaximumWidthMm { get; init; }

    internal void Validate(int width, int height, string referenceImageSha256)
    {
        if (Version != 1 || string.IsNullOrWhiteSpace(Revision) || Revision.Length > 256)
            throw new InvalidDataException("Slot recipe requires Version 1 and a nonempty Revision of at most 256 characters.");
        if (width < 1 || height < 1 || (long)width * height > EdgeTemplateModelArtifactCodec.MaximumPixelCount)
            throw new InvalidDataException("Slot reference frame size is invalid.");
        if (DatumRoi == null || !DatumRoi.Inside(width, height) || (SearchRoi != null &&
            (!SearchRoi.Inside(width, height) || !SearchRoi.ToRect().Contains(DatumRoi.ToRect()))))
            throw new InvalidDataException("The taught crop and search ROI must be in-frame, and the search ROI must contain the taught crop.");
        if (MinAngleDegrees < -180 || MinAngleDegrees > 0 || MaxAngleDegrees < 0 || MaxAngleDegrees > 180 ||
            !double.IsFinite(AngleStepDegrees) || Math.Round(AngleStepDegrees, 6) <= 0 ||
            Math.Floor(MaxAngleDegrees / AngleStepDegrees) - Math.Ceiling(MinAngleDegrees / AngleStepDegrees) + 1 > 10000 ||
            !double.IsFinite(MinimumScore) || MinimumScore <= 0 || MinimumScore > 1 ||
            !double.IsFinite(MaxTranslationPx) || MaxTranslationPx < 0)
            throw new InvalidDataException("Invalid fixed-scale matching angle range, step, minimum score or maximum translation.");
        if (Section == null || !PointInFrame(Section.X, Section.Y, width, height) || !double.IsFinite(Section.AngleDegrees) ||
            !double.IsFinite(MaxNonparallelDegrees) || MaxNonparallelDegrees < 0 || MaxNonparallelDegrees > 90 ||
            Left == null || Right == null)
            throw new InvalidDataException("Slot recipe requires two edges and a finite in-frame section with a parallelism limit in [0,90] degrees.");
        Left.Validate("Left", width, height);
        Right.Validate("Right", width, height);
        DatumSupport?.Validate(DatumRoi);
        if (EdgePairSearch != null && (!double.IsFinite(EdgePairSearch.MaximumLocalSupportPx) || EdgePairSearch.MaximumLocalSupportPx < 0 ||
            !double.IsFinite(EdgePairSearch.EquivalentIntersectionPx) || EdgePairSearch.EquivalentIntersectionPx < 0))
            throw new InvalidDataException("Edge-pair search requires finite nonnegative local support and intersection equivalence limits.");
        if (EdgePairSearch?.CommonSectionStations is int count &&
            (count < Math.Max(3, Math.Max(Left.MinimumPointCount, Right.MinimumPointCount)) ||
             count >= Math.Min(Left.StationCount, Right.StationCount) ||
             (Left.StationCount - count) % 2 != 0 || (Right.StationCount - count) % 2 != 0))
            throw new InvalidDataException("CommonSectionStations must retain a concentric smaller band of existing stations on both edges and meet both quality minima.");
        EdgePairSearch?.WallWitness?.Validate(this, width, height, referenceImageSha256);
        if (!ValidLimits(MinimumWidthPx, MaximumWidthPx) || !ValidLimits(MinimumWidthMm, MaximumWidthMm) ||
            MinimumWidthPx.HasValue && MinimumWidthMm.HasValue)
            throw new InvalidDataException("Specify one pair of finite ordered width limits, in pixels or millimeters, or omit both pairs.");
        if (Calibration != null && (Calibration.Transform == null || !Calibration.Transform.TryValidate(out _)))
            throw new InvalidDataException("Declared calibration requires a valid identified finite mm or µm similarity transform.");
    }

    private static bool ValidLimits(double? minimum, double? maximum) => minimum.HasValue == maximum.HasValue &&
        (!minimum.HasValue || (double.IsFinite(minimum.Value) && double.IsFinite(maximum!.Value) &&
                               minimum.Value >= 0 && minimum.Value <= maximum.Value));

    internal static bool PointInFrame(double x, double y, int width, int height) => x >= 0 && x < width && y >= 0 && y < height;

    internal EdgeBasedTemplateMatchingTool CreateMatcher()
    {
        var tool = new EdgeBasedTemplateMatchingTool { UsePoseUniquenessValidation = true, UsePoseRefinement = true };
        tool.SetProperty(new EdgeBasedTemplateMatchingToolProperty
        {
            SCORE_MIN = MinimumScore, NUM_MATCH = 1, USE_UNIQUE_MATCH_VALIDATION = true,
            USE_FIND_ANGLE = MinAngleDegrees != 0 || MaxAngleDegrees != 0,
            FIND_ANGLE_MIN = MinAngleDegrees, FIND_ANGLE_MAX = MaxAngleDegrees, FIND_ANGLE = AngleStepDegrees,
            USE_FIND_SCALE = false, USE_ROI = SearchRoi != null, CvROI = SearchRoi?.ToRect() ?? new Rect(),
            CONTOUR_RETRIEVAL_MODE = DatumSupport == null ? RetrievalModes.External : RetrievalModes.List,
            USE_POSITION_REFINE = true, USE_SUBPIXEL_REFINE = true, MAX_TEMPLATE_POINTS = 400, USE_DRAW_IMAGE = false
        });
        return tool;
    }
}

/// <summary>CommonSectionStations optionally refits an ambiguous broad pair when every accepted
/// hypothesis retained identical inner observations and the local refit confirms both walls there.</summary>
internal sealed record SlotEdgePairSearch([property: JsonRequired] double MaximumLocalSupportPx,
    [property: JsonRequired] double EquivalentIntersectionPx,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CommonSectionStations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SlotWallWitness? WallWitness = null);

/// <summary>Material and void probes on named caliper stations in the original taught image.</summary>
internal sealed record SlotWallWitness([property: JsonRequired] string ReferenceImageSha256,
    [property: JsonRequired] bool MaterialIsBrighter, [property: JsonRequired] double MinimumSideContrast,
    [property: JsonRequired] SlotWallWitnessStation[] Stations)
{
    internal const double CoordinateTolerancePx = 1e-5;

    internal void Validate(SlotRecipe recipe, int width, int height, string referenceImageSha256)
    {
        if (!string.Equals(ReferenceImageSha256, referenceImageSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("WallWitness must name the SHA-256 of the original taught reference image.");
        if (!(MinimumSideContrast > 0 && MinimumSideContrast <= 255) || Stations == null || Stations.Length < 2 ||
            Stations.Length > Math.Min(recipe.Left.StationCount, recipe.Right.StationCount))
            throw new InvalidDataException("WallWitness requires at least two paired stations and a side contrast in (0,255].");

        var section = new Point2d(recipe.Section.X, recipe.Section.Y);
        Point2d across = UnitDirection(recipe.Section.AngleDegrees);
        var along = new Point2d(-across.Y, across.X);
        var leftIds = new HashSet<int>();
        var rightIds = new HashSet<int>();
        bool beforeSection = false, afterSection = false;
        foreach (var station in Stations)
        {
            if (station?.Left == null || station.Right == null || !leftIds.Add(station.Left.StationId) || !rightIds.Add(station.Right.StationId))
                throw new InvalidDataException("WallWitness must bind each left and right station at most once in a complete pair.");
            var (leftMaterial, leftVoid) = ValidateProbe(station.Left, recipe.Left, width, height);
            var (rightMaterial, rightVoid) = ValidateProbe(station.Right, recipe.Right, width, height);
            double longitudinal = Dot(leftMaterial - section, along);
            if (Math.Abs(Dot(leftVoid - leftMaterial, along)) > CoordinateTolerancePx ||
                Math.Abs(Dot(rightMaterial - leftMaterial, along)) > CoordinateTolerancePx ||
                Math.Abs(Dot(rightVoid - leftMaterial, along)) > CoordinateTolerancePx ||
                Dot(leftVoid - leftMaterial, across) <= 0 || Dot(rightVoid - leftVoid, across) <= 0 ||
                Dot(rightMaterial - rightVoid, across) <= 0)
                throw new InvalidDataException("WallWitness requires opposed material-to-void probes on one shared station across the section direction.");
            beforeSection |= longitudinal < -CoordinateTolerancePx;
            afterSection |= longitudinal > CoordinateTolerancePx;
        }
        if (!beforeSection || !afterSection)
            throw new InvalidDataException("WallWitness stations must bracket the taught section longitudinally.");
    }

    private (Point2d Material, Point2d Void) ValidateProbe(SlotWallWitnessProbe probe, SlotEdge edge, int width, int height)
    {
        if (probe.StationId < 0 || probe.StationId >= edge.StationCount || probe.Material == null || probe.Void == null ||
            !SlotRecipe.PointInFrame(probe.Material.X, probe.Material.Y, width, height) ||
            !SlotRecipe.PointInFrame(probe.Void.X, probe.Void.Y, width, height))
            throw new InvalidDataException("WallWitness has an invalid station ID or an out-of-frame probe.");
        Point2d tangent = UnitDirection(edge.TangentAngleDegrees);
        var normal = new Point2d(-tangent.Y, tangent.X);
        double offset = (probe.StationId - (edge.StationCount - 1) / 2.0) * edge.StationPitch;
        var center = new Point2d(edge.X + offset * tangent.X, edge.Y + offset * tangent.Y);
        Point2d material = probe.Material.ToPoint(), opening = probe.Void.ToPoint();
        double m = Dot(material - center, normal), v = Dot(opening - center, normal);
        if (Math.Abs(Dot(material - center, tangent)) > CoordinateTolerancePx ||
            Math.Abs(Dot(opening - center, tangent)) > CoordinateTolerancePx ||
            Math.Max(Math.Abs(m), Math.Abs(v)) > edge.ScanLength / 2 + CoordinateTolerancePx || m == v ||
            ((v > m) != MaterialIsBrighter) != (edge.Polarity == "Rising"))
            throw new InvalidDataException("WallWitness probes must lie on the declared signed scan with matching polarity.");
        return (material, opening);
    }

    internal static double Dot(Point2d a, Point2d b) => a.X * b.X + a.Y * b.Y;

    private static Point2d UnitDirection(double angle)
    {
        double radians = Math.IEEERemainder(angle, 360) * Math.PI / 180;
        return new Point2d(Math.Cos(radians), Math.Sin(radians));
    }
}

internal sealed record SlotWallWitnessStation([property: JsonRequired] SlotWallWitnessProbe Left, [property: JsonRequired] SlotWallWitnessProbe Right);
internal sealed record SlotWallWitnessProbe([property: JsonRequired] int StationId,
    [property: JsonRequired] SlotWallWitnessPoint Material, [property: JsonRequired] SlotWallWitnessPoint Void);
internal sealed record SlotWallWitnessPoint([property: JsonRequired] double X, [property: JsonRequired] double Y)
{
    internal Point2d ToPoint() => new(X, Y);
}

internal sealed record SlotDatumSupport([property: JsonRequired] SlotRect[] Regions, [property: JsonRequired] int MinimumPointsPerRegion,
    [property: JsonRequired] double MinimumAlignedCosine, [property: JsonRequired] double MinimumMagnitude,
    [property: JsonRequired] double MinimumRegionFraction)
{
    internal void Validate(SlotRect crop)
    {
        if (Regions == null || Regions.Length is < 2 or > 16 || MinimumPointsPerRegion < 1 ||
            !double.IsFinite(MinimumAlignedCosine) || MinimumAlignedCosine < -1 || MinimumAlignedCosine > 1 ||
            !double.IsFinite(MinimumMagnitude) || MinimumMagnitude < 0 || MinimumMagnitude > 1 ||
            !double.IsFinite(MinimumRegionFraction) || MinimumRegionFraction <= 0 || MinimumRegionFraction > 1)
            throw new InvalidDataException("Invalid datum support regions or thresholds.");
        for (int i = 0; i < Regions.Length; i++)
        {
            var a = Regions[i];
            if (a == null || !a.Inside(crop.Width, crop.Height))
                throw new InvalidDataException("Datum support regions use template-local pixel coordinates.");
            for (int j = 0; j < i; j++)
            {
                var b = Regions[j];
                if (a.X < b.X+b.Width && b.X < a.X+a.Width && a.Y < b.Y+b.Height && b.Y < a.Y+a.Height)
                    throw new InvalidDataException("Independently required datum regions must be disjoint.");
            }
        }
    }
}

internal sealed record SlotRect([property: JsonRequired] int X, [property: JsonRequired] int Y,
    [property: JsonRequired] int Width, [property: JsonRequired] int Height)
{
    internal Rect ToRect() => new(X, Y, Width, Height);
    internal bool Inside(int width, int height) => X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
        (long)X + Width <= width && (long)Y + Height <= height;
}

internal sealed record SlotPoint(double X, double Y)
{
    internal static SlotPoint From(Point2d p) => new(p.X, p.Y);
}

internal sealed record SlotSection([property: JsonRequired] double X, [property: JsonRequired] double Y,
    [property: JsonRequired] double AngleDegrees)
{
    internal static (Point2d Center, Point2d Direction) Transform(MatchingCoordinateTransform map, double x, double y, double angle)
    {
        double radians = Math.IEEERemainder(angle, 360) * Math.PI / 180;
        Point2d center = map.TransformPoint(new Point2d(x, y));
        Point2d second = map.TransformPoint(new Point2d(x + Math.Cos(radians), y + Math.Sin(radians)));
        return (center, new Point2d(second.X - center.X, second.Y - center.Y));
    }
}

internal sealed class SlotEdge
{
    public required double X { get; init; }
    public required double Y { get; init; }
    public required double TangentAngleDegrees { get; init; }
    public required string Polarity { get; init; }
    public int StationCount { get; init; } = 9;
    public double StationPitch { get; init; } = 2;
    public double ScanLength { get; init; } = 14;
    public int ScanSampleCount { get; init; } = 15;
    public double TangentWidth { get; init; } = 2;
    public int TangentSampleCount { get; init; } = 3;
    public double MinimumContrast { get; init; } = 3;
    public int MinimumPointCount { get; init; } = 7;
    public double MaximumRmsResidual { get; init; } = 0.5;
    public double MaximumResidual { get; init; } = 1;

    internal void Validate(string side, int width, int height)
    {
        if (!SlotRecipe.PointInFrame(X, Y, width, height) || !double.IsFinite(TangentAngleDegrees) ||
            Polarity is not ("Rising" or "Falling") || StationCount is < 2 or > 10000 ||
            ScanSampleCount is < 5 or > 4096 || TangentSampleCount is < 1 or > 1024 ||
            (long)StationCount * ScanSampleCount * TangentSampleCount > 4000000 ||
            !double.IsFinite(StationPitch) || StationPitch <= 0 || !double.IsFinite(ScanLength) || ScanLength <= 0 ||
            !double.IsFinite(TangentWidth) || TangentWidth < 0 || !double.IsFinite(StationPitch * StationCount + ScanLength + TangentWidth) ||
            !double.IsFinite(MinimumContrast) || MinimumContrast <= 0 || MinimumPointCount < 2 || MinimumPointCount > StationCount ||
            !double.IsFinite(MaximumRmsResidual) || MaximumRmsResidual < 0 || !double.IsFinite(MaximumResidual) || MaximumResidual < 0)
            throw new InvalidDataException(side + " edge has invalid reference coordinates, signed polarity, sampling or quality limits.");
    }

    internal RotatedCaliperToolProperty MappedSettings(MatchingCoordinateTransform map)
    {
        var (center, tangent) = SlotSection.Transform(map, X, Y, TangentAngleDegrees);
        return new RotatedCaliperToolProperty
        {
            Shape = CaliperShape.Line, CenterX = center.X, CenterY = center.Y,
            AngleDegrees = Math.Atan2(tangent.Y, tangent.X) * 180 / Math.PI,
            Polarity = Polarity == "Rising" ? CaliperPolarity.Rising : CaliperPolarity.Falling,
            Selection = CaliperSelection.Strongest, StationCount = StationCount, StationPitch = StationPitch,
            ScanLength = ScanLength, ScanSampleCount = ScanSampleCount, TangentWidth = TangentWidth,
            TangentSampleCount = TangentSampleCount, MinimumContrast = MinimumContrast,
            QualityGateEnabled = true, MinimumPointCount = MinimumPointCount,
            MaximumRmsResidual = MaximumRmsResidual, MaximumResidual = MaximumResidual
        };
    }
}

internal sealed record SlotCalibration([property: JsonRequired] bool Approved, string ApprovalId, string ApprovedBy,
    string ValidFromUtc, string ValidUntilUtc, SimilarityCalibration Transform);
internal sealed record SlotAcquisition(int Version, string AcquisitionId, string InputSha256, string CameraId,
    string SettingsRevision, string CalibrationId, string CalibrationRevision, string CapturedAtUtc, int Width, int Height);

internal sealed record SlotPhysicalEvidence(string Status, string Reason, double? WidthMm, SlotCalibration? Calibration, SlotAcquisition? Acquisition)
{
    public string Authority => "Host-supplied approval and acquisition records";
    private static readonly string[] UtcFormats =
    {
        "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"
    };

    private static bool TryUtc(string? value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return value != null && (value.EndsWith('Z') || value.EndsWith("+00:00", StringComparison.Ordinal)) &&
            DateTimeOffset.TryParseExact(value, UtcFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);
    }

    internal static SlotPhysicalEvidence Evaluate(SlotCalibration? approval, SlotAcquisition? acquisition, string? inputHash,
        int width, int height, double widthPx)
    {
        SlotPhysicalEvidence Missing(string reason) => new("NotEvaluated", reason, null, approval, acquisition);
        if (approval == null) return Missing("NoCalibration");
        if (!approval.Approved || string.IsNullOrWhiteSpace(approval.ApprovalId) || string.IsNullOrWhiteSpace(approval.ApprovedBy))
            return Missing("MissingApproval");
        if (acquisition == null) return Missing("NoAcquisitionRecord");
        if (acquisition.Version != 1 || string.IsNullOrWhiteSpace(acquisition.AcquisitionId) ||
            !string.Equals(acquisition.InputSha256, inputHash, StringComparison.OrdinalIgnoreCase))
            return Missing("AcquisitionIdentityMismatch");
        SimilarityCalibration transform = approval.Transform;
        if (acquisition.CameraId != transform.CameraId || acquisition.SettingsRevision != transform.SettingsRevision ||
            acquisition.CalibrationId != transform.CalibrationId || acquisition.CalibrationRevision != transform.Revision ||
            acquisition.Width != width || acquisition.Height != height || transform.Width != width || transform.Height != height)
            return Missing("CaptureCalibrationMismatch");
        if (!TryUtc(approval.ValidFromUtc, out var from) || !TryUtc(approval.ValidUntilUtc, out var until) ||
            from >= until || !TryUtc(acquisition.CapturedAtUtc, out var captured))
            return Missing("InvalidValidityIntervalOrCaptureTime");
        if (captured < from || captured >= until) return Missing("CalibrationOutsideValidityAtCapture");
        try
        {
            double distance = transform.TransformDistance(widthPx);
            double mm = transform.Unit == "mm" ? distance : distance / 1000;
            return mm > 0 && double.IsFinite(mm) ? new("Evaluated", "IdentitiesAndApprovalMatchAtCapture", mm, approval, acquisition)
                : Missing("PhysicalDistanceOutOfRange");
        }
        catch (OverflowException) { return Missing("PhysicalDistanceOutOfRange"); }
    }
}
