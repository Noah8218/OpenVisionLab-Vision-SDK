using OpenVisionLab.Vision3D.FeatureExtraction;
using System;
using System.Collections.Generic;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class FullXyzGeometrySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Full XYZ geometry point-to-finite-segment distance and ordered endpoint evidence", SegmentDistance);
            yield return new SmokeCase("Full XYZ geometry orthogonal projection to ordered vertical and inclined planes", PlaneProjection);
            yield return new SmokeCase("Full XYZ geometry supported crossing endpoints and nonunique segment-plane cases", SegmentPlane);
            yield return new SmokeCase("Full XYZ geometry unsigned plane angle and signed normal reversals", PlaneAngle);
            yield return new SmokeCase("Full XYZ geometry translated plane intersection lines deterministic anchor and direction", PlaneLine);
        }

        private static void SegmentDistance()
        {
            var start = P(3, 4, 5);
            var end = P(5, 6, 6);
            var edge = Segment(start, end);
            // Difference (2,2,1) has length 3. Offset (2,-2,0) is perpendicular to it.
            var halfway = FullXyzGeometry.ClosestPointOnSegment(P(6, 3, 5.5), edge);
            Point(halfway.Point, 4, 5, 5.5);
            RequireApproximately(halfway.Distance.Value, Math.Sqrt(8), 1e-12, "Closest perpendicular distance differs.");
            RequireApproximately(halfway.SegmentFraction.Value, 0.5, 1e-12, "Closest segment fraction differs.");
            Require(halfway.WasClampedToEndpoint == false, "Internal projection must not be clamped.");
            var before = FullXyzGeometry.ClosestPointOnSegment(P(1, 2, 4), edge);
            var beyond = FullXyzGeometry.ClosestPointOnSegment(P(7, 8, 7), edge);
            Point(before.Point, 3, 4, 5); Point(beyond.Point, 5, 6, 6);
            Require(before.SegmentFraction == 0 && beyond.SegmentFraction == 1 && before.WasClampedToEndpoint == true && beyond.WasClampedToEndpoint == true, "Wrong endpoint clamp evidence.");
            RequireApproximately(before.Distance.Value, 3, 1e-12, "Start clamp lost along-line distance.");
            RequireApproximately(beyond.Distance.Value, 3, 1e-12, "End clamp lost along-line distance.");
            var exact = FullXyzGeometry.ClosestPointOnSegment(end, edge);
            Require(exact.Distance == 0 && exact.SegmentFraction == 1 && exact.WasClampedToEndpoint == false, "An exact endpoint must not count as clamped.");
            var large = FullXyzGeometry.ClosestPointOnSegment(P(0, 1e200, 1e200), Segment(P(0, 0, 0), P(1, 0, 0)));
            RequireApproximately(large.Distance.Value / 1e200, Math.Sqrt(2), 1e-14, "A representable norm was lost to squared-distance overflow.");
            var small = FullXyzGeometry.ClosestPointOnSegment(P(0, 1e-200, 1e-200), Segment(P(0, 0, 0), P(1, 0, 0)));
            RequireApproximately(small.Distance.Value / 1e-200, Math.Sqrt(2), 1e-14, "A representable norm was lost to squared-distance underflow.");
            Reject(FullXyzGeometry.ClosestPointOnSegment(P(double.NaN, 2, 1), edge), FullXyzGeometryStatus.InvalidInput);
            Reject(FullXyzGeometry.ClosestPointOnSegment(start, Segment(start, start)), FullXyzGeometryStatus.InvalidInput);
        }

        private static void PlaneProjection()
        {
            // Points have x+y+z=6. Ordered normal is (1,1,1)/sqrt(3).
            var a = P(0, 0, 6); var b = P(6, 0, 0); var c = P(0, 6, 0);
            var q = P(3, 4, 5);
            var projection = FullXyzGeometry.ProjectPointToPlane(q, Plane(a, b, c));
            Point(projection.Point, 1, 2, 3);
            RequireApproximately(projection.SignedDistance.Value, 2 * Math.Sqrt(3), 1e-12, "Wrong ordered signed distance.");
            var reversed = FullXyzGeometry.ProjectPointToPlane(q, Plane(a, c, b));
            Point(reversed.Point, 1, 2, 3);
            RequireApproximately(reversed.SignedDistance.Value, -2 * Math.Sqrt(3), 1e-12, "Changing pick order must reverse the sign only.");
            const double origin = 1e12;
            var vertical = XPlane(origin + 3, origin + 2, origin - 1);
            var translated = FullXyzGeometry.ProjectPointToPlane(P(origin - 2, origin + 14, origin + 26), vertical);
            Point(translated.Point, origin + 3, origin + 14, origin + 26);
            Require(translated.SignedDistance == -5, "Local plane anchor must preserve the known translated distance.");
            var movedIncline = Plane(P(origin, origin, origin + 6), P(origin + 6, origin, origin), P(origin, origin + 6, origin));
            var moved = FullXyzGeometry.ProjectPointToPlane(P(origin + 3, origin + 4, origin + 5), movedIncline);
            Point(moved.Point, origin + 1, origin + 2, origin + 3);
            RequireApproximately(moved.SignedDistance.Value, 2 * Math.Sqrt(3), 1e-12, "Large translation changed the inclined plane's signed distance.");
            Reject(FullXyzGeometry.ProjectPointToPlane(q, Plane(a, b, b)), FullXyzGeometryStatus.InvalidInput);
        }

        private static void SegmentPlane()
        {
            var plane = XPlane(0, 0, 0);
            var cut = FullXyzGeometry.IntersectSegmentPlane(Segment(P(-2, 1, 3), P(4, 7, -3)), plane);
            RequireApproximately(cut.SegmentFraction.Value, 1d / 3, 1e-12, "Wrong directed crossing fraction.");
            Point(cut.Point, 0, 3, 1);
            var reverse = FullXyzGeometry.IntersectSegmentPlane(Segment(P(4, 7, -3), P(-2, 1, 3)), plane);
            RequireApproximately(reverse.SegmentFraction.Value, 2d / 3, 1e-12, "Reversing endpoints must reverse the crossing fraction.");
            Point(reverse.Point, 0, 3, 1);
            var start = FullXyzGeometry.IntersectSegmentPlane(Segment(P(0, 9, 2), P(3, 4, 5)), plane);
            var end = FullXyzGeometry.IntersectSegmentPlane(Segment(P(3, 4, 5), P(0, 9, 2)), plane);
            Require(start.SegmentFraction == 0 && end.SegmentFraction == 1, "Both endpoints must be included.");
            Point(start.Point, 0, 9, 2); Point(end.Point, 0, 9, 2);
            Reject(FullXyzGeometry.IntersectSegmentPlane(Segment(P(2, 0, 0), P(4, 3, 2)), plane), FullXyzGeometryStatus.OutsideSegment);
            Reject(FullXyzGeometry.IntersectSegmentPlane(Segment(P(2, 0, 0), P(2, 3, 4)), plane), FullXyzGeometryStatus.Parallel);
            Reject(FullXyzGeometry.IntersectSegmentPlane(Segment(P(0, 0, 0), P(0, 3, 4)), plane), FullXyzGeometryStatus.Coplanar);
            Reject(FullXyzGeometry.IntersectSegmentPlane(Segment(P(-1e-12, 0, 0), P(1e-12, 1, 0)), plane), FullXyzGeometryStatus.NearParallel);
        }

        private static void PlaneAngle()
        {
            var x = XPlane(3, 2, 1);
            var y = YPlane(0, 5, 1);
            var diagonal = Plane(P(2, 0, 0), P(1, 1, 0), P(2, 0, 1));
            var reversedDiagonal = Plane(P(2, 0, 0), P(2, 0, 1), P(1, 1, 0));
            foreach (var d in new[] { diagonal, reversedDiagonal })
                RequireApproximately(FullXyzGeometry.MeasurePlaneAngle(x, d).AngleDegrees.Value, 45, 1e-12, "Plane angle must ignore normal sign.");
            RequireApproximately(FullXyzGeometry.MeasurePlaneAngle(x, y).AngleDegrees.Value, 90, 1e-12, "Vertical perpendicular planes differ from ninety degrees.");
            Require(FullXyzGeometry.MeasurePlaneAngle(x, XPlane(-5, 0, 0)).AngleDegrees == 0, "Parallel planes must yield a measured zero angle.");
            Reject(FullXyzGeometry.MeasurePlaneAngle(null, diagonal), FullXyzGeometryStatus.InvalidInput);
        }

        private static void PlaneLine()
        {
            foreach (double origin in new[] { 0d, 1e12 })
            {
                var x = XPlane(origin + 10, origin + 7, origin + 12);
                var y = YPlane(origin + 8, origin + 14, origin + 20);
                var reversedX = Plane(x.SupportFirst, x.SupportThird, x.SupportSecond);
                foreach (var line in new[] { FullXyzGeometry.IntersectPlanes(x, y), FullXyzGeometry.IntersectPlanes(y, reversedX) })
                {
                    Point(line.Point, origin + 10, origin + 14, origin + 16);
                    Point(line.LineDirection, 0, 0, 1);
                }
            }
            // y=2 and x+z=4 define direction (1,0,-1)/sqrt(2). The midpoint of anchors is on y=2.
            var flat = YPlane(2, 2, 2);
            var slant = Plane(P(4, 2, 0), P(4, 3, 0), P(3, 2, 1));
            var line2 = FullXyzGeometry.IntersectPlanes(flat, slant);
            Point(line2.Point, 3, 2, 1);
            Point(line2.LineDirection, 1 / Math.Sqrt(2), 0, -1 / Math.Sqrt(2));
            var xAxis = XPlane(0, 0, 0);
            Reject(FullXyzGeometry.IntersectPlanes(xAxis, XPlane(5, 2, 3)), FullXyzGeometryStatus.Parallel);
            Reject(FullXyzGeometry.IntersectPlanes(xAxis, XPlane(0, 5, 8)), FullXyzGeometryStatus.Coplanar);
            Reject(FullXyzGeometry.IntersectPlanes(xAxis, Plane(P(0, 0, 0), P(1e-12, 1, 0), P(0, 0, 1))), FullXyzGeometryStatus.NearParallel);
        }

        private static ThreeDPoint P(double x, double y, double z) => new ThreeDPoint(x, y, z);
        private static TwoPointLineResult Segment(ThreeDPoint a, ThreeDPoint b) => new TwoPointLineTool().Execute(new TwoPointLineInput(a, b));
        private static ThreePointPlaneResult Plane(ThreeDPoint a, ThreeDPoint b, ThreeDPoint c) => new ThreePointPlaneTool().Execute(new ThreePointPlaneInput(a, b, c));
        private static ThreePointPlaneResult XPlane(double x, double y, double z) => Plane(P(x, y, z), P(x, y + 1, z), P(x, y, z + 1));
        private static ThreePointPlaneResult YPlane(double x, double y, double z) => Plane(P(x, y, z), P(x, y, z + 1), P(x + 1, y, z));

        private static void Point(ThreeDPoint actual, double x, double y, double z)
        {
            Require(actual != null, "Expected a point or unit direction.");
            RequireApproximately(actual.X, x, 1e-12, "Unexpected X component.");
            RequireApproximately(actual.Y, y, 1e-12, "Unexpected Y component.");
            RequireApproximately(actual.Z, z, 1e-12, "Unexpected Z component.");
        }
        private static void Reject(FullXyzGeometry result, FullXyzGeometryStatus status)
        {
            Require(!result.Success && result.Status == status && result.Point == null && result.LineDirection == null &&
                !result.Distance.HasValue && !result.SignedDistance.HasValue && !result.AngleDegrees.HasValue &&
                !result.SegmentFraction.HasValue && !result.WasClampedToEndpoint.HasValue,
                "Expected " + status + " without a measured quantity, got " + result.Status);
        }
    }
}
