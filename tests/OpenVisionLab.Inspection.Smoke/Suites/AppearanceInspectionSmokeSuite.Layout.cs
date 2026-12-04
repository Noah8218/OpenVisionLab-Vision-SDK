using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static partial class AppearanceInspectionSmokeSuite
    {
        private static void Layout()
        {
            var cad = new Dictionary<string, Point2d> { { "A", new Point2d(0, 0) }, { "B", new Point2d(2, 0) }, { "C", new Point2d(0, 10) }, { "D", new Point2d(5, 10) } };
            var points = new Dictionary<string, Point2d> { { "x", new Point2d(.9, 0) }, { "y", new Point2d(-1.3, 0) }, { "z", new Point2d(0, 10) }, { "foreign", new Point2d(8, 100) } };
            var fit = FeatureLayoutInspection.Measure(cad, points, 1.5);
            Require(fit.MatchedCount == 3 && fit.Sites["A"].ObservationId == "y" && fit.Sites["B"].ObservationId == "x" && fit.Sites["D"].CanBeMissing
                && fit.Sites["D"].Status == FeatureRowSiteStatus.Missing && fit.UnmatchedObservationIds.Count == 1 && fit.UnmatchedObservationIds[0] == "foreign", "Global injective matching lost an independently needed observation.");
            RequireApproximately(fit.MeasurePitch("A", "B").ErrorPx.Value, .2, 1e-8, "Image pitch minus drawing pitch");
            Require(fit.MeasurePitch("B", "D").MeasuredPx == null, "Missing partner must have no measured pitch.");
            var tips = new Dictionary<string, Point2d> { { "x", new Point2d(.9, 7) }, { "z", new Point2d(2, 17) } };
            var pins = PinRowInspection.Evaluate(fit, tips, new Point2d(0, 7), 1, .5);
            Require(pins.Single(s => s.Body.Id == "B").BodyDisplaced == true && pins.Single(s => s.Body.Id == "B").TipBent == false
                && pins.Single(s => s.Body.Id == "C").TipBent == true && pins.Single(s => s.Body.Id == "D").TipBent == null, "Named 2D layout pin evidence.");
            points.Add("z2", new Point2d(.2, 10));
            var duplicate = FeatureLayoutInspection.Measure(cad, points, 1.5).Sites["C"];
            Require(duplicate.Status == FeatureRowSiteStatus.Duplicate && duplicate.CandidateIds.Count == 2 && duplicate.ObservedPoint == null, "Two exclusive measurements cannot claim one identity.");

            var square = new Dictionary<string, Point2d> { { "NW", new Point2d(0, 0) }, { "NE", new Point2d(10, 0) }, { "SW", new Point2d(0, 10) }, { "SE", new Point2d(10, 10) } };
            var poseA = new MatchingCoordinateTransform(new Point2d(5, 5), new Point2d(5, 5), 0, 1);
            var poseB = new MatchingCoordinateTransform(new Point2d(5, 5), new Point2d(5, 5), 180, 1);
            var tie = FeatureLayoutInspection.Measure(square, square, .1, new[] { poseA, poseB });
            Require(tie.BestPoseIndices.Count == 2 && tie.MatchedCount == 4 && tie.Sites.Values.All(s => s.Status == FeatureRowSiteStatus.Ambiguous && s.CandidateIds.Count == 2)
                && tie.MeasurePitch("NW", "SE").ErrorPx == null, "A symmetric reference must preserve distinct equal-support poses.");
        }

        private static void LayoutOracle()
        {
            var random = new Random(917);
            for (int trial = 0; trial < 140; trial++)
            {
                int ns = 1 + trial % 4, no = trial % 5;
                var sites = Enumerable.Range(0, ns).ToDictionary(i => "s" + i, i => new Point2d(random.Next(7), random.Next(4)));
                var observations = Enumerable.Range(0, no).ToDictionary(i => "o" + i, i => new Point2d(random.Next(8), random.Next(5)));
                double radius = 1 + trial % 3;
                var assignment = Enumerable.Repeat(-1, ns).ToArray();
                var optimal = new List<int[]>(); int best = -1;
                void Enumerate(int i, int used, int count)
                {
                    if (i == ns)
                    {
                        if (count < best) return;
                        if (count > best) { best = count; optimal.Clear(); }
                        optimal.Add((int[])assignment.Clone()); return;
                    }
                    assignment[i] = -1; Enumerate(i + 1, used, count);
                    for (int j = 0; j < no; j++)
                    {
                        if ((used & (1 << j)) != 0) continue;
                        var a = sites["s" + i]; var b = observations["o" + j];
                        double dx = a.X - b.X, dy = a.Y - b.Y;
                        if (dx * dx + dy * dy > radius * radius) continue;
                        assignment[i] = j; Enumerate(i + 1, used | (1 << j), count + 1);
                    }
                }
                Enumerate(0, 0, 0);
                var measured = FeatureLayoutInspection.Measure(sites, observations, radius);
                Require(measured.MatchedCount == best, "Independent optimum count on trial " + trial);
                for (int i = 0; i < ns; i++)
                {
                    var expected = optimal.Select(a => a[i]).Distinct().OrderBy(j => j).ToArray();
                    var site = measured.Sites["s" + i];
                    Require(site.CanBeMissing == expected.Contains(-1) && site.CandidateIds.SequenceEqual(expected.Where(j => j >= 0).Select(j => "o" + j)),
                        "Observed candidate set disagrees with exhaustive permutations on trial " + trial + " site " + i);
                }
            }
        }
    }
}
