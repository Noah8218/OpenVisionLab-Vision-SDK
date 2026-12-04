using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class IntensityBandLocationSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Intensity band signed fractional crossings and translation", TestCrossings);
            yield return new SmokeCase("Intensity band ambiguous, clipped and rejected profiles", TestRejections);
            yield return new SmokeCase("Intensity band missing support, cancellation and recovery", TestRecovery);
        }

        private static IntensityBandLocation Dark(params double[] profile) =>
            IntensityBandLocation.Locate(profile, false, 100, 50, 1, 8);

        private static void TestCrossings()
        {
            double[] p = { 160, 160, 80, 40, 40, 140, 160 };
            var found = Dark(p).Selected;
            RequireApproximately(found.FirstPx, 1.75, 1e-12, "Wrong leading crossing.");
            RequireApproximately(found.SecondPx, 4.6, 1e-12, "Wrong trailing crossing.");
            RequireApproximately(found.MinimumSideContrast, 120, 1e-12, "Wrong side contrast.");
            var shifted = Dark(new[] { 160.0 }.Concat(p).ToArray()).Selected;
            RequireApproximately(shifted.CenterPx, found.CenterPx + 1, 1e-12, "Translation changed the reference.");
            var inverse = IntensityBandLocation.Locate(p.Select(x => 255 - x).ToArray(), true, 155, 50, 1, 8);
            RequireApproximately(inverse.Selected.WidthPx, 2.85, 1e-12, "Polarity inversion changed width.");
            var offset = IntensityBandLocation.Locate(p.Select(x => x + 20).ToArray(), false, 120, 50, 1, 8);
            RequireApproximately(offset.Selected.CenterPx, found.CenterPx, 1e-12, "Level and brightness offset changed center.");
        }

        private static void TestRejections()
        {
            var twice = Dark(200, 20, 20, 200, 200, 20, 20, 200);
            Require(twice.Status == IntensityBandStatus.Ambiguous && twice.Candidates.Count == 2 && twice.Selected == null, "Repeated band was selected.");
            var clipped = Dark(20, 20, 200, 200, 20, 20, 200);
            Require(clipped.ClippedCount == 1 && clipped.Candidates.Count == 1 && clipped.Selected == null &&
                clipped.Status == IntensityBandStatus.BoundaryClipped, "Clipped competitor was silently discarded.");
            Require(Dark(200, 200, 20, 20).Status == IntensityBandStatus.BoundaryClipped, "Open end was measured.");
            Require(Dark(101, 99, 101).Status == IntensityBandStatus.InsufficientContrast, "Weak band accepted.");
            Require(Dark(230, 170, 230).Status == IntensityBandStatus.NoBand, "Absent band accepted.");
            Require(IntensityBandLocation.Locate(new double[] { 220, 0, 0, 220 }, false, 110, 30, 3, 4).Status ==
                IntensityBandStatus.WidthOutOfRange, "Width gate ignored.");
        }

        private static void TestRecovery()
        {
            Require(Dark(220, 0, double.NaN, 220).Status == IntensityBandStatus.MissingSample, "Missing sample bridged.");
            try { IntensityBandLocation.Locate(new double[] { 220, 0, 220 }, false, 110, 30, 1, 4, new CancellationToken(true)); }
            catch (OperationCanceledException)
            {
                Require(Dark(200, 0, 200).Status == IntensityBandStatus.Located, "Caller could not recover.");
                return;
            }
            throw new InvalidOperationException("Canceled run returned normally.");
        }
    }
}
