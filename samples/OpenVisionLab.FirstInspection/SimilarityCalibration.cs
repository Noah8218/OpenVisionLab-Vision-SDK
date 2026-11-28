#nullable enable
using System;
using System.Text.Json.Serialization;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;

namespace OpenVisionLab.FirstInspection;

// Host-owned calibration identity and pure similarity math. Persistence and acquisition stay with the Host.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SimilarityCalibration(int Version, string CalibrationId, string Revision, string CameraId, string SettingsRevision,
    int Width, int Height, string Unit, double UnitsPerPixel, double RotationDegrees, double PixelOriginX, double PixelOriginY,
    double PhysicalOriginX, double PhysicalOriginY, int PixelXAxisSign, int PixelYAxisSign, string TransformKind = "Similarity")
{
    internal bool TryValidate(out string reason)
    {
        bool valid = Version == 1 && TransformKind == "Similarity" && !string.IsNullOrWhiteSpace(CalibrationId) && !string.IsNullOrWhiteSpace(Revision)
            && !string.IsNullOrWhiteSpace(CameraId) && !string.IsNullOrWhiteSpace(SettingsRevision) && Width > 0 && Height > 0 && (Unit == "mm" || Unit == "µm")
            && double.IsFinite(UnitsPerPixel) && UnitsPerPixel > 0 && double.IsFinite(1 / UnitsPerPixel) && double.IsFinite(RotationDegrees)
            && double.IsFinite(PixelOriginX) && double.IsFinite(PixelOriginY) && double.IsFinite(PhysicalOriginX) && double.IsFinite(PhysicalOriginY)
            && (PixelXAxisSign == 1 || PixelXAxisSign == -1) && (PixelYAxisSign == 1 || PixelYAxisSign == -1);
        reason = valid ? "" : "Calibration must be an identified finite uniform similarity with explicit mm/µm unit and signed axes; affine/projective and nonuniform scales are unsupported.";
        return valid;
    }

    internal Point2d TransformPoint(Point2d pixel)
    {
        if (!TryValidate(out string reason)) throw new ArgumentException(reason);
        // Reuse the SDK's checked similarity mapping; negate its clockwise image angle for physical CCW rotation.
        MatchingCoordinateTransform map = new MatchingCoordinateTransform(new Point2d(PixelXAxisSign * PixelOriginX, PixelYAxisSign * PixelOriginY),
            new Point2d(PhysicalOriginX, PhysicalOriginY), -RotationDegrees, UnitsPerPixel);
        return map.TransformPoint(new Point2d(PixelXAxisSign * pixel.X, PixelYAxisSign * pixel.Y));
    }

    internal double TransformDistance(double pixels)
    {
        if (!TryValidate(out string reason) || !double.IsFinite(pixels) || pixels < 0) throw new ArgumentException(reason.Length == 0 ? "Distance must be finite and nonnegative." : reason);
        double value = pixels * UnitsPerPixel;
        if (!double.IsFinite(value)) throw new OverflowException("Physical distance exceeds finite range.");
        return value;
    }

    internal PhysicalCaliperEvidence Apply(FrameContext context, CaliperMeasurementEvidence? pixels)
    {
        PhysicalCaliperEvidence NotEvaluated(string reason) => new PhysicalCaliperEvidence("NotEvaluated", reason, this, pixels, null, null, null, null);
        if (!TryValidate(out string invalid)) return NotEvaluated(invalid);
        if (context.CalibrationId != CalibrationId || context.CalibrationRevision != Revision || context.CameraId != CameraId || context.SettingsRevision != SettingsRevision
            || context.Width != Width || context.Height != Height || pixels == null || pixels.InputImageSize.Width != Width || pixels.InputImageSize.Height != Height)
            return NotEvaluated("Calibration identity/revision, camera, settings or image size does not match the captured frame.");
        if (!pixels.MeasurementEstablished) return NotEvaluated("Source-pixel geometry was not established.");
        try
        {
            PhysicalLine? line = null; PhysicalCircle? circle = null;
            if (pixels.Line != null)
            {
                CaliperLineGeometry source = pixels.Line;
                Point2d center = TransformPoint(new Point2d(source.CenterX, source.CenterY));
                double angle = Math.IEEERemainder(RotationDegrees, 360) * Math.PI / 180, x = PixelXAxisSign * source.NormalX, y = PixelYAxisSign * source.NormalY;
                double nx = Math.Cos(angle) * x - Math.Sin(angle) * y, ny = Math.Sin(angle) * x + Math.Cos(angle) * y;
                double distance = nx * center.X + ny * center.Y;
                if (!double.IsFinite(distance)) throw new OverflowException("Physical line exceeds finite range.");
                line = new PhysicalLine(center.X, center.Y, nx, ny, distance);
            }
            if (pixels.Circle != null)
            {
                Point2d center = TransformPoint(new Point2d(pixels.Circle.CenterX, pixels.Circle.CenterY));
                circle = new PhysicalCircle(center.X, center.Y, TransformDistance(pixels.Circle.Radius));
            }
            return new PhysicalCaliperEvidence("Evaluated", "Similarity conversion only; physical calibration accuracy and quality acceptance are separate.", this, pixels, line, circle,
                pixels.RmsResidual.HasValue ? TransformDistance(pixels.RmsResidual.Value) : null, pixels.MaxResidual.HasValue ? TransformDistance(pixels.MaxResidual.Value) : null);
        }
        catch (Exception error) when (error is ArgumentException || error is OverflowException) { return NotEvaluated(error.Message); }
    }
}

internal sealed record PhysicalLine(double CenterX, double CenterY, double NormalX, double NormalY, double SignedDistance);
internal sealed record PhysicalCircle(double CenterX, double CenterY, double Radius);
internal sealed record PhysicalCaliperEvidence(string Evaluation, string Reason, SimilarityCalibration? CalibrationSnapshot, CaliperMeasurementEvidence? SourcePixels,
    PhysicalLine? Line, PhysicalCircle? Circle, double? RmsResidual, double? MaxResidual)
{
    public string? Unit => CalibrationSnapshot?.Unit;
    internal static PhysicalCaliperEvidence Missing(CaliperMeasurementEvidence? pixels) => new PhysicalCaliperEvidence("NotEvaluated", "No calibration was explicitly bound to this profile.", null, pixels, null, null, null, null);
}
