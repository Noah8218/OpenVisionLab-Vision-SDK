using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class HeightMapLineProfileSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Height map line profile bilinear node, edge and physical units", PhysicalSample);
            yield return new SmokeCase("Height map line profile slope, crossings, length and positive integral", SlopedLine);
            yield return new SmokeCase("Height map line profile level vertices, plateaus and touches", EqualLevels);
            yield return new SmokeCase("Height map line profile missing support and explicit partial measurements", MissingIntervals);
            yield return new SmokeCase("Height map line profile sparse stations cannot bridge missing grid cells", SparseGridSupport);
            yield return new SmokeCase("Height map line profile bounded input, numerical limits and cancellation", Rejection);
        }

        private static void PhysicalSample()
        {
            var map = HeightMap3D.FromArray(new double[,] { { 1, 5, 9 }, { 10, 14, double.NaN } }, -4, 11, 2, 3, "mm", "um", "fixture", "grid-1");
            var tool = new HeightMapLineProfileTool();
            var point = tool.Sample(map, -3, 11.75);
            Require(point.Status == HeightMapProfileSampleStatus.Measured && point.X == -3 && point.Y == 11.75 &&
                point.PlanarUnit == "mm" && point.HeightUnit == "um" && point.FrameId == "fixture" && point.SourceId == "grid-1",
                "Standalone observation lost its physical input identity.");
            RequireApproximately(point.Height, 5.25, 1e-14, "Anisotropic quarter-row/half-column bilinear interpolation.");
            Require(tool.Sample(map, -2, 14).Height == 14 && tool.Sample(map, -1, 11).Height == 7,
                "Exact node and exact grid line must ignore zero-weight missing neighbors.");
            var missing = tool.Sample(map, -1, 12.5);
            Require(missing.Status == HeightMapProfileSampleStatus.MissingHeight && double.IsNaN(missing.Height),
                "Positive-weight NaN must reject the interpolation.");
            Require(tool.Sample(map, 0, 11).Height == 9 && tool.Sample(map, 0.001, 11).Status == HeightMapProfileSampleStatus.OutsideGrid,
                "Last node is valid; extrapolation beyond it is prohibited.");
            var saddle = HeightMap3D.FromArray(new double[,] { { 0, 0 }, { 0, 8 } }, 0, 0, 1, 2, "mm", "um", "f");
            RequireApproximately(tool.Sample(saddle, 0.25, 1.5).Height, 1.5, 1e-14, "Mixed XY term must use bilinear weights.");
        }

        private static void SlopedLine()
        {
            var map = HeightMap3D.FromArray(new double[,] { { -2, 2, 6 }, { 1, 5, 9 } }, -4, 2, 2, 3, "mm", "um", "fixture", "grid-2");
            var tool = new HeightMapLineProfileTool();
            var r = tool.Execute(map, -4, 2, 0, 5, 3, 3.5);
            Require(r.Status == HeightMapLineProfileStatus.Measured && r.Success && r.ValidSampleCount == 3 && r.ValidSegmentCount == 2 &&
                r.SupportedSegments.All(b => b) && r.CoverageRatio == 1 && r.PlanarUnit == "mm" && r.HeightUnit == "um" && r.IntegralUnit == "mm*um" &&
                r.FrameId == "fixture" && r.SourceId == "grid-2", "Full profile status, units, provenance and support.");
            Require(r.Samples.Select(s => s.Height).SequenceEqual(new[] { -2D, 3.5, 9D }) &&
                r.Samples.Select(s => s.Distance).SequenceEqual(new[] { 0D, 2.5, 5D }), "Uniform endpoint-inclusive directed stations.");
            RequireApproximately(r.CoveredLength, 5, 1e-14, "3-4-5 line length must be in planar units.");
            RequireApproximately(r.LengthAboveLevel.Value, 2.5, 1e-14, "Above-level length.");
            RequireApproximately(r.PositiveExcessIntegral.Value, 6.875, 1e-14, "Triangle excess in mm times um.");
            var event1 = r.Crossings.Single();
            Require(event1.Distance == 2.5 && event1.X == -2 && event1.Y == 3.5 && event1.Direction == HeightMapCrossingDirection.Rising,
                "Vertex crossing is reported exactly once in source coordinates.");
            var reverse = tool.Execute(map, 0, 5, -4, 2, 2, 3.5);
            Require(reverse.Crossings.Single().Direction == HeightMapCrossingDirection.Falling && reverse.Samples[0].Height == 9,
                "Crossing direction must follow travel and reverse with the scan.");
            RequireApproximately(reverse.PositiveExcessIntegral.Value, 6.875, 1e-14, "Reversing the segment must preserve supported positive integral.");

            var ramp = Row(-1, 3, 1);
            var integral = tool.Execute(ramp, 0, 0, 2, 0, 3, 0);
            RequireApproximately(integral.Crossings.Single().Distance, 0.25, 0, "Non-vertex fractional crossing.");
            RequireApproximately(integral.LengthAboveLevel.Value, 1.75, 0, "Clipped positive interval plus a full positive interval.");
            RequireApproximately(integral.PositiveExcessIntegral.Value, 3.125, 0, "Clipped triangle plus all-positive trapezoid.");
        }

        private static void EqualLevels()
        {
            var tool = new HeightMapLineProfileTool();
            var map = Row(-2, 0, 0, 3, 0, -2);
            var r = tool.Execute(map, 0, 0, 5, 0, 6, 0);
            Require(r.Crossings.Count == 2 && r.Crossings[0].Direction == HeightMapCrossingDirection.Rising &&
                r.Crossings[0].Distance == 1 && r.Crossings[0].PlateauEndDistance == 2 && r.Crossings[1].Direction == HeightMapCrossingDirection.Falling &&
                r.Crossings[1].Distance == 4 && r.Crossings[1].PlateauEndDistance == 4, "Bracketed plateau/vertex crossing convention.");
            Require(r.LengthAboveLevel == 2 && r.PositiveExcessIntegral == 3, "Level-equal plateau contributes zero excess and zero above-length.");
            var reversed = tool.Execute(map, 5, 0, 0, 0, 6, 0);
            Require(reversed.Crossings.Count == 2 && reversed.Crossings[1].Distance == 3 &&
                reversed.Crossings[1].PlateauEndDistance == 4 && reversed.Crossings[1].X == 2 && reversed.Crossings[1].Direction == HeightMapCrossingDirection.Falling,
                "Plateau entry follows the directed path, including in reverse.");
            var touch = tool.Execute(Row(0, -1, 0, -1, 0), 0, 0, 4, 0, 5, 0);
            Require(touch.Success && touch.Crossings.Count == 0 && touch.LengthAboveLevel == 0 && touch.PositiveExcessIntegral == 0,
                "Unbracketed level endpoints and same-sign touches are not directed crossings.");
            var flat = tool.Execute(Row(2, 2, 2), 0, 0, 2, 0, 3, 2);
            Require(flat.Success && flat.CoverageRatio == 1 && flat.Crossings.Count == 0 && flat.PositiveExcessIntegral == 0,
                "A valid all-level profile differs from missing support.");
        }

        private static void MissingIntervals()
        {
            var tool = new HeightMapLineProfileTool();
            var map = Row(-1, 1, double.NaN, -1, 1);
            var strict = tool.Execute(map, 0, 0, 4, 0, 5, 0);
            Require(!strict.Success && strict.Status == HeightMapLineProfileStatus.InsufficientCoverage && strict.ValidSampleCount == 4 &&
                strict.ValidSegmentCount == 2 && strict.CoveredLength == 2 && !strict.LengthAboveLevel.HasValue &&
                !strict.PositiveExcessIntegral.HasValue && strict.Crossings.Count == 0, "Default policy rejects incomplete coverage while retaining support evidence.");
            var partial = tool.Execute(map, 0, 0, 4, 0, 5, 0, true);
            Require(partial.Status == HeightMapLineProfileStatus.PartialCoverage && partial.Success && partial.CoverageRatio == 0.5 &&
                partial.SupportedSegments.SequenceEqual(new[] { true, false, false, true }) && partial.Crossings.Count == 2 &&
                partial.Crossings.All(c => c.Direction == HeightMapCrossingDirection.Rising) &&
                partial.LengthAboveLevel == 1 && partial.PositiveExcessIntegral == 0.5, "No crossing or positive area may bridge a missing interval.");
            var none = tool.Execute(Row(double.NaN, double.NaN, double.NaN), 0, 0, 2, 0, 3, 0, true);
            Require(!none.Success && none.ValidSegmentCount == 0 && none.CoveredLength == 0 && !none.LengthAboveLevel.HasValue &&
                !none.PositiveExcessIntegral.HasValue, "Empty support must not give false zero measurements.");
        }

        private static void SparseGridSupport()
        {
            var tool = new HeightMapLineProfileTool();
            var map = Row(1, double.NaN, 1);
            foreach (bool partial in new[] { false, true })
            {
                var r = tool.Execute(map, 0, 0, 2, 0, 2, 0, partial);
                Require(r.ValidSampleCount == 2 && r.ValidSegmentCount == 0 && r.Status == HeightMapLineProfileStatus.InsufficientCoverage &&
                    !r.PositiveExcessIntegral.HasValue && !r.LengthAboveLevel.HasValue && r.Crossings.Count == 0,
                    "Finite endpoints cannot bridge an unsampled missing grid node.");
            }
            var nodal = HeightMap3D.FromArray(new[,] { { 0D, 1, 2 }, { double.NaN, double.NaN, double.NaN } }, 0, 0, 1, 1, "mm", "um", "f");
            var line = tool.Execute(nodal, 2, 0, 0, 0, 2, 1);
            Require(line.Success && line.Crossings.Single().Direction == HeightMapCrossingDirection.Falling && line.PositiveExcessIntegral == 0.5,
                "A reverse scan exactly along a grid line does not rely on either adjoining row.");
            var diagonal = HeightMap3D.FromArray(new[,] { { -1D, 1, double.NaN }, { 1D, 1, 1 }, { double.NaN, 1, 3 } }, 0, 0, 1, 2, "mm", "um", "f");
            var valid = tool.Execute(diagonal, 0, 0, 2, 4, 2, 0);
            Require(valid.Success && valid.ValidSegmentCount == 1 && valid.Crossings.Count == 1, "Touching a grid corner does not visit the two off-diagonal cells.");
            var interior = HeightMap3D.FromArray(new[,] { { -1D, double.NaN }, { 1D, 3 } }, 0, 0, 1, 1, "mm", "um", "f");
            var blocked = tool.Execute(interior, 0, 0, 1, 1, 2, 0, true);
            Require(!blocked.Success && blocked.ValidSampleCount == 2 && blocked.ValidSegmentCount == 0 && blocked.Crossings.Count == 0,
                "Interior missing bilinear support invalidates a diagonal interval even when both observed corner heights are finite.");
        }

        private static void Rejection()
        {
            var tool = new HeightMapLineProfileTool();
            var map = Row(0, 1);
            Require(tool.Execute(map, 2, 0, 3, 0, 2, 0, true).Status == HeightMapLineProfileStatus.OutsideGrid &&
                tool.Execute(map, -1, 0, 1, 0, 2, 0, true).Status == HeightMapLineProfileStatus.OutsideGrid,
                "Outside endpoints cannot request extrapolation, even in partial mode.");
            Require(tool.Execute(map, 0, 0, 0, 0, 2, 0).Status == HeightMapLineProfileStatus.InvalidInput &&
                tool.Execute(map, 0, 0, 1, 0, 1, 0).Status == HeightMapLineProfileStatus.InvalidInput &&
                tool.Execute(map, 0, 0, 1, 0, HeightMapLineProfileTool.MaximumSampleCount + 1, 0).Status == HeightMapLineProfileStatus.InvalidInput,
                "Coincident or unbounded sampling requests must reject before allocation.");
            Require(tool.Sample(map, double.NaN, 0).Status == HeightMapProfileSampleStatus.InvalidInput, "Reject nonfinite XY.");
            var collapsed = new HeightMap3D(1, 2, 1e20, 0, 1, 1, new[] { 1D, 2 });
            Require(tool.Sample(collapsed, 1e20, 0).Status == HeightMapProfileSampleStatus.Unrepresentable,
                "Rounded coincident grid nodes must not invent an exact sample identity.");
            var overflow = new HeightMap3D(2, 2, 0, 0, 1.4e308, 1.4e308, new double[4]);
            Require(tool.Execute(overflow, 0, 0, 1.4e308, 1.4e308, 2, 0).Status == HeightMapLineProfileStatus.Unrepresentable,
                "A physical distance beyond binary64 cannot be published.");
            var hugeArea = new HeightMap3D(1, 2, 0, 0, 10, 1, new[] { double.MaxValue, double.MaxValue });
            var invalid = tool.Execute(hugeArea, 0, 0, 10, 0, 2, 0);
            Require(!invalid.Success && invalid.Status == HeightMapLineProfileStatus.Unrepresentable && !invalid.PositiveExcessIntegral.HasValue,
                "Never return infinite integrated excess as a measurement.");
            var token = new CancellationToken(true);
            RequireThrows<OperationCanceledException>(() => tool.Sample(map, 0, 0, token));
            RequireThrows<OperationCanceledException>(() => tool.Execute(map, 0, 0, 1, 0, 2, 0, false, token));
        }

        private static HeightMap3D Row(params double[] heights) =>
            new HeightMap3D(1, heights.Length, 0, 0, 1, 1, heights, "mm", "um", "line", "row");
    }
}
