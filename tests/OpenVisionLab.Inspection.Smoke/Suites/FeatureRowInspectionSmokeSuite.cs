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
    internal static class FeatureRowInspectionSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Feature row rotated ordering, signed lateral offset and observed pitch", TestDirectedAxis);
            yield return new SmokeCase("Feature row occupancy, overlap ambiguity and missing runs", TestOccupancy);
            yield return new SmokeCase("Feature row accepted Blob inputs and source snapshot lifetime", TestBlobRow);
            yield return new SmokeCase("Feature row invalid layout, cancellation and recovery", TestFailures);
        }

        private static KeyValuePair<string, Point2d> At(string id, double x, double y) =>
            new KeyValuePair<string, Point2d>(id, new Point2d(x, y));

        private static void TestDirectedAxis()
        {
            // Independently project the centers onto (3,4)/5 and its lateral axis (-4,3)/5.
            var centers = new[] { At("C", 108, 69), At("B", 99, 57), At("A", 104, 54), At("O", 100, 50) };
            var row = FeatureRowInspection.Measure(centers, new Point2d(100, 50), new Point2d(3, 4), 8);
            Require(row.Sites.Count == 0 && row.MissingRuns.Count == 0, "No nominal row must imply no missing-site judgment.");
            var a = row.Observations.Single(o => o.Id == "A");
            var b = row.Observations.Single(o => o.Id == "B");
            var c = row.Observations.Single(o => o.Id == "C");
            RequireApproximately(a.StationPx, 5.6, 1e-12, "Rotation changed the along-row projection.");
            RequireApproximately(a.LateralOffsetPx, -0.8, 1e-12, "Wrong image-frame sign.");
            RequireApproximately(b.StationPx, 5, 1e-12, "Incorrect projected order.");
            RequireApproximately(b.LateralOffsetPx, 5, 1e-12, "Incorrect lateral deviation.");
            Require(row.Observations.Select(o => o.Id).SequenceEqual(new[] { "O", "B", "A", "C" }) && c.PreviousInRowId == "A", "Wrong ordering or association.");
            RequireApproximately(c.PitchFromPreviousPx.Value, 14.4, 1e-12, "Pitch must be the projected separation.");
            var reversed = FeatureRowInspection.Measure(centers.Reverse(), new Point2d(100, 50), new Point2d(-3, -4), 8);
            Require(reversed.Observations[0].Id == "C" && reversed.Observations[reversed.Observations.Count - 1].Id == "O", "Reversing the reference direction did not reverse station order.");
        }

        private static void TestOccupancy()
        {
            var p = new[] { At("right", 34, 0), At("dupB", 1, -1), At("off", 10, 1.1), At("dupA", 1, 0), At("far", 80, 0) };
            var row = FeatureRowInspection.Measure(p, new Point2d(0, 0), new Point2d(2, 0), 1,
                new double[] { 0, 10, 20, 30, 38, 55, 65 }, 4);
            Require(row.Sites.Select(s => s.Status).SequenceEqual(new[] { FeatureRowSiteStatus.Duplicate,
                FeatureRowSiteStatus.Missing, FeatureRowSiteStatus.Missing, FeatureRowSiteStatus.Ambiguous,
                FeatureRowSiteStatus.Ambiguous, FeatureRowSiteStatus.Missing, FeatureRowSiteStatus.Missing }), "Overlapping windows or missing sites were misclassified.");
            Require(row.Sites[0].AssignedCount == 2 && row.Sites[3].AmbiguousCount == 1 && row.Sites[4].AssignedCount == 0, "Ambiguity must not create an assigned center.");
            var middle = row.Observations.Single(o => o.Id == "right");
            Require(middle.FirstEligibleSite == 3 && middle.LastEligibleSite == 4, "Inclusive window endpoints changed.");
            var off = row.Observations.Single(o => o.Id == "off");
            Require(!off.InRow && off.FirstEligibleSite == null && off.PitchFromPreviousPx == null && middle.PreviousInRowId == "dupB", "An off-row point entered correspondence or pitch.");
            Require(row.Observations[0].Id == "dupA" && row.Observations[1].PitchFromPreviousPx == 0, "Tied positions must retain ordinal ID order and zero pitch.");
            Require(row.MissingRuns.Count == 2 && row.MissingRuns[0].FirstSite == 1 && row.MissingRuns[0].LastSite == 2
                && row.MissingRuns[1].FirstSite == 5 && row.MissingRuns[1].Count == 2, "An ambiguous site was joined to a missing run.");
        }

        private static void TestBlobRow()
        {
            var nominal = new[] { 0d, 10d, 20d, 30d };
            FeatureRowInspection row;
            using (var image = new Mat(50, 50, MatType.CV_8UC1, Scalar.Black))
            using (var tool = new BlobTool())
            {
                foreach (int x in new[] { 8, 18, 38 }) Cv2.Rectangle(image, new Rect(x, 10, 3, 3), Scalar.White, Cv2.FILLED);
                tool.SetProperty(new BlobToolProperty { MIN_AREA = 2 });
                using var result = tool.Execute(image);
                Require(result.Success, "Authored blobs must be measured.");
                row = FeatureRowInspection.Measure(tool.candidates.Where(c => c.Accepted).Select(c => At(c.CandidateId, c.Center.X, c.Center.Y)),
                    new Point2d(9, 11), new Point2d(1, 0), 0, nominal);
            }
            nominal[0] = 300;
            Require(row.Sites[0].PositionPx == 0 && row.Sites[0].Status == FeatureRowSiteStatus.Present &&
                row.MissingRuns.Count == 1 && row.MissingRuns[0].FirstSite == 2 && row.Observations[row.Observations.Count - 1].PitchFromPreviousPx == 20,
                "Row snapshot must preserve nominal and observed pitches independently of its inputs.");
        }

        private static void TestFailures()
        {
            var origin = new Point2d(0, 0);
            var axis = new Point2d(1, 0);
            void Invalid(Action action)
            {
                try { action(); } catch (ArgumentException) { return; }
                throw new InvalidOperationException("Invalid feature row was accepted.");
            }
            var one = new[] { At("p", 0, 0) };
            Invalid(() => FeatureRowInspection.Measure(one, origin, origin, 1));
            Invalid(() => FeatureRowInspection.Measure(one.Concat(one), origin, axis, 1));
            Invalid(() => FeatureRowInspection.Measure(one, origin, axis, 1, new[] { 0d, 0d }));
            Invalid(() => FeatureRowInspection.Measure(new[] { At("p", double.NaN, 0) }, origin, axis, 1));
            using var cts = new CancellationTokenSource();
            IEnumerable<KeyValuePair<string, Point2d>> Canceling()
            {
                yield return one[0]; cts.Cancel(); yield return At("q", 1, 0);
            }
            try
            {
                FeatureRowInspection.Measure(Canceling(), origin, axis, 0, cancellationToken: cts.Token);
                throw new InvalidOperationException("Missing cooperative cancellation.");
            }
            catch (OperationCanceledException error) when (error.CancellationToken == cts.Token) { }
            var empty = FeatureRowInspection.Measure(Array.Empty<KeyValuePair<string, Point2d>>(), origin, axis, 0, new[] { -2d, 0d });
            Require(empty.Observations.Count == 0 && empty.MissingRuns.Single().Count == 2, "Empty valid detection cannot hide expected features.");
        }
    }
}
