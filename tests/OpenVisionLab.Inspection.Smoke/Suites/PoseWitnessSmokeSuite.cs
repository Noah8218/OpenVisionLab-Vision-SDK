using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class PoseWitnessSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Pose verification selects a half-turn on independent patches and padded images", HalfTurn);
            yield return new SmokeCase("Pose verification retains ambiguity, flat evidence and off-image failure", Missing);
            yield return new SmokeCase("Pose verification checks partial bilinear support at the declared coverage boundary", PartialSupport);
        }

        private static byte Texture(int x, int y) => (byte)(30 + (17*x + 9*y + 13*x*y + x*x + 7*y*y) % 160);

        private static void HalfTurn()
        {
            using var storage = new Mat(32, 45, MatType.CV_8UC1, Scalar.Black);
            using var reference = storage.SubMat(new Rect(2, 2, 32, 26));
            using var observed = new Mat(34, 37, MatType.CV_8UC1, Scalar.Black);
            for (int y = 0; y < reference.Rows; y++)
            for (int x = 0; x < reference.Cols; x++)
            {
                byte value = Texture(x, y);
                reference.Set(y, x, value);
                observed.Set(30-y, 33-x, (byte)(value + 12));
            }
            var wrong = new MatchingCoordinateTransform(new Point2d(0,0), new Point2d(2,5), 0, 1);
            var correct = new MatchingCoordinateTransform(new Point2d(0,0), new Point2d(33,30), 180, 1);
            var regions = new[] { new Rect(3,3,7,6), new Rect(16,10,8,6), new Rect(20,18,8,5) };
            var r = PoseWitnessSelection.Evaluate(reference, observed, new[] { wrong, correct }, regions, 2, .9, 5, .95, .03);
            Require(r.Status == PoseWitnessStatus.Selected && r.SelectedIndex == 1, "Half-turn must win over false upright pose.");
            var good = r.Candidates[1];
            Require(good.AgreeingRegions == 3 && Math.Abs(good.Score - 1) < 1e-10, "Independent witnesses should support the bright offset.");
            for (int i = 0; i < regions.Length; i++)
                Require(good.Observations[i].ValidPixels == regions[i].Width * regions[i].Height, "All fixture pixels must be observed.");
            RequireThrows<ArgumentException>(() => PoseWitnessSelection.Evaluate(reference, observed, new[] { correct },
                new[] { regions[0], regions[0] }, 2, .9, 1, 1, 0));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            RequireThrows<OperationCanceledException>(() => PoseWitnessSelection.Evaluate(reference, observed, new[] { correct },
                regions, 2, .9, 1, 1, 0, cts.Token));
        }

        private static void PartialSupport()
        {
            using var image = new Mat(12, 12, MatType.CV_8UC1);
            for (int y = 0; y < image.Rows; y++)
            for (int x = 0; x < image.Cols; x++) image.Set(y, x, (byte)(20 + 4*x + 3*y));
            var map = new MatchingCoordinateTransform(new Point2d(0,0), new Point2d(-2.5,.5), 0, 1);
            var regions = new[] { new Rect(0,1,6,4) };
            var accepted = PoseWitnessSelection.Evaluate(image, image, new[] { map }, regions, 1, .99, 1, .5, 0);
            var rejected = PoseWitnessSelection.Evaluate(image, image, new[] { map }, regions, 1, .99, 1, .51, 0);
            var observation = accepted.Candidates[0].Observations[0];
            Require(accepted.SelectedIndex == 0 && observation.ValidPixels == 12 && Math.Abs(observation.Correlation.Value-1) < 1e-10,
                "Exactly half the pixels must have a complete bilinear footprint and preserve a linear signal.");
            Require(rejected.Status == PoseWitnessStatus.InsufficientWitnesses && rejected.Candidates[0].Observations[0].Correlation == null,
                "Raising coverage above half must withhold correlation.");
        }

        private static void Missing()
        {
            using var reference = new Mat(33, 33, MatType.CV_8UC1);
            using var flat = new Mat(33, 33, MatType.CV_8UC1, Scalar.All(57));
            for (int y = 0; y < 33; y++)
            for (int x = 0; x < 33; x++)
            {
                bool first = y < 16 || (y == 16 && x <= 16);
                reference.Set(y, x, first ? Texture(x,y) : Texture(32-x,32-y));
            }
            var regions = new[] { new Rect(2,3,7,6), new Rect(20,20,7,6) };
            var center = new Point2d(16,16);
            var id = new MatchingCoordinateTransform(center, center, 0, 1);
            var turn = new MatchingCoordinateTransform(center, center, 180, 1);
            var tie = PoseWitnessSelection.Evaluate(reference, reference, new[] { id, turn }, regions, 2, .8, 3, 1, .01);
            Require(tie.Status == PoseWitnessStatus.Ambiguous && tie.SelectedIndex == null, "Symmetric fixtures cannot establish unique orientation.");
            var outside = new MatchingCoordinateTransform(center, new Point2d(160,160), 0, 1);
            var none = PoseWitnessSelection.Evaluate(reference, flat, new[] { id, outside }, regions, 1, -1, 3, .8, .1);
            Require(none.Status == PoseWitnessStatus.InsufficientWitnesses && none.SelectedIndex == null, "Missing and flat witnesses cannot agree.");
            Require(none.Candidates[0].Observations[0].Correlation == null && none.Candidates[1].Observations[0].ValidPixels == 0,
                "Report low texture and zero image support as unmeasured.");
        }
    }
}
