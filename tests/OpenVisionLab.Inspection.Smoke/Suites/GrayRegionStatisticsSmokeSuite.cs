using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Pipeline;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class GrayRegionStatisticsSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Gray region statistics count inclusive thresholds and axis differences on a padded ROI", TestRoi);
            yield return new SmokeCase("Gray region statistics use nearest ranks and omit unsupported axes", TestRanksAndAxes);
            yield return new SmokeCase("Gray region statistics reject invalid frames, ROI and settings with cancellation recovery", TestFailures);
            yield return new SmokeCase("Gray region statistics restore through XML and preserve pipeline metric acceptance", TestPipeline);
        }

        private static void TestRoi()
        {
            using Mat padded = new Mat(8, 11, MatType.CV_8UC1, Scalar.All(137));
            using Mat input = new Mat(padded, new Rect(1, 1, 7, 6));
            byte[,] values = { { 0, 5, 250 }, { 255, 10, 100 } };
            Rect roi = new Rect(2, 2, 3, 2);
            for (int y = 0; y < 2; y++)
                for (int x = 0; x < 3; x++) input.Set(roi.Y + y, roi.X + x, values[y, x]);
            using var tool = new GrayRegionStatisticsTool();
            var config = new GrayRegionStatisticsToolProperty { UseRoi = true, Roi = roi, LowClipThreshold = 5, HighClipThreshold = 250 };
            tool.SetProperty(config);
            config.Roi = new Rect(0, 0, 1, 1);
            using VisionToolResult result = tool.Execute(input);
            GrayRegionStatisticsEvidence e = tool.LatestStatistics;
            Require(result.Success && e != null && e.AppliedRoi == roi && e.PixelCount == 6, "Use the configured rectangle in local input coordinates.");
            Require(e.LowClipThreshold == 5 && e.HighClipThreshold == 250 && e.LowClippedCount == 2 && e.HighClippedCount == 2, "Values 5 and 250 belong to the selected tails.");
            RequireApproximately(e.LowClippedRatio, 2.0 / 6, 1e-12, "Low denominator.");
            RequireApproximately(e.HighClippedRatio, 2.0 / 6, 1e-12, "High denominator.");
            Require(e.P05 == 0 && e.P95 == 255 && e.RobustContrast == 255, "Six-value nearest ranks.");
            Require(e.HorizontalPairCount == 4 && e.VerticalPairCount == 3, "Only pairs entirely within this ROI contribute.");
            RequireApproximately(e.MeanAbsDx.Value, (5 + 245 + 245 + 90) / 4.0, 1e-12, "Horizontal differences from authored pixels.");
            RequireApproximately(e.MeanAbsDy.Value, (255 + 5 + 150) / 3.0, 1e-12, "Vertical differences from authored pixels.");
            Require(result.ResultImage.Size() == input.Size() && input.At<byte>(2, 2) == 0 && input.At<byte>(0, 0) == 137, "Result stays in the full input frame and input pixels survive.");
            input.Set(2, 2, (byte)121);
            using VisionToolResult next = tool.Execute(input);
            Require(next.Success && tool.LatestStatistics.LowClippedCount == 1 && e.LowClippedCount == 2 &&
                result.Metrics["GrayRegion.LowClippedCount"] == 2 && result.ResultImage.At<byte>(2, 2) == 0,
                "Pixel, numeric and managed snapshots survive input mutation and reuse.");
            tool.Dispose();
            Require(e.HorizontalPairCount == 4 && result.ResultImage.At<byte>(0, 0) == 137, "Retained snapshots survive releasing the tool.");
        }

        private static void TestRanksAndAxes()
        {
            using var tool = new GrayRegionStatisticsTool();
            using Mat ramp = new Mat(1, 21, MatType.CV_8UC1);
            for (int x = 0; x < ramp.Cols; x++) ramp.Set(0, x, (byte)x);
            using Mat first20 = new Mat(ramp, new Rect(0, 0, 20, 1));
            using VisionToolResult twenty = tool.Execute(first20);
            Require(twenty.Success && tool.LatestStatistics.P05 == 0 && tool.LatestStatistics.P95 == 18 &&
                tool.LatestStatistics.MeanAbsDx == 1 && tool.LatestStatistics.VerticalPairCount == 0 &&
                tool.LatestStatistics.MeanAbsDy == null && !twenty.Metrics.ContainsKey("GrayRegion.MeanAbsDy"), "Exact 20-pixel nearest ranks and single row.");
            using VisionToolResult twentyOne = tool.Execute(ramp);
            Require(twentyOne.Success && tool.LatestStatistics.P05 == 1 && tool.LatestStatistics.P95 == 19, "Percentile ranks must round upwards for 21 pixels.");
            using Mat column = new Mat(4, 1, MatType.CV_8UC1, Scalar.All(255));
            using VisionToolResult stripe = tool.Execute(column);
            Require(stripe.Success && tool.LatestStatistics.HighClippedRatio == 1 && tool.LatestStatistics.LowClippedRatio == 0 &&
                tool.LatestStatistics.RobustContrast == 0 && tool.LatestStatistics.HorizontalPairCount == 0 &&
                tool.LatestStatistics.MeanAbsDx == null && !stripe.Metrics.ContainsKey("GrayRegion.MeanAbsDx") && tool.LatestStatistics.MeanAbsDy == 0,
                "A known zero change along one axis and absence of any pair on the other must remain distinguishable.");
            using Mat one = new Mat(1, 1, MatType.CV_8UC1, Scalar.All(0));
            using VisionToolResult single = tool.Execute(one);
            Require(single.Success && tool.LatestStatistics.LowClippedRatio == 1 && tool.LatestStatistics.RobustContrast == 0 &&
                !single.Metrics.ContainsKey("GrayRegion.MeanAbsDx") && !single.Metrics.ContainsKey("GrayRegion.MeanAbsDy"), "A one-pixel region has no adjacent differences.");
        }

        private static void TestFailures()
        {
            using var tool = new GrayRegionStatisticsTool();
            using Mat valid = new Mat(3, 4, MatType.CV_8UC1, Scalar.All(30));
            using Mat color = new Mat(3, 4, MatType.CV_8UC3, Scalar.All(30));
            using Mat highBit = new Mat(3, 4, MatType.CV_16UC1, Scalar.All(30));
            using Mat disposed = new Mat(); disposed.Dispose();
            foreach (Mat unsupported in new[] { color, highBit, disposed, null })
            {
                using VisionToolResult failure = tool.Execute(unsupported);
                Require(!failure.Success && failure.ErrorCode == VisionToolErrorCode.InputImageInvalid && tool.LatestStatistics == null, "Do not silently convert invalid inputs.");
            }
            foreach (var roi in new[] { new Rect(-1, 0, 1, 1), new Rect(1, 1, 0, 1), new Rect(int.MaxValue, 1, 1, 1) })
            {
                tool.SetProperty(new GrayRegionStatisticsToolProperty { UseRoi = true, Roi = roi });
                using VisionToolResult failure = tool.Execute(valid);
                Require(!failure.Success && failure.ErrorCode == VisionToolErrorCode.InvalidRoi && failure.Metrics.Count == 0, "Invalid ROI must not be clipped or accepted.");
            }
            foreach (var limits in new[] { (-1, 255), (0, 256), (128, 128), (200, 100) })
            {
                tool.SetProperty(new GrayRegionStatisticsToolProperty { LowClipThreshold = limits.Item1, HighClipThreshold = limits.Item2 });
                using VisionToolResult failure = tool.Execute(valid);
                Require(!failure.Success && failure.ErrorCode == VisionToolErrorCode.InvalidParameter && tool.LatestStatistics == null, "Invalid clipping settings must produce no evidence.");
            }
            tool.SetProperty(new GrayRegionStatisticsToolProperty());
            using VisionToolResult before = tool.Execute(valid);
            GrayRegionStatisticsEvidence retained = tool.LatestStatistics;
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            RequireThrows<OperationCanceledException>(() => tool.Execute(valid, canceled.Token));
            Require(before.Success && tool.LatestStatistics == null && retained.P95 == 30, "Cancellation clears published state and preserves the earlier snapshot.");
            using VisionToolResult recovered = tool.Execute(valid, CancellationToken.None);
            Require(recovered.Success && tool.LatestStatistics.PixelCount == 12, "The same tool can run normally after invalid input and cancellation.");
        }

        private static void TestPipeline()
        {
            var pipeline = new VisionPipeline();
            var step = new VisionPipelineStep
            {
                ToolType = "grayRegionStatistics", InputLayer = "Source", OutputLayer = "Observed", UseAcceptance = true,
                UseAcceptanceMetricMaximum = true, AcceptanceMetricName = "GrayRegion.HighClippedRatio", AcceptanceMetricMaximum = 0.5
            };
            step.Parameters["UseRoi"] = "true"; step.Parameters["Roi"] = "1,0,1,2";
            step.Parameters["LowClipThreshold"] = "5"; step.Parameters["HighClipThreshold"] = "250";
            pipeline.Steps.Add(step);
            VisionPipeline restored = VisionPipelineSerializer.Deserialize(VisionPipelineSerializer.Serialize(pipeline));
            using var factory = (GrayRegionStatisticsTool)VisionPipelineToolFactory.Create(restored.Steps[0]);
            Require(factory.LatestStatistics == null && factory.property.UseRoi && factory.property.Roi == new Rect(1, 0, 1, 2) &&
                factory.property.LowClipThreshold == 5 && factory.property.HighClipThreshold == 250, "Restore configuration without running the tool.");
            Require(VisionPipelineToolFactory.TryGetDescriptor("GrayRegionStatisticsTool", out var descriptor) && descriptor.ToolType == "grayRegionStatistics", "Canonical ID and type alias must agree.");
            using Mat source = new Mat(2, 3, MatType.CV_8UC1, Scalar.All(77));
            source.Set(0, 1, (byte)5); source.Set(1, 1, (byte)250);
            using var context = new VisionPipelineContext();
            context.SetLayer("Source", source);
            using VisionPipelineRunResult observed = new VisionPipelineRuntime().Run(restored, context);
            Require(observed.Success && observed.StepResults[0].ToolResult.Metrics["GrayRegion.MeanAbsDy"] == 245, "The inclusive threshold should satisfy the configured maximum.");
            using Mat published = context.GetLayer("Observed");
            Require(published != null && published.Size() == source.Size() && published.At<byte>(0, 0) == 77 && published.At<byte>(1, 1) == 250, "Output layer must preserve original pixels and extent.");
            restored.Steps[0].OutputLayer = "MissingAxis";
            restored.Steps[0].AcceptanceMetricName = "GrayRegion.MeanAbsDx";
            using VisionPipelineRunResult unsupported = new VisionPipelineRuntime().Run(restored, context);
            Require(!unsupported.Success && unsupported.StepResults[0].ToolResult.Success && context.GetLayer("MissingAxis") == null,
                "An unsupported axis is absent and must not pass a numeric acceptance rule.");
        }
    }
}
