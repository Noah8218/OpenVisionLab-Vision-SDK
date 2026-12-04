using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;
using System;
using System.Collections.Generic;
using System.Threading;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class HeightMapBeadProfileSmokeSuite
    {
        private static readonly HeightMapInputRequirements Required = new HeightMapInputRequirements("mm", "um", "leveled");

        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Height map bead profile closed baseline plateau, reversal and mixed units", Plateau);
            yield return new SmokeCase("Height map bead profile fractional crossings and connected twin peaks", Fractional);
            yield return new SmokeCase("Height map bead profile rejects open, separate, absent and interrupted support", Topology);
            yield return new SmokeCase("Height map bead profile unit and frame contract, cancellation and re-use", Contract);
        }

        private static HeightMap3D Map(params double[] h) => new HeightMap3D(1, h.Length, 0, 0, 1, 1, h, "mm", "um", "leveled", "synthetic");
        private static HeightMapBeadProfileResult Measure(params double[] h) =>
            new HeightMapBeadProfileTool().Execute(Map(h), 0, 0, h.Length - 1, 0, h.Length, 0, Required);

        private static void Plateau()
        {
            var map = Map(10, 10, 12, 14, 12, 10, 10);
            foreach (bool reverse in new[] { false, true })
            {
                var result = new HeightMapBeadProfileTool().Execute(map, reverse ? 6 : 0, 0, reverse ? 0 : 6, 0, 7, 10, Required);
                Require(result.Success && result.Width == 4 && result.PeakExcessHeight == 4 && result.ExcessArea == 8,
                    "Closed triangle above elevated baseline must preserve its independently known dimensions in either direction.");
                Require(result.Profile.IntegralUnit == "mm*um" && result.Profile.SourceId == "synthetic" && result.Profile.ValidSegmentCount == 6,
                    "Area units and support provenance must survive measurement.");
            }
        }

        private static void Fractional()
        {
            var triangle = Measure(-2, 2, -2);
            Require(triangle.Success && triangle.Width == 1 && triangle.PeakExcessHeight == 2 && triangle.ExcessArea == 1,
                "The two linear crossings are at one half and three halves.");
            var connected = Measure(0, 2, 1, 3, 0);
            Require(connected.Success && connected.Width == 4 && connected.ExcessArea == 6 && connected.PeakExcessHeight == 3,
                "A valley above baseline leaves one connected interval.");
        }

        private static void Topology()
        {
            Reject(Measure(2, 1, 0), HeightMapBeadProfileStatus.OpenBead);
            Reject(Measure(0, 1, 2), HeightMapBeadProfileStatus.OpenBead);
            Reject(Measure(0, 1, 0, 1, 0), HeightMapBeadProfileStatus.MultipleBeads);
            Reject(Measure(-1, 0, -1), HeightMapBeadProfileStatus.NoBead);
            Reject(Measure(0, 2, double.NaN, 2, 0), HeightMapBeadProfileStatus.InsufficientCoverage);
            var skipped = new HeightMapBeadProfileTool().Execute(Map(0, double.NaN, 2, 1, 0), 0, 0, 4, 0, 3, 0, Required);
            Reject(skipped, HeightMapBeadProfileStatus.InsufficientCoverage);
        }

        private static void Contract()
        {
            var map = Map(0, 2, 0);
            var tool = new HeightMapBeadProfileTool();
            foreach (var wrong in new[] { new HeightMapInputRequirements("um","um","leveled"),
                new HeightMapInputRequirements("mm","mm","leveled"), new HeightMapInputRequirements("mm","um","sensor") })
                Reject(tool.Execute(map, 0, 0, 2, 0, 3, 0, wrong), HeightMapBeadProfileStatus.InputContractMismatch);
            Reject(tool.Execute(map, 0, 0, 3, 0, 3, 0, Required), HeightMapBeadProfileStatus.OutsideGrid);
            Reject(tool.Execute(map, 0, 0, 2, 0, 1, 0, Required), HeightMapBeadProfileStatus.InvalidInput);
            try { tool.Execute(map, 0, 0, 2, 0, 3, 0, Required, new CancellationToken(true)); }
            catch (OperationCanceledException)
            {
                Require(tool.Execute(map, 0, 0, 2, 0, 3, 0, Required).ExcessArea == 2, "Cancellation must permit re-use.");
                return;
            }
            throw new InvalidOperationException("Pre-canceled measurement ran.");
        }

        private static void Reject(HeightMapBeadProfileResult result, HeightMapBeadProfileStatus expected)
        {
            Require(result.Status == expected && !result.Success && !result.Width.HasValue && !result.PeakExcessHeight.HasValue && !result.ExcessArea.HasValue,
                "Expected " + expected + " with no bead dimensions, received " + result.Status);
        }
    }
}
