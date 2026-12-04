using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Blob;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class FixturedBlobSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Fixtured Blob outer box admits the rotated-window distractor", OuterBox);
            yield return new SmokeCase("Fixtured Blob clips post-threshold pixels and preserves source and multi-ROI coordinates", Membership);
            yield return new SmokeCase("Fixtured Blob half-open boundaries, no overlap, cancellation and recovery", Boundaries);
            yield return new SmokeCase("Fixtured Blob row spans agree with inverse membership across quadrants", RowSpans);
        }

        private static void OuterBox()
        {
            using var image = new Mat(60, 60, MatType.CV_8UC1, Scalar.Black);
            Cv2.Rectangle(image, new Rect(29, 29, 3, 3), Scalar.White, -1);
            Cv2.Rectangle(image, new Rect(36, 36, 3, 3), Scalar.White, -1);
            var pose = new MatchingCoordinateTransform(new Point2d(0, 0), new Point2d(30, 30), 45, 1);
            var region = new Rect2d(-12, -3, 24, 6);
            var corners = pose.TransformRoi(region);
            int x = (int)Math.Floor(corners.Min(p => p.X)), y = (int)Math.Floor(corners.Min(p => p.Y));
            var outer = new Rect(x, y, (int)Math.Ceiling(corners.Max(p => p.X)) - x + 1, (int)Math.Ceiling(corners.Max(p => p.Y)) - y + 1);
            using var tool = new BlobTool();
            tool.SetProperty(new BlobToolProperty { MIN_AREA = 1, USE_ROI = true, CvROI = outer });
            using var withoutFixture = tool.Execute(image);
            Require(withoutFixture.Success && tool.candidates.Count == 2 && tool.candidates.All(c => c.Area == 9),
                "The axis-aligned control must admit both synthetic objects.");
            using var withFixture = tool.ExecuteInReferenceRegion(image, pose, region);
            Require(withFixture.Success && tool.candidates.Count == 1 && tool.candidates[0].Area == 9 &&
                tool.candidates[0].Center == new Point2d(30, 30), "The distractor survived exact fixture clipping.");
            using var ordinary = tool.Execute(image);
            Require(ordinary.Success && tool.candidates.Count == 2, "Fixture leaked into ordinary execution.");
        }

        private static void Membership()
        {
            // For 45 degrees and scale sqrt(2) the inverse is u=(dx-dy)/2, v=(dx+dy)/2.
            // Quarter-pixel boundaries avoid equality ambiguities in trigonometric rounding.
            var pose = new MatchingCoordinateTransform(new Point2d(), new Point2d(16, 16), 45, Math.Sqrt(2));
            var region = new Rect2d(-5.25, -2.25, 10.5, 4.5);
            var rois = new List<Rect> { new Rect(4, 7, 12, 18), new Rect(16, 7, 12, 18) };
            using var image = new Mat(32, 32, MatType.CV_8UC1, Scalar.Black);
            using var tool = new BlobTool();
            tool.SetProperty(new BlobToolProperty { MIN_AREA = 1, USE_MULTI_ROI = true, CvROIS = rois, THRESHOLD_TYPES = ThresholdTypes.BinaryInv });
            using var result = tool.ExecuteInReferenceRegion(image, pose, region);
            Require(result.Success && tool.candidates.Count == 2 && Cv2.CountNonZero(image) == 0, "Mask applied before inverse threshold or changed input.");
            for (int i = 0; i < rois.Count; i++)
            {
                var points = new List<Point>();
                Rect r = rois[i];
                using var mask = pose.CreateRoiMask(region, r);
                for (int y = r.Y; y < r.Bottom; y++)
                for (int x = r.X; x < r.Right; x++)
                {
                    double u = (x - y) / 2d, v = (x + y - 32) / 2d;
                    bool inside = u >= -5.25 && u < 5.25 && v >= -2.25 && v < 2.25;
                    Require(mask.At<byte>(y - r.Y, x - r.X) == (inside ? 255 : 0), "Inverse polygon oracle differs.");
                    if (inside) points.Add(new Point(x, y));
                }
                var candidate = tool.candidates.Single(c => c.RegionIndex == i);
                Require(candidate.Area == points.Count, "Clipped component area differs.");
                RequireApproximately(candidate.Center.X, points.Average(p => p.X), 1e-10, "Clipped source X differs.");
                RequireApproximately(candidate.Center.Y, points.Average(p => p.Y), 1e-10, "Clipped source Y differs.");
            }
        }

        private static void RowSpans()
        {
            var window = new Rect(3, 7, 155, 82);
            var region = new Rect2d(-55.25, -.75, 110.5, 1.5);
            foreach (double angle in new[] { -180d, -134.5, -90, -37, 0, 37, 89.5, 90, 134.5, 180 })
            {
                var transform = new MatchingCoordinateTransform(new Point2d(), new Point2d(78.25, 43.75), angle, 1.5);
                using var mask = transform.CreateRoiMask(region, window);
                for (int y = 0; y < mask.Rows; y++)
                for (int x = 0; x < mask.Cols; x++)
                {
                    Point2d p = transform.InverseTransformPoint(new Point2d(window.X + x, window.Y + y));
                    bool expected = p.X >= region.X && p.X < region.X + region.Width && p.Y >= region.Y && p.Y < region.Y + region.Height;
                    Require((mask.At<byte>(y, x) != 0) == expected, "Scanline span differs at angle " + angle);
                }
            }
        }

        private static void Boundaries()
        {
            using var image = new Mat(12, 12, MatType.CV_8UC1, Scalar.White);
            var identity = new MatchingCoordinateTransform(new Point2d(), new Point2d(), 0, 1);
            using var tool = new BlobTool();
            tool.SetProperty(new BlobToolProperty { MIN_AREA = 1 });
            var clipped = new Rect2d(-2, 3, 6, 4);
            using var masked = tool.ExecuteInReferenceRegion(image, identity, clipped);
            Require(masked.Success && tool.candidates.Single().Area == 16 &&
                tool.candidates.Single().Center == new Point2d(1.5, 4.5), "Half-open or left-edge clipping changed.");
            using var none = tool.ExecuteInReferenceRegion(image, identity, new Rect2d(100, 100, 2, 2));
            Require(!none.Success && tool.candidates.Count == 0, "Offscreen fixture retained stale geometry.");
            RequireThrows<OperationCanceledException>(() => tool.ExecuteInReferenceRegion(image, identity, clipped, new CancellationToken(true)));
            RequireThrows<ArgumentOutOfRangeException>(() => tool.ExecuteInReferenceRegion(image, identity, new Rect2d(0, 0, double.NaN, 1)));
            using var ordinary = tool.Execute(image);
            Require(ordinary.Success && tool.candidates.Single().Area == 144, "Failure left fixture state installed.");
        }
    }
}
