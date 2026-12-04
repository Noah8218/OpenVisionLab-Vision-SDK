using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using System;

namespace OpenVisionLab.Vision2D.Result
{
    public enum CaliperPairGeometryStatus
    {
        Measured, MissingFit, ShapeMismatch, QualityNotEvaluated, QualityRejected, ImageSizeMismatch,
        IllConditionedLines, OutsideLineSupport, InvalidRadiusOrder, InnerCircleNotContained, NonFiniteGeometry
    }

    /// <summary>Geometry from two quality-accepted caliper observations in input-image pixels.</summary>
    /// <remarks>The caller supplies observations from the same frame and coordinate space. Equal image dimensions
    /// alone cannot establish frame identity. Each method populates only its own measured quantity.</remarks>
    public sealed class CaliperPairGeometry
    {
        private CaliperPairGeometry(CaliperPairGeometryStatus status, int? rejectedInput = null, Point2d? intersection = null,
            double? angleDegrees = null, double? eccentricityPx = null, double? minimumWallThicknessPx = null)
        {
            Status = status;
            RejectedInput = rejectedInput;
            Intersection = intersection;
            AngleDegrees = angleDegrees;
            EccentricityPx = eccentricityPx;
            MinimumWallThicknessPx = minimumWallThicknessPx;
        }

        public CaliperPairGeometryStatus Status { get; }
        public bool IsMeasured => Status == CaliperPairGeometryStatus.Measured;
        /// <summary>One or two for an invalid input or unsupported line extent, or null for a pair condition.</summary>
        public int? RejectedInput { get; }
        public Point2d? Intersection { get; }
        public double? AngleDegrees { get; }
        public double? EccentricityPx { get; }
        public double? MinimumWallThicknessPx { get; }

        /// <summary>Intersects two fitted lines inside both ranges supported by retained station observations.</summary>
        /// <remarks>An absolute sine of the angle at or below 1e-8 is numerically ill-conditioned.
        /// Positions outside either observed extent produce no intersection.</remarks>
        public static CaliperPairGeometry IntersectLines(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second)
        {
            var rejection = ValidatePair(first, second, CaliperShape.Line);
            if (rejection != null) return rejection;

            CaliperLineGeometry a = first.Line, b = second.Line;
            double cross = a.NormalX * b.NormalY - a.NormalY * b.NormalX;
            if (Math.Abs(cross) <= 1e-8) return new CaliperPairGeometry(CaliperPairGeometryStatus.IllConditionedLines);
            double dx = b.CenterX - a.CenterX, dy = b.CenterY - a.CenterY;
            // Each signed coordinate is along the corresponding fitted line's tangent (-ny, nx).
            double alongA = (b.NormalX * dx + b.NormalY * dy) / cross;
            double alongB = (a.NormalX * dx + a.NormalY * dy) / cross;
            if (!Finite(alongA) || !Finite(alongB)) return new CaliperPairGeometry(CaliperPairGeometryStatus.NonFiniteGeometry);
            if (!first.SupportsLineCoordinate(alongA)) return new CaliperPairGeometry(CaliperPairGeometryStatus.OutsideLineSupport, 1);
            if (!second.SupportsLineCoordinate(alongB)) return new CaliperPairGeometry(CaliperPairGeometryStatus.OutsideLineSupport, 2);
            var point = new Point2d(a.CenterX - alongA * a.NormalY, a.CenterY + alongA * a.NormalX);
            if (!Finite(point.X) || !Finite(point.Y)) return new CaliperPairGeometry(CaliperPairGeometryStatus.NonFiniteGeometry);
            return new CaliperPairGeometry(CaliperPairGeometryStatus.Measured, intersection: point);
        }

        /// <summary>Measures the smaller unoriented angle between the fitted lines, in [0, 90] degrees.
        /// Parallel lines measure zero; the observed segments need not intersect.</summary>
        public static CaliperPairGeometry MeasureLineAngle(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second)
        {
            var rejection = ValidatePair(first, second, CaliperShape.Line);
            if (rejection != null) return rejection;
            CaliperLineGeometry a = first.Line, b = second.Line;
            double cross = a.NormalX * b.NormalY - a.NormalY * b.NormalX;
            double dot = a.NormalX * b.NormalX + a.NormalY * b.NormalY;
            double angle = Math.Atan2(Math.Abs(cross), Math.Abs(dot)) * (180 / Math.PI);
            return Finite(angle)
                ? new CaliperPairGeometry(CaliperPairGeometryStatus.Measured, angleDegrees: angle)
                : new CaliperPairGeometry(CaliperPairGeometryStatus.NonFiniteGeometry);
        }

        /// <summary>Measures Euclidean distance in pixels between fitted circle centers, including a concentric zero.</summary>
        public static CaliperPairGeometry MeasureCenterEccentricity(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second)
        {
            var rejection = ValidatePair(first, second, CaliperShape.Circle);
            if (rejection != null) return rejection;
            double distance = CenterDistance(first.Circle, second.Circle);
            return Finite(distance)
                ? new CaliperPairGeometry(CaliperPairGeometryStatus.Measured, eccentricityPx: distance)
                : new CaliperPairGeometry(CaliperPairGeometryStatus.NonFiniteGeometry);
        }

        /// <summary>Measures minimum wall thickness of two fitted circular boundaries: outer radius minus inner radius minus center distance.</summary>
        /// <remarks>The outer radius must be strictly greater and must contain the inner circle.
        /// Internal tangency measures zero. Intersecting, separated, equal-radius or reversed circles yield no wall measurement.
        /// The value describes the fitted circular models; local surface defects between sample stations are not measured.</remarks>
        public static CaliperPairGeometry MeasureMinimumWallThickness(CaliperMeasurementEvidence outer, CaliperMeasurementEvidence inner)
        {
            var rejection = ValidatePair(outer, inner, CaliperShape.Circle);
            if (rejection != null) return rejection;
            double available = outer.Circle.Radius - inner.Circle.Radius;
            if (!Finite(available)) return new CaliperPairGeometry(CaliperPairGeometryStatus.NonFiniteGeometry);
            if (available <= 0) return new CaliperPairGeometry(CaliperPairGeometryStatus.InvalidRadiusOrder);
            double distance = CenterDistance(outer.Circle, inner.Circle);
            if (!Finite(distance)) return new CaliperPairGeometry(CaliperPairGeometryStatus.NonFiniteGeometry);
            if (distance > available) return new CaliperPairGeometry(CaliperPairGeometryStatus.InnerCircleNotContained);
            return new CaliperPairGeometry(CaliperPairGeometryStatus.Measured, minimumWallThicknessPx: available - distance);
        }

        private static CaliperPairGeometry ValidatePair(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second, CaliperShape shape)
        {
            var firstStatus = FitStatus(first, shape);
            if (firstStatus != CaliperPairGeometryStatus.Measured) return new CaliperPairGeometry(firstStatus, 1);
            var secondStatus = FitStatus(second, shape);
            if (secondStatus != CaliperPairGeometryStatus.Measured) return new CaliperPairGeometry(secondStatus, 2);
            return first.InputImageSize.Equals(second.InputImageSize) ? null : new CaliperPairGeometry(CaliperPairGeometryStatus.ImageSizeMismatch);
        }

        private static CaliperPairGeometryStatus FitStatus(CaliperMeasurementEvidence evidence, CaliperShape shape)
        {
            if (evidence == null) return CaliperPairGeometryStatus.MissingFit;
            if (evidence.Shape != shape) return CaliperPairGeometryStatus.ShapeMismatch;
            if (!evidence.MeasurementEstablished) return CaliperPairGeometryStatus.MissingFit;
            if (evidence.Acceptance == CaliperAcceptance.NotEvaluated) return CaliperPairGeometryStatus.QualityNotEvaluated;
            if (evidence.Acceptance != CaliperAcceptance.Accepted) return CaliperPairGeometryStatus.QualityRejected;
            return CaliperPairGeometryStatus.Measured;
        }

        private static double CenterDistance(CaliperCircleGeometry first, CaliperCircleGeometry second)
        {
            double dx = Math.Abs(second.CenterX - first.CenterX), dy = Math.Abs(second.CenterY - first.CenterY);
            double larger = Math.Max(dx, dy);
            if (larger == 0) return 0;
            double ratio = Math.Min(dx, dy) / larger;
            return larger * Math.Sqrt(1 + ratio * ratio);
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
