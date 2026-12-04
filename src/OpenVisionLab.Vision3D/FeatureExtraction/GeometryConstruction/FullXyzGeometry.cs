using System;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public enum FullXyzGeometryStatus
    {
        Measured, InvalidInput, NonFiniteGeometry, Parallel, NearParallel, Coplanar, OutsideSegment, IndeterminateIncidence
    }

    /// <summary>Source-coordinate geometry on an ordered finite segment or infinite planes defined by three ordered XYZ points.</summary>
    /// <remarks>All operands must already share an orthonormal XYZ frame and length unit supplied by the caller.
    /// Results contain only quantities established for the requested operation. Angular conditioning is dimensionless;
    /// no sensor accuracy, tolerance decision, or unit/frame conversion is implied.</remarks>
    public sealed class FullXyzGeometry
    {
        private const double AngularConditionLimit = 1e-8;
        private const double RoundoffFactor = 8 * 2.2204460492503131e-16;

        private FullXyzGeometry(FullXyzGeometryStatus status, ThreeDPoint point = null, double? distance = null,
            double? signedDistance = null, double? segmentFraction = null, bool? wasClampedToEndpoint = null,
            double? angleDegrees = null, ThreeDPoint lineDirection = null)
        {
            Status = status;
            Point = point;
            Distance = distance;
            SignedDistance = signedDistance;
            SegmentFraction = segmentFraction;
            WasClampedToEndpoint = wasClampedToEndpoint;
            AngleDegrees = angleDegrees;
            LineDirection = lineDirection;
        }

        public FullXyzGeometryStatus Status { get; }
        public bool Success => Status == FullXyzGeometryStatus.Measured;
        /// <summary>Closest or projected point, intersection point, or anchor for the infinite plane-intersection line.</summary>
        public ThreeDPoint Point { get; }
        public double? Distance { get; }
        public double? SignedDistance { get; }
        /// <summary>Fraction of the ordered segment. Zero and one identify its first and second endpoint.</summary>
        public double? SegmentFraction { get; }
        /// <summary>For a closest-point query, true when the unconstrained projection fell beyond a segment endpoint.</summary>
        public bool? WasClampedToEndpoint { get; }
        public double? AngleDegrees { get; }
        public ThreeDPoint LineDirection { get; }

        /// <summary>Finds the closest point on the finite segment and its Euclidean distance from the query.</summary>
        public static FullXyzGeometry ClosestPointOnSegment(ThreeDPoint point, TwoPointLineResult segment)
        {
            if (point == null || !point.IsFinite || segment == null || !segment.Success) return Failure(FullXyzGeometryStatus.InvalidInput);
            ThreeDPoint edge = Subtract(segment.SegmentEnd, segment.SegmentStart);
            ThreeDPoint unit = Unit(edge);
            double length = Dot(edge, unit);
            double along = Dot(Subtract(point, segment.SegmentStart), unit);
            if (!Finite(along) || !Finite(length) || length <= 0) return Failure(FullXyzGeometryStatus.NonFiniteGeometry);
            double t = along <= 0 ? 0 : along >= length ? 1 : along / length;
            var closest = SegmentPoint(segment, t);
            double distance = Norm(Subtract(point, closest));
            if (!closest.IsFinite || !Finite(distance)) return Failure(FullXyzGeometryStatus.NonFiniteGeometry);
            return new FullXyzGeometry(FullXyzGeometryStatus.Measured, point: closest, distance: distance,
                segmentFraction: t, wasClampedToEndpoint: along < 0 || along > length);
        }

        /// <summary>Projects a query orthogonally to the infinite plane. The signed distance is positive on the ordered normal's side.</summary>
        public static FullXyzGeometry ProjectPointToPlane(ThreeDPoint point, ThreePointPlaneResult plane)
        {
            if (point == null || !point.IsFinite || plane == null || !plane.Success) return Failure(FullXyzGeometryStatus.InvalidInput);
            var normal = Unit(plane.Normal);
            double signed = Dot(Subtract(point, plane.Anchor), normal);
            if (!Finite(signed)) return Failure(FullXyzGeometryStatus.NonFiniteGeometry);
            var projected = LeastSquaresHeightFieldPlaneFitTool.Project(point, normal, signed);
            return projected.IsFinite
                ? new FullXyzGeometry(FullXyzGeometryStatus.Measured, point: projected, signedDistance: signed)
                : Failure(FullXyzGeometryStatus.NonFiniteGeometry);
        }

        /// <summary>Intersects a finite segment, including its endpoints, with an infinite plane. Coplanar segments have no unique point.</summary>
        /// <remarks>A nonzero absolute projection of the unit segment direction on the plane normal at or below 1e-8 is rejected as near-parallel.
        /// Endpoint incidence uses a round-off bound derived from the local dot product, without a physical distance tolerance.</remarks>
        public static FullXyzGeometry IntersectSegmentPlane(TwoPointLineResult segment, ThreePointPlaneResult plane)
        {
            if (segment == null || !segment.Success || plane == null || !plane.Success) return Failure(FullXyzGeometryStatus.InvalidInput);
            var normal = Unit(plane.Normal);
            var start = Subtract(segment.SegmentStart, plane.Anchor);
            var end = Subtract(segment.SegmentEnd, plane.Anchor);
            double first = Dot(start, normal), second = Dot(end, normal);
            double slope = Dot(Unit(Subtract(segment.SegmentEnd, segment.SegmentStart)), normal);
            if (!Finite(first) || !Finite(second) || !Finite(slope)) return Failure(FullXyzGeometryStatus.NonFiniteGeometry);
            bool startOnPlane = WithinDotRoundoff(first, start, normal);
            bool endOnPlane = WithinDotRoundoff(second, end, normal);
            if (startOnPlane && endOnPlane && Math.Abs(slope) <= AngularConditionLimit) return Failure(FullXyzGeometryStatus.Coplanar);
            if (slope == 0) return Failure(FullXyzGeometryStatus.Parallel);
            if (Math.Abs(slope) <= AngularConditionLimit) return Failure(FullXyzGeometryStatus.NearParallel);
            if (startOnPlane && endOnPlane) return Failure(FullXyzGeometryStatus.IndeterminateIncidence);
            if (startOnPlane) return new FullXyzGeometry(FullXyzGeometryStatus.Measured, point: segment.SegmentStart, segmentFraction: 0);
            if (endOnPlane) return new FullXyzGeometry(FullXyzGeometryStatus.Measured, point: segment.SegmentEnd, segmentFraction: 1);
            if ((first > 0) == (second > 0)) return Failure(FullXyzGeometryStatus.OutsideSegment);
            double scale = Math.Max(Math.Abs(first), Math.Abs(second));
            double ratio = Math.Abs(first) / scale;
            double t = ratio / (ratio + Math.Abs(second) / scale);
            var point = SegmentPoint(segment, t);
            return point.IsFinite ? new FullXyzGeometry(FullXyzGeometryStatus.Measured, point: point, segmentFraction: t)
                : Failure(FullXyzGeometryStatus.NonFiniteGeometry);
        }

        /// <summary>Measures the smaller, unoriented angle between plane normals in [0, 90] degrees.</summary>
        public static FullXyzGeometry MeasurePlaneAngle(ThreePointPlaneResult first, ThreePointPlaneResult second)
        {
            if (first == null || !first.Success || second == null || !second.Success) return Failure(FullXyzGeometryStatus.InvalidInput);
            var a = Unit(first.Normal);
            var b = Unit(second.Normal);
            double angle = Math.Atan2(Norm(Cross(a, b)), Math.Abs(Dot(a, b))) * (180 / Math.PI);
            return Finite(angle) ? new FullXyzGeometry(FullXyzGeometryStatus.Measured, angleDegrees: angle)
                : Failure(FullXyzGeometryStatus.NonFiniteGeometry);
        }

        /// <summary>Intersects two infinite planes. The anchor is the line point nearest the midpoint of their declared anchors.</summary>
        /// <remarks>The unit direction's largest absolute component is positive (ties prefer X, then Y, then Z).
        /// Coincident or parallel planes have no unique intersection line. A nonzero sine of the angle at or below 1e-8 is ill-conditioned.</remarks>
        public static FullXyzGeometry IntersectPlanes(ThreePointPlaneResult first, ThreePointPlaneResult second)
        {
            if (first == null || !first.Success || second == null || !second.Success) return Failure(FullXyzGeometryStatus.InvalidInput);
            var a = Unit(first.Normal);
            var b = Unit(second.Normal);
            var cross = Cross(a, b);
            double sine = Norm(cross);
            if (sine == 0)
            {
                var displacement = Subtract(second.Anchor, first.Anchor);
                double separation = Dot(a, displacement);
                if (!Finite(separation)) return Failure(FullXyzGeometryStatus.NonFiniteGeometry);
                return Failure(WithinDotRoundoff(separation, displacement, a) ? FullXyzGeometryStatus.Coplanar : FullXyzGeometryStatus.Parallel);
            }
            if (sine <= AngularConditionLimit) return Failure(FullXyzGeometryStatus.NearParallel);
            var unit = Unit(cross);
            var midpoint = new ThreeDPoint(Midpoint(first.Anchor.X, second.Anchor.X), Midpoint(first.Anchor.Y, second.Anchor.Y), Midpoint(first.Anchor.Z, second.Anchor.Z));
            double offsetA = Dot(Subtract(first.Anchor, midpoint), a);
            double offsetB = Dot(Subtract(second.Anchor, midpoint), b);
            // Each reciprocal basis vector lies in the other plane and is perpendicular to the intersection line.
            var basisA = Cross(b, unit);
            var basisB = Cross(unit, a);
            var anchor = new ThreeDPoint(midpoint.X + (offsetA * basisA.X + offsetB * basisB.X) / sine,
                midpoint.Y + (offsetA * basisA.Y + offsetB * basisB.Y) / sine, midpoint.Z + (offsetA * basisA.Z + offsetB * basisB.Z) / sine);
            if (!anchor.IsFinite || !unit.IsFinite) return Failure(FullXyzGeometryStatus.NonFiniteGeometry);
            double leading = Math.Abs(unit.X) >= Math.Max(Math.Abs(unit.Y), Math.Abs(unit.Z)) ? unit.X
                : Math.Abs(unit.Y) >= Math.Abs(unit.Z) ? unit.Y : unit.Z;
            double sign = leading < 0 ? -1 : 1;
            return new FullXyzGeometry(FullXyzGeometryStatus.Measured, point: anchor,
                lineDirection: new ThreeDPoint(unit.X == 0 ? 0 : sign * unit.X, unit.Y == 0 ? 0 : sign * unit.Y, unit.Z == 0 ? 0 : sign * unit.Z));
        }

        private static FullXyzGeometry Failure(FullXyzGeometryStatus status) => new FullXyzGeometry(status);
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static double Dot(ThreeDPoint a, ThreeDPoint b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        private static ThreeDPoint Subtract(ThreeDPoint a, ThreeDPoint b) => new ThreeDPoint(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        private static ThreeDPoint Cross(ThreeDPoint a, ThreeDPoint b) => new ThreeDPoint(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        private static double MaxAbs(ThreeDPoint p) => Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z)));

        private static ThreeDPoint Unit(ThreeDPoint p)
        {
            double scale = MaxAbs(p);
            double x = p.X / scale, y = p.Y / scale, z = p.Z / scale;
            double length = Math.Sqrt(x * x + y * y + z * z);
            return new ThreeDPoint(x / length, y / length, z / length);
        }

        private static double Norm(ThreeDPoint p)
        {
            double scale = MaxAbs(p);
            if (scale == 0 || !Finite(scale)) return scale;
            double x = p.X / scale, y = p.Y / scale, z = p.Z / scale;
            return scale * Math.Sqrt(x * x + y * y + z * z);
        }

        private static bool WithinDotRoundoff(double value, ThreeDPoint p, ThreeDPoint unit)
        {
            double tolerance = RoundoffFactor * Math.Abs(p.X * unit.X) + RoundoffFactor * Math.Abs(p.Y * unit.Y) + RoundoffFactor * Math.Abs(p.Z * unit.Z);
            return Math.Abs(value) <= tolerance;
        }

        private static double Midpoint(double a, double b)
        {
            if ((a < 0) != (b < 0)) return (a + b) * 0.5;
            double lower = Math.Min(a, b);
            return lower + (Math.Max(a, b) - lower) * 0.5;
        }

        private static ThreeDPoint SegmentPoint(TwoPointLineResult segment, double fraction)
        {
            if (fraction == 0) return segment.SegmentStart;
            if (fraction == 1) return segment.SegmentEnd;
            var anchor = fraction <= 0.5 ? segment.SegmentStart : segment.SegmentEnd;
            double relative = fraction <= 0.5 ? fraction : fraction - 1;
            var edge = Subtract(segment.SegmentEnd, segment.SegmentStart);
            return new ThreeDPoint(anchor.X + edge.X * relative, anchor.Y + edge.Y * relative, anchor.Z + edge.Z * relative);
        }
    }
}
