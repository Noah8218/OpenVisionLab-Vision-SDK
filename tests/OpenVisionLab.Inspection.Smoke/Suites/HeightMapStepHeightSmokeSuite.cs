using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class HeightMapStepHeightSmokeSuite
    {
        private static readonly HeightMapInputRequirements Required = new HeightMapInputRequirements("mm", "um", "leveled-grid");
        private static readonly HeightMapRoi Left = new HeightMapRoi(0, 0, 2, 2);
        private static readonly HeightMapRoi Right = new HeightMapRoi(0, 2, 2, 2);

        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Height map step height independently supported signed plateaus and inclusive coverage", SignedPlateaus);
            yield return new SmokeCase("Height map step height rejects missing coverage per ROI and survives recovery", SeparateSupport);
            yield return new SmokeCase("Height map step height exact unit frame overlap and nonrepresentable difference", Contracts);
            yield return new SmokeCase("Height map step height level precondition and narrow row cancellation", SlopeAndCancellation);
            yield return new SmokeCase("Height map step height preserves finite means after intermediate overflow", OverflowingSum);
        }

        private static void OverflowingSum()
        {
            var tool = new HeightMapRegionStatisticsTool();
            var whole = new HeightGridRegion(0, 0, 1, 2);
            double expected = 1e308 * .5 + 1.2e308 * .5;
            var plateau = tool.ExecuteForMean(1, 2, new[] { 1e308, 1.2e308 }, whole);
            Require(plateau.Mean == expected && double.IsPositiveInfinity(plateau.Sum), "A finite mixed plateau lost its mean.");
            var step = new HeightMapStepHeightTool().Execute(Map(1, 4, 0, 0, 1e308, 1.2e308),
                new HeightMapRoi(0, 0, 1, 2), new HeightMapRoi(0, 2, 1, 2), Required, 2, 1);
            Require(step.Success && step.SignedStepHeight == expected, "Representable height difference was rejected.");
            foreach (double sign in new[] { -1d, 1d })
            {
                double m = sign * double.MaxValue, tiny = sign * double.Epsilon;
                double[] values = { m, tiny * 9, m, double.NaN, -m, -m, 0, 100 };
                var mask = new HeightGridMask(1, 8, new[] { true, true, true, true, true, true, true, false });
                var canceled = tool.ExecuteMasked(1, 8, values, new HeightGridRegion(0, 0, 1, 8), mask);
                Require(canceled.FiniteCellCount == 6 && canceled.MissingCellCount == 1 && canceled.Sum == 9 * tiny &&
                    canceled.Mean == 2 * tiny, "Masked cancellation lost a subnormal or rounded a midpoint incorrectly.");
            }
        }

        private static void SignedPlateaus()
        {
            // The spare column/row lie outside the taught plateaus. Each 2x2 ROI contains one missing observation.
            var map = Map(3, 5, 10, 12, 17, 19, 9000, 14, double.NaN, 21, double.NaN, 9000, 9000, 9000, 9000, 9000, 9000);
            var tool = new HeightMapStepHeightTool();
            var positive = tool.Execute(map, Left, Right, Required, 3, 0.75);
            Require(positive.Status == HeightMapStepHeightStatus.Measured && positive.Success && positive.SignedStepHeight == 7,
                "The signed result is the independently known difference of 19 and 12.");
            Require(positive.Reference.TotalCellCount == 4 && positive.Reference.ValidCellCount == 3 && positive.Reference.MissingCellCount == 1 &&
                positive.Reference.ValidCoverageRatio == .75 && positive.Reference.MeetsCoverageRequirements &&
                positive.Reference.MeanHeight == 12 && positive.Reference.MinimumHeight == 10 && positive.Reference.MaximumHeight == 14,
                "Baseline finite counts, range or mean differ from the authored ROI.");
            Require(positive.Measurement.MeanHeight == 19 && positive.Measurement.ValidCellCount == 3 && positive.Measurement.MissingCellCount == 1 &&
                positive.Measurement.Roi.Column == 2 && positive.Measurement.MeetsCoverageRequirements,
                "Measurement evidence must refer to the distinct adjacent ROI.");
            Require(positive.HeightUnit == "um" && positive.PlanarUnit == "mm" && positive.FrameId == "leveled-grid" && positive.SourceId == "fixture",
                "Scalar and planar identities must travel separately.");
            var reversed = tool.Execute(map, Right, Left, Required, 3, .75);
            Require(reversed.SignedStepHeight == -7 && reversed.Reference.MeanHeight == 19, "Reversing ROI order must reverse the sign.");
        }

        private static void SeparateSupport()
        {
            var tool = new HeightMapStepHeightTool();
            var sparse = Map(2, 4, 10, 10, 15, double.NaN, 10, 10, double.NaN, double.NaN);
            var failed = tool.Execute(sparse, Left, Right, Required, 1, .5);
            Reject(failed, HeightMapStepHeightStatus.InsufficientCoverage);
            Require(failed.Reference.MeetsCoverageRequirements && !failed.Measurement.MeetsCoverageRequirements &&
                failed.Measurement.ValidCellCount == 1 && failed.Measurement.MissingCellCount == 3 &&
                failed.Measurement.ValidCoverageRatio == .25 && failed.Measurement.MeanHeight == 15,
                "Five valid cells out of eight must not conceal missing coverage in the measurement plateau.");
            var countFailed = tool.Execute(sparse, Right, Left, Required, 2, .25);
            Reject(countFailed, HeightMapStepHeightStatus.InsufficientCoverage);
            Require(!countFailed.Reference.MeetsCoverageRequirements && countFailed.Measurement.MeetsCoverageRequirements,
                "Count and coverage gates apply independently of ROI order.");
            var empty = Map(2, 4, double.NaN, double.NaN, 9, 9, double.NaN, double.NaN, 9, 9);
            var missing = tool.Execute(empty, Left, Right, Required, 1, 0);
            Reject(missing, HeightMapStepHeightStatus.InsufficientCoverage);
            Require(missing.Reference.ValidCellCount == 0 && missing.Reference.MissingCellCount == 4 && !missing.Reference.MeanHeight.HasValue &&
                !missing.Reference.MinimumHeight.HasValue && !missing.Reference.MaximumHeight.HasValue, "Entirely missing plateau must have no height values.");
            Require(tool.Execute(sparse, Left, Right, Required, 1, .25).SignedStepHeight == 5, "A subsequent admissible measurement must recover.");
        }

        private static void Contracts()
        {
            var map = Map(2, 4, 1, 1, 2, 2, 1, 1, 2, 2);
            var tool = new HeightMapStepHeightTool();
            foreach (var contract in new[]
            {
                new HeightMapInputRequirements("MM", "um", "leveled-grid"),
                new HeightMapInputRequirements("mm", "mm", "leveled-grid"),
                new HeightMapInputRequirements("mm", "um", "other-frame")
            })
            {
                var rejected = tool.Execute(map, Left, Right, contract, 1, 0);
                Reject(rejected, HeightMapStepHeightStatus.InputContractMismatch);
                Require(rejected.Reference == null && rejected.Measurement == null, "The mismatched input must not be sampled.");
            }
            Reject(tool.Execute(map, Left, Right, null, 1, 0), HeightMapStepHeightStatus.InvalidInput);
            Reject(tool.Execute(map, Left, Right, Required, 0, .5), HeightMapStepHeightStatus.InvalidInput);
            Reject(tool.Execute(map, Left, Right, Required, 1, double.NaN), HeightMapStepHeightStatus.InvalidInput);
            Reject(tool.Execute(map, Left, new HeightMapRoi(0, 1, 2, 2), Required, 1, .5), HeightMapStepHeightStatus.OverlappingRois);
            Reject(tool.Execute(map, Left, new HeightMapRoi(0, int.MaxValue, 1, 2), Required, 1, .5), HeightMapStepHeightStatus.InvalidRoi);

            double huge = double.MaxValue;
            var first = new HeightMapRoi(0, 0, 1, 2); var second = new HeightMapRoi(0, 2, 1, 2);
            var unrepresentable = tool.Execute(Map(1, 4, -huge, -huge, huge, huge), first, second, Required, 1, 1);
            Reject(unrepresentable, HeightMapStepHeightStatus.Unrepresentable);
            Require(unrepresentable.Reference.MeanHeight == -huge && unrepresentable.Measurement.MeanHeight == huge, "Representable constant plateau means must survive difference overflow.");
            Require(tool.Execute(Map(1, 4, huge, huge, huge, huge), first, second, Required, 1, 1).SignedStepHeight == 0, "Equal finite constant plateaus must measure zero.");
        }

        private static void SlopeAndCancellation()
        {
            var tool = new HeightMapStepHeightTool();
            var continuousSlope = Map(2, 6, 100, 102, 104, 106, 108, 110, 100, 102, 104, 106, 108, 110);
            var distant = new HeightMapRoi(0, 4, 2, 2);
            var biased = tool.Execute(continuousSlope, Left, distant, Required, 4, 1);
            Require(biased.SignedStepHeight == 8 && biased.Reference.MinimumHeight == 100 && biased.Reference.MaximumHeight == 102,
                "The declared vertical difference includes the substrate slope if the caller skips leveling.");
            var leveled = Map(2, 6, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100);
            RequireThrows<OperationCanceledException>(() => tool.Execute(leveled, Left, distant, Required, 4, 1, new CancellationToken(true)));
            Require(tool.Execute(leveled, Left, distant, Required, 4, 1).SignedStepHeight == 0, "A leveled flat map must recover with zero signed difference.");

            // Both row-major sample indices are 1 mod 16384. Cancel after reading the first; the next row must observe it.
            using var cancel = new CancellationTokenSource();
            var values = new CancelAfterFirstValue(cancel);
            RequireThrows<OperationCanceledException>(() => new HeightMapRegionStatisticsTool().Execute(2, 16384, values,
                new HeightGridRegion(0, 1, 2, 1), cancel.Token));
            Require(values.Reads == 1, "A narrow nonzero-column ROI must poll cancellation at the next row.");
        }

        private sealed class CancelAfterFirstValue : IReadOnlyList<double>
        {
            private readonly CancellationTokenSource cancellation;
            internal CancelAfterFirstValue(CancellationTokenSource cancellation) => this.cancellation = cancellation;
            internal int Reads { get; private set; }
            public int Count => 2 * 16384;
            public double this[int index]
            {
                get { Reads++; cancellation.Cancel(); return 1; }
            }
            public IEnumerator<double> GetEnumerator() => throw new NotSupportedException();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private static HeightMap3D Map(int rows, int columns, params double[] values) =>
            new HeightMap3D(rows, columns, 31, -7, .5, 1.25, values, "mm", "um", "leveled-grid", "fixture");

        private static void Reject(HeightMapStepHeightResult result, HeightMapStepHeightStatus expected)
        {
            Require(result.Status == expected && !result.Success && !result.SignedStepHeight.HasValue,
                "Expected " + expected + " without a measured step, observed " + result.Status + ".");
        }
    }
}
