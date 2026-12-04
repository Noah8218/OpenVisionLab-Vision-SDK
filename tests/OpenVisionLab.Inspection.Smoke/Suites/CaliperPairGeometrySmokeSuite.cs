using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using System;
using System.Collections.Generic;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class CaliperPairGeometrySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Caliper pair geometry #5 supported subpixel crossing and near-parallel rejection", TestIntersection);
            yield return new SmokeCase("Caliper pair geometry #6 unsigned angle independent of support and normal sign", TestAngle);
            yield return new SmokeCase("Caliper pair geometry #7 fitted center eccentricity and shape/quality gates", TestEccentricity);
            yield return new SmokeCase("Caliper pair geometry #8 contained annular wall, tangency and crossed/separated boundaries", TestWall);
            yield return new SmokeCase("Radial wall analytic outward intersections on eccentric and tangent rays", TestDirectionalWall);
        }

        private static void TestDirectionalWall()
        {
            // Two exact circles centered four pixels apart. Horizontal lines at y=70 and
            // y=71 are tangent to the inner circle and miss it, respectively.
            var origins = new[] { new Point2d(50,50), new Point2d(50,50), new Point2d(50,50), new Point2d(50,70), new Point2d(50,71) };
            var normals = new[] { new Point2d(1,0), new Point2d(-1,0), new Point2d(0,1), new Point2d(1,0), new Point2d(1,0) };
            CaliperMeasurementEvidence Make(double cx, double radius, Point2d?[] edges)
            {
                var stations = new CaliperStationEvidence[origins.Length];
                var used = new List<int>();
                for (int i = 0; i < stations.Length; i++)
                {
                    if (edges[i].HasValue) used.Add(i);
                    stations[i] = new CaliperStationEvidence(i, origins[i], normals[i], 1, 1, 1,
                        edges[i].HasValue ? CaliperStationStatus.EdgeFound : CaliperStationStatus.NoEdge, point: edges[i]);
                }
                return new CaliperMeasurementEvidence(new Size(100, 100), CaliperShape.Circle, stations, used.ToArray(),
                    Array.Empty<int>(), null, new CaliperCircleGeometry(cx, 50, radius), 0, 0, 180, 180,
                    CaliperAcceptance.Accepted, string.Empty, new RotatedCaliperToolProperty().ConditioningEpsilon);
            }
            var outer = Make(50,30,new Point2d?[]{new Point2d(80,50),new Point2d(20,50),new Point2d(50,80),
                new Point2d(50+Math.Sqrt(500),70),new Point2d(50+Math.Sqrt(459),71)});
            var inner = Make(54,20,new Point2d?[]{new Point2d(74,50),new Point2d(34,50),new Point2d(50,50+Math.Sqrt(384)),
                new Point2d(54,70),null});
            var result = CaliperRadialWallProfile.Measure(outer,inner);
            double[] expected = { 6, 14, 30 - Math.Sqrt(384), Math.Sqrt(500) - 4 };
            for (int i = 0; i < expected.Length; i++)
            {
                RequireApproximately(result.Stations[i].FittedSeparationPx.Value, expected[i], 1e-11, "Wrong outward branch.");
                RequireApproximately(result.Stations[i].ObservedMinusFitPx.Value, 0, 1e-11, "Exact observation yielded a residual.");
            }
            Require(result.FittedWall.MinimumWallThicknessPx==6 && !result.Stations[4].FittedSeparationPx.HasValue
                && !result.Stations[4].ObservedMinusFitPx.HasValue, "Missed inner circle invented a prediction.");
        }

        private static void TestIntersection()
        {
            using var frame = new Mat(96, 96, MatType.CV_8UC1);
            for (int y = 0; y < frame.Rows; y++)
            for (int x = 0; x < frame.Cols; x++)
                frame.Set(y, x, (byte)(20 + (x >= 44 ? 80 : 0) + (y >= 52 ? 80 : 0)));
            var vertical = Fit(frame, 44, 52, -90, 0, CaliperPolarity.Rising);
            var horizontal = Fit(frame, 44, 52, 0, 0, CaliperPolarity.Rising);
            RequirePoint(CaliperPairGeometry.IntersectLines(vertical, horizontal), 43.5, 51.5);
            RequirePoint(CaliperPairGeometry.IntersectLines(horizontal, vertical), 43.5, 51.5);

            var a = Line(40, 32, 0, -1);
            // Retained positions on a end exactly at x=50; both endpoints are included.
            RequirePoint(CaliperPairGeometry.IntersectLines(a, Line(50, 32, -1, 0)), 50, 32);
            var outside = Line(50.001, 32, -1, 0);
            Reject(CaliperPairGeometry.IntersectLines(a, outside), CaliperPairGeometryStatus.OutsideLineSupport, 1);
            Reject(CaliperPairGeometry.IntersectLines(outside, a), CaliperPairGeometryStatus.OutsideLineSupport, 2);
            Reject(CaliperPairGeometry.IntersectLines(a, Line(40, 34, 0, 1)), CaliperPairGeometryStatus.IllConditionedLines);
            Reject(CaliperPairGeometry.IntersectLines(a, Line(40, 32, 1e-10, 1)), CaliperPairGeometryStatus.IllConditionedLines);
            Reject(CaliperPairGeometry.IntersectLines(a, Line(40, 32, -1, 0, width: 97)), CaliperPairGeometryStatus.ImageSizeMismatch);
            Reject(CaliperPairGeometry.IntersectLines(Line(double.MaxValue, 32, 0, 1), Line(-double.MaxValue, 32, 1, 0)), CaliperPairGeometryStatus.NonFiniteGeometry);
        }

        private static void TestAngle()
        {
            var horizontal = Line(42, 50, 0, 1);
            var slanted = Line(75, 80, -0.5, Math.Sqrt(3) / 2);
            var oppositeNormal = Line(75, 80, 0.5, -Math.Sqrt(3) / 2);
            foreach (var pair in new[] { (horizontal, slanted), (oppositeNormal, horizontal) })
                RequireApproximately(CaliperPairGeometry.MeasureLineAngle(pair.Item1, pair.Item2).AngleDegrees.Value, 30, 1e-12, "Unsigned angle changed with ordering or fitted normal sign.");
            RequireApproximately(CaliperPairGeometry.MeasureLineAngle(horizontal, Line(80, 90, 0, -1)).AngleDegrees.Value, 0, 0, "Parallel lines must measure zero.");
            RequireApproximately(CaliperPairGeometry.MeasureLineAngle(horizontal, Line(80, 90, 1, 0)).AngleDegrees.Value, 90, 1e-12, "Perpendicular lines must measure ninety degrees.");
            Reject(CaliperPairGeometry.MeasureLineAngle(horizontal, null), CaliperPairGeometryStatus.MissingFit, 2);
            Reject(CaliperPairGeometry.MeasureLineAngle(Line(42, 50, 0, 1, CaliperAcceptance.NotEvaluated), slanted), CaliperPairGeometryStatus.QualityNotEvaluated, 1);
        }

        private static void TestEccentricity()
        {
            using var ring = new Mat(136, 150, MatType.CV_8UC1);
            for (int y = 0; y < ring.Rows; y++)
            for (int x = 0; x < ring.Cols; x++)
            {
                int outerSquared = (x - 76) * (x - 76) + (y - 68) * (y - 68);
                int innerSquared = (x - 79) * (x - 79) + (y - 72) * (y - 72);
                ring.Set(y, x, (byte)(outerSquared < 24 * 24 && innerSquared >= 10 * 10 ? 230 : 20));
            }
            var outer = Fit(ring, 76, 68, 0, 24, CaliperPolarity.Falling);
            var inner = Fit(ring, 79, 72, 0, 10, CaliperPolarity.Rising);
            RequireApproximately(CaliperPairGeometry.MeasureCenterEccentricity(outer, inner).EccentricityPx.Value, 5, 1e-9, "Center displacement (3,4) must have length five.");
            // The four cardinal edge profiles place the boundaries at radii 23.5 and 9.5.
            RequireApproximately(CaliperPairGeometry.MeasureMinimumWallThickness(outer, inner).MinimumWallThicknessPx.Value, 9, 1e-9, "Image-fitted wall deviated from the authored circular boundaries.");
            RequireApproximately(CaliperPairGeometry.MeasureCenterEccentricity(inner, outer).EccentricityPx.Value, 5, 1e-9, "Center distance must not depend on argument order.");
            RequireApproximately(CaliperPairGeometry.MeasureCenterEccentricity(outer, outer).EccentricityPx.Value, 0, 0, "Coincident centers must measure zero.");
            Reject(CaliperPairGeometry.MeasureCenterEccentricity(outer, Line(76, 68, 1, 0)), CaliperPairGeometryStatus.ShapeMismatch, 2);
            Reject(CaliperPairGeometry.MeasureCenterEccentricity(Circle(76, 68, 24, CaliperAcceptance.Rejected), inner), CaliperPairGeometryStatus.QualityRejected, 1);
        }

        private static void TestWall()
        {
            var outer = Circle(52, 39, 8);
            var concentric = Circle(52, 39, 3);
            RequireApproximately(CaliperPairGeometry.MeasureMinimumWallThickness(outer, concentric).MinimumWallThicknessPx.Value, 5, 0, "Concentric wall should be the radius difference.");
            RequireApproximately(CaliperPairGeometry.MeasureMinimumWallThickness(outer, Circle(55, 43, 3)).MinimumWallThicknessPx.Value, 0, 0, "Internal tangency must produce an established zero.");
            Reject(CaliperPairGeometry.MeasureMinimumWallThickness(outer, Circle(57.001, 39, 3)), CaliperPairGeometryStatus.InnerCircleNotContained);
            Reject(CaliperPairGeometry.MeasureMinimumWallThickness(outer, Circle(63, 39, 3)), CaliperPairGeometryStatus.InnerCircleNotContained);
            Reject(CaliperPairGeometry.MeasureMinimumWallThickness(outer, Circle(66, 39, 3)), CaliperPairGeometryStatus.InnerCircleNotContained);
            Reject(CaliperPairGeometry.MeasureMinimumWallThickness(concentric, outer), CaliperPairGeometryStatus.InvalidRadiusOrder);
            Reject(CaliperPairGeometry.MeasureMinimumWallThickness(outer, outer), CaliperPairGeometryStatus.InvalidRadiusOrder);
            RequireApproximately(CaliperPairGeometry.MeasureCenterEccentricity(outer, Circle(66, 39, 3)).EccentricityPx.Value, 14, 0, "Separated circles still have a center distance.");
            Reject(CaliperPairGeometry.MeasureMinimumWallThickness(Circle(double.MaxValue, 39, 8), Circle(-double.MaxValue, 39, 3)), CaliperPairGeometryStatus.NonFiniteGeometry);
        }

        private static CaliperMeasurementEvidence Fit(Mat image, double x, double y, double degrees, double radius, CaliperPolarity polarity)
        {
            var options = new RotatedCaliperToolProperty
            {
                Shape = radius > 0 ? CaliperShape.Circle : CaliperShape.Line,
                CenterX = x, CenterY = y, AngleDegrees = degrees, Radius = radius,
                StationCount = radius > 0 ? 4 : 9, AngularPitchDegrees = 90, StationPitch = 2,
                ScanLength = 6, ScanSampleCount = 7, TangentWidth = 0, TangentSampleCount = 1, Polarity = polarity,
                QualityGateEnabled = true, MinimumPointCount = radius > 0 ? 4 : 9, MaximumRmsResidual = 1e-8, MaximumResidual = 1e-8
            };
            using var tool = new RotatedCaliperTool();
            tool.SetProperty(options);
            using var result = tool.Execute(image);
            Require(result.Success && result.CaliperMeasurement.Acceptance == CaliperAcceptance.Accepted, "Authored frame must supply an accepted fit.");
            return result.CaliperMeasurement;
        }

        // Exact analytic geometry exercises boundary conditions independently of the raster fit.
        private static CaliperMeasurementEvidence Line(double x, double y, double nx, double ny,
            CaliperAcceptance quality = CaliperAcceptance.Accepted, int width = 96)
        {
            var line = new CaliperLineGeometry(x, y, nx, ny);
            var stations = new CaliperStationEvidence[4];
            double[] positions = { -20, -10, 10, 20 };
            for (int i = 0; i < stations.Length; i++)
            {
                var point = new Point2d(x - positions[i] * ny, y + positions[i] * nx);
                stations[i] = new CaliperStationEvidence(i, point, new Point2d(nx, ny), 1, 1, 1,
                    CaliperStationStatus.EdgeFound, point: point);
            }
            return new CaliperMeasurementEvidence(new Size(width, 96), CaliperShape.Line, stations, new[] { 1, 2 }, new[] { 0, 3 },
                line, null, 0d, 0d, null, null, quality, string.Empty, new RotatedCaliperToolProperty().ConditioningEpsilon);
        }

        private static CaliperMeasurementEvidence Circle(double x, double y, double radius, CaliperAcceptance quality = CaliperAcceptance.Accepted)
        {
            return new CaliperMeasurementEvidence(new Size(96, 96), CaliperShape.Circle, Array.Empty<CaliperStationEvidence>(),
                Array.Empty<int>(), Array.Empty<int>(), null, new CaliperCircleGeometry(x, y, radius), 0d, 0d, 360d, 0d,
                quality, string.Empty, new RotatedCaliperToolProperty().ConditioningEpsilon);
        }

        private static void RequirePoint(CaliperPairGeometry result, double x, double y)
        {
            Require(result.IsMeasured && result.RejectedInput == null && result.Intersection.HasValue, "Expected a supported crossing, observed " + result.Status);
            RequireApproximately(result.Intersection.Value.X, x, 1e-9, "Intersection X differs from the authored crossing.");
            RequireApproximately(result.Intersection.Value.Y, y, 1e-9, "Intersection Y differs from the authored crossing.");
        }

        private static void Reject(CaliperPairGeometry result, CaliperPairGeometryStatus status, int? input = null)
        {
            Require(!result.IsMeasured && result.Status == status && result.RejectedInput == input && !result.Intersection.HasValue &&
                !result.AngleDegrees.HasValue && !result.EccentricityPx.HasValue && !result.MinimumWallThicknessPx.HasValue,
                "Expected " + status + " without a measured value, observed " + result.Status);
        }
    }
}
