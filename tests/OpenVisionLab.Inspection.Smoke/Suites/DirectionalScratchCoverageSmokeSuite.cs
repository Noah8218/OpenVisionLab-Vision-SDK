using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class DirectionalScratchCoverageSmokeSuite
    {
        internal static void Check()
        {
            using var normal = new Mat(64, 64, MatType.CV_8UC1, Scalar.All(120));
            using var tiny = new Mat(2, 2, MatType.CV_8UC1, Scalar.All(120));
            var supported = Compare(normal, 2, 3, 4, 20, 4, 1.5);
            var unsupported = Compare(tiny, 2, 3, 4, 20, 4, 1.5);
            Require(supported.ValidPixels == 3419 && supported.Responses.Count == 0 &&
                unsupported.ValidPixels == 0 && unsupported.Responses.Count == 0,
                "The equal empty lists must retain distinct geometry on the audit inputs.");

            using var scratches = new Mat(41, 51, MatType.CV_8UC1, Scalar.All(120));
            Cv2.Rectangle(scratches, new Rect(7, 12, 24, 1), Scalar.All(20), -1);
            Cv2.Rectangle(scratches, new Rect(38, 15, 1, 17), Scalar.All(220), -1);
            var positive = Compare(scratches, 3, 1, 4, 45, 9, 4);
            Require(positive.Responses.Count == 2, "The legacy two-scratch fixture must exercise the response comparison.");
            using var cleanSameSize = new Mat(scratches.Size(), MatType.CV_8UC1, Scalar.All(12));
            var changedThresholds = Compare(cleanSameSize, 3, 1, 4, 255, 200, 50);
            Require(changedThresholds.ValidPixels == positive.ValidPixels && changedThresholds.Responses.Count == 0,
                "Image data, contrast and post-selection size gates must not change exposure.");

            using var backing = new Mat(68, 91, MatType.CV_8UC1, Scalar.All(117));
            using var padded = new Mat(backing, new Rect(5, 4, 71, 52));
            Cv2.Line(padded, new Point(10, 10), new Point(48, 38), Scalar.All(185), 1);
            using var clone = padded.Clone();
            Require(!padded.IsContinuous() && clone.IsContinuous(), "The padded ROI control must exercise row stride.");
            var oblique = Compare(padded, 4.4, 2.75, 11, 20, 8, 2);
            var contiguous = Compare(clone, 4.4, 2.75, 11, 20, 8, 2);
            Require(oblique.ValidPixels == contiguous.ValidPixels, "ROI stride must not change geometric exposure.");
            RequireSameResponses(oblique.Responses, contiguous.Responses);

            using var edge = new Mat(9, 10, MatType.CV_8UC1, Scalar.All(42));
            Require(Compare(edge, 1, 1, 2, 20, 4, 1.5).ValidPixels == 42,
                "Copying a sample on the last row or column would violate strict bilinear bounds.");
            using var wrong = new Mat(10, 10, MatType.CV_8UC3, Scalar.All(0));
            RequireThrows<ArgumentException>(() => DirectionalScratchInspection.Measure(wrong, 2, 3, 4, 20, 4, 1.5));
            RequireThrows<ArgumentException>(() => DirectionalScratchInspection.MeasureWithCoverage(wrong, 2, 3, 4, 20, 4, 1.5));
            RequireThrows<ArgumentOutOfRangeException>(() => DirectionalScratchInspection.Measure(normal, 2, 3, 1, 20, 4, 1.5));
            RequireThrows<ArgumentOutOfRangeException>(() => DirectionalScratchInspection.MeasureWithCoverage(normal, 2, 3, 1, 20, 4, 1.5));
            var cancellation = new CancellationToken(true);
            RequireThrows<OperationCanceledException>(() => DirectionalScratchInspection.Measure(normal, 2, 3, 4, 20, 4, 1.5, cancellation));
            RequireThrows<OperationCanceledException>(() => DirectionalScratchInspection.MeasureWithCoverage(normal, 2, 3, 4, 20, 4, 1.5, cancellation));
        }

        private static DirectionalScratchResult Compare(Mat source, double flank, double axial, int directions,
            double contrast, double length, double aspect)
        {
            var expected = DirectionalScratchInspection.Measure(source, flank, axial, directions, contrast, length, aspect);
            var current = DirectionalScratchInspection.MeasureWithCoverage(source, flank, axial, directions, contrast, length, aspect);
            RequireSameResponses(expected, current.Responses);
            Require(current.ValidPixels == IndependentlyEnumerate(source.Width, source.Height, flank, axial, directions),
                "Coverage disagrees with exhaustive nine-sample union.");
            return current;
        }

        private static void RequireSameResponses(IReadOnlyList<ScratchResponse> a, IReadOnlyList<ScratchResponse> b)
        {
            Require(a.Count == b.Count, "Scratch response count changed.");
            for (int i = 0; i < a.Count; i++)
                Require(a[i].Center.X == b[i].Center.X && a[i].Center.Y == b[i].Center.Y &&
                    a[i].LengthPx == b[i].LengthPx && a[i].WidthPx == b[i].WidthPx &&
                    a[i].AngleDegrees == b[i].AngleDegrees && a[i].Bright == b[i].Bright,
                    "Ordered scratch response values changed.");
        }

        private static int IndependentlyEnumerate(int width, int height, double flank, double axial, int directions)
        {
            var eligible = new HashSet<int>();
            var axialOffsets = new[] { -axial, 0.0, axial };
            for (int d = 0; d < directions; d++)
            {
                double theta = Math.PI * d / directions, c = Math.Cos(theta), s = Math.Sin(theta);
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int samples = 0;
                        foreach (double u in axialOffsets)
                            for (int side = -1; side <= 1; side++)
                            {
                                double sx = (x + u * c) + side * (-s * flank);
                                double sy = (y + u * s) + side * (c * flank);
                                if (sx >= 0 && sx < width - 1 && sy >= 0 && sy < height - 1) samples++;
                            }
                        if (samples == 9) eligible.Add(y * width + x);
                    }
            }
            return eligible.Count;
        }
    }
}
