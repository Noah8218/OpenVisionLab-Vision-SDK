using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class ContourGeometrySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Contour geometry rotated box, corners, area and signed distance at a large origin", TestRectangle);
            yield return new SmokeCase("Contour geometry concavity, hull solidity and independent minimum box support", TestConcavity);
            yield return new SmokeCase("Contour geometry rejects malformed rings and snapshots dense mutable boundaries", TestBoundaries);
            yield return new SmokeCase("Contour geometry consumes extracted ROI, hole and approximated source vertices", TestToolResults);
        }

        private static ContourGeometry Measure(Point[] points)
        {
            Require(ContourGeometry.TryCreate(points, out var geometry) && geometry != null, "Expected a measurable single boundary.");
            return geometry;
        }

        private static void CheckPoint(Point2d actual, double x, double y, double tolerance)
        {
            RequireApproximately(actual.X, x, tolerance, "Point X.");
            RequireApproximately(actual.Y, y, tolerance, "Point Y.");
        }

        private static void TestRectangle()
        {
            // 12:16 vector and its perpendicular -8:6 construct an exact 20 x 10 rectangle.
            foreach (Point origin in new[] { new Point(100, 50), new Point(1900000000, -1700000000) })
            {
                Point[] p = { origin, new Point(origin.X + 12, origin.Y + 16), new Point(origin.X + 4, origin.Y + 22), new Point(origin.X - 8, origin.Y + 6) };
                foreach (Point[] ring in new[] { p, new[] { p[2], p[1], p[0], p[3] } })
                {
                    ContourGeometry shape = Measure(ring);
                    RequireApproximately(shape.AreaPx2, 200, 0, "Polygon area must survive translation and winding.");
                    RequireApproximately(shape.PerimeterPx, 60, 1e-12, "Closed perimeter.");
                    RequireApproximately(shape.Circularity, 2 * Math.PI / 9, 1e-12, "Circularity.");
                    RequireApproximately(shape.HullAreaPx2, 200, 0, "Hull area.");
                    RequireApproximately(shape.Solidity, 1, 0, "Convex ring solidity.");
                    CheckPoint(shape.BoxCenter, origin.X + 2, origin.Y + 11, 1e-6);
                    RequireApproximately(shape.BoxWidthPx, 20, 1e-12, "Long rectangle side.");
                    RequireApproximately(shape.BoxHeightPx, 10, 1e-12, "Short rectangle side.");
                    RequireApproximately(shape.BoxAngleDegrees, Math.Atan2(4, 3) * 180 / Math.PI, 1e-10, "Width-axis convention.");
                    Require(shape.BoxCorners.Count == 4, "A complete box must supply four corners.");
                    for (int i = 0; i < 4; i++) CheckPoint(shape.BoxCorners[i], p[i].X, p[i].Y, 1e-6);
                    RequireApproximately(shape.SignedDistance(new Point2d(origin.X + 2, origin.Y + 11)), 5, 1e-10, "Interior distance.");
                    RequireApproximately(shape.SignedDistance(new Point2d(origin.X + 6, origin.Y + 8)), 0, 0, "Segment midpoint is on the boundary.");
                    RequireApproximately(shape.SignedDistance(new Point2d(origin.X + 1.4, origin.Y - 4.8)), -5, 1e-6, "Nearest vertex outside the ring.");
                }
            }
        }

        private static void TestConcavity()
        {
            Point[] l = { new Point(0, 0), new Point(8, 0), new Point(8, 3), new Point(3, 3), new Point(3, 7), new Point(0, 7) };
            ContourGeometry shape = Measure(l);
            Require(shape.AreaPx2 == 36 && shape.PerimeterPx == 30 && shape.HullAreaPx2 == 46, "L polygon and its hull have independent areas.");
            RequireApproximately(shape.Solidity, 36.0 / 46, 1e-12, "Concave solidity.");
            RequireApproximately(shape.SignedDistance(new Point2d(1, 5)), 1, 1e-12, "Inside the L.");
            RequireApproximately(shape.SignedDistance(new Point2d(6, 5)), -2, 1e-12, "A point in the L cutout is outside the actual ring.");
            RequireApproximately(shape.SignedDistance(new Point2d(3, 3)), 0, 0, "A re-entrant vertex has zero distance.");

            Point[] convex = { new Point(0, 2), new Point(1, 0), new Point(8, -3), new Point(13, 0), new Point(15, 7), new Point(9, 12), new Point(4, 11), new Point(-2, 7) };
            ContourGeometry irregular = Measure(convex);
            double exhaustive = double.MaxValue;
            for (int i = 0; i < convex.Length; i++)
            {
                Point a = convex[i], b = convex[(i + 1) % convex.Length];
                double angle = Math.Atan2(b.Y - a.Y, b.X - a.X), c = Math.Cos(angle), s = Math.Sin(angle);
                double[] x = convex.Select(p => c * p.X + s * p.Y).ToArray();
                double[] y = convex.Select(p => -s * p.X + c * p.Y).ToArray();
                exhaustive = Math.Min(exhaustive, (x.Max() - x.Min()) * (y.Max() - y.Min()));
            }
            RequireApproximately(irregular.BoxWidthPx * irregular.BoxHeightPx, exhaustive, 1e-10, "Rectangle area must match exhaustive hull-edge projections.");
        }

        private static void TestBoundaries()
        {
            Point[] rectangle = { new Point(0, 0), new Point(0, 0), new Point(4, 0), new Point(7, 0), new Point(7, 5), new Point(0, 5), new Point(0, 0), new Point(0, 0) };
            ContourGeometry retained = Measure(rectangle);
            rectangle[0] = new Point(999, 999); Array.Clear(rectangle, 1, rectangle.Length - 1);
            Require(retained.AreaPx2 == 35 && retained.PerimeterPx == 24 && retained.SignedDistance(new Point2d(1, 1)) == 1,
                "The snapshot removes equivalent subdivisions and survives caller array mutation.");
            foreach (Point[] invalid in new Point[][]
            {
                null, Array.Empty<Point>(), new[] { new Point(0, 0), new Point(1, 1), new Point(2, 2) },
                new[] { new Point(0, 0), new Point(5, 0), new Point(2, 0), new Point(2, 4), new Point(0, 4) },
                new[] { new Point(0, 0), new Point(5, 4), new Point(0, 4), new Point(3, 0) },
                new[] { new Point(0, 0), new Point(4, 0), new Point(4, 4), new Point(2, 0), new Point(0, 4) },
                new[] { new Point(0, 0), new Point(4, 0), new Point(4, 4), new Point(4, 0), new Point(0, 4) }
            })
                Require(!ContourGeometry.TryCreate(invalid, out var rejected) && rejected == null, "Malformed, self-touching, crossing or retraced rings must produce no geometry.");
            RequireThrows<ArgumentOutOfRangeException>(() => retained.SignedDistance(new Point2d(double.NaN, 0)));
            RequireApproximately(retained.SignedDistance(new Point2d(-1e-18, 2)), -1e-18, 1e-30, "A tiny negative offset beside a zero-coordinate boundary must remain outside.");
            RequireThrows<ArgumentOutOfRangeException>(() => retained.SignedDistance(new Point2d(double.MaxValue, double.MaxValue)));
            RequireApproximately(retained.SignedDistance(new Point2d(1e200, 0)) / 1e200, -1, 1e-12, "A representable remote distance must not overflow when squared.");
            Point lo = new Point(int.MinValue, int.MinValue), hi = new Point(int.MaxValue, int.MaxValue);
            ContourGeometry extreme = Measure(new[] { lo, new Point(hi.X, lo.Y), hi, new Point(lo.X, hi.Y) });
            double span = (double)int.MaxValue - int.MinValue;
            Require(extreme.BoxWidthPx == span && extreme.BoxHeightPx == span && extreme.PerimeterPx == 4 * span, "Int32 subtraction must not overflow.");
            RequireApproximately(extreme.SignedDistance(new Point2d(-0.5, -0.5)), span / 2, 0, "Full-span signed distance.");

            var dense = new List<Point>();
            for (int x = 0; x < 4000; x++) dense.Add(new Point(x, x % 2));
            dense.Add(new Point(3999, 30)); dense.Add(new Point(0, 30));
            Require(Measure(dense.ToArray()).AreaPx2 > 100000, "A dense ordered boundary with thousands of turns must be measurable.");
        }

        private static void TestToolResults()
        {
            using Mat image = new Mat(64, 80, MatType.CV_8UC1, Scalar.Black);
            Cv2.Rectangle(image, new Rect(14, 17, 31, 24), Scalar.White, Cv2.FILLED);
            Cv2.Rectangle(image, new Rect(23, 25, 6, 6), Scalar.Black, Cv2.FILLED);
            using var tool = new ContourTool();
            var settings = new ContourToolProperty { USE_ROI = true, CvROI = new Rect(5, 6, 62, 52), USE_THRESHOLD = true, THRESHOLD = 128,
                DetectMode = RetrievalModes.List, MIN_AREA = 1, MAX_AREA = 10000 };
            tool.SetProperty(settings);
            using VisionToolResult captured = tool.Execute(image);
            Require(captured.Success && tool.results.Count == 2, "Expected one extracted exterior and one independent hole ring.");
            ContourResult outer = tool.results.OrderByDescending(r => r.Area).First(), hole = tool.results.OrderBy(r => r.Area).First();
            Require(outer.TryGetGeometry(out var outside), "Outer ring must be measured through the actual result.");
            Require(hole.TryGetGeometry(out var inside), "Hole boundaries must be individually measurable.");
            Require(outside.AreaPx2 == 690 && outside.SignedDistance(new Point2d(14, 17)) == 0 &&
                outside.SignedDistance(new Point2d(25, 27)) > 0 && inside.SignedDistance(new Point2d(25, 27)) > 0,
                "Use source coordinates and interpret each ring independently of the component mask.");
            Cv2.Rectangle(image, new Rect(28, 14, 4, 4), Scalar.White, Cv2.FILLED);
            settings.DetectMode = RetrievalModes.External; settings.USE_APPROXPOLYDP = true; settings.EPSILON = 0.07;
            using VisionToolResult approximated = tool.Execute(image);
            Require(approximated.Success && tool.results.Count == 1, "The approximate contour control must run.");
            ContourResult result = tool.results[0];
            Require(result.TryGetGeometry(out var actual), "Returned approximation should be a simple ring.");
            RequireApproximately(actual.AreaPx2, Cv2.ContourArea(result.Contours), 1e-9, "Geometry is calculated from the returned vertices.");
            Require(Math.Abs(actual.AreaPx2 - result.Area) > 1 && outside.AreaPx2 == 690,
                "Extraction area and retained geometry of an explicitly simplified ring have different owners.");
        }
    }
}
