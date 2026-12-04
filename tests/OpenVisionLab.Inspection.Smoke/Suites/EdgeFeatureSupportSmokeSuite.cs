using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class EdgeFeatureSupportSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Edge feature support uses authored signed normals, continuous pose and global source coordinates", TestPoseAndPolarity);
            yield return new SmokeCase("Edge feature support distinguishes outside, flat, threshold equality and mixed gradient neighborhoods", TestGradients);
            yield return new SmokeCase("Edge feature support respects source preprocessing, ROI choice, lifetime and cancellation without altering matching", TestState);
        }

        // Independent wire fixture fixes feature coordinates and directions, rather than reading our expected results back from the sampler.
        // Only the serialized learning settings are taken from the configured tool. The raster placeholders are never used for search.
        internal static EdgeTemplateModelArtifact Authored(string learning, bool reverseFirstNormal = false)
        {
            var points = new[] { (0, 1, reverseFirstNormal ? -1.0 : 1.0, 0.0), (1, 2, 0.0, 1.0), (3, 2, -1.0, 0.0), (2, 3, 0.6, 0.8) };
            using var bytes = new MemoryStream();
            using var output = new BinaryWriter(bytes, Encoding.UTF8, true);
            output.Write(0x4D45564F); output.Write(1);
            foreach (string s in new[] { "gray-canny-sobel-sampled-edges-v1", "authored-support", learning })
            {
                byte[] b = Encoding.UTF8.GetBytes(s); output.Write(b.Length); output.Write(b);
            }
            output.Write(4); output.Write(4); output.Write(1); output.Write(1.5); output.Write(2.0);
            output.Write(4); output.Write(4); output.Write(new byte[16]); output.Write(new byte[16]);
            foreach (var p in points) { output.Write(p.Item1); output.Write(p.Item2); output.Write(p.Item3); output.Write(p.Item4); output.Write(1.0); }
            output.Flush(); output.Write(SHA256.HashData(bytes.ToArray())); output.Flush();
            return EdgeTemplateModelArtifactCodec.Decode(bytes.ToArray());
        }

        internal static EdgeTemplateModelArtifact Configure(EdgeBasedTemplateMatchingTool tool, EdgeBasedTemplateMatchingToolProperty settings)
        {
            using Mat training = EdgePoseRefinementSmokeSuite.CreateTemplate();
            tool.SetProperty(settings); tool.SetTemplateImage(training);
            return Authored(tool.PrepareLearnedModel("settings").LearningParameters);
        }

        private static void TestPoseAndPolarity()
        {
            var roi = new Rect(2, 3, 22, 20);
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = Configure(tool, new EdgeBasedTemplateMatchingToolProperty { USE_ROI = true, CvROI = roi });
            using Mat padded = new Mat(34, 43, MatType.CV_8UC1, Scalar.All(255));
            using Mat source = padded.SubMat(new Rect(2, 3, 29, 28));
            for (int y = 0; y < source.Height; y++)
                for (int x = 0; x < source.Width; x++) source.Set(y, x, (byte)(14 + 3 * x + 2 * y));
            var center = new Point2d(12.25, 12.5);
            foreach (double angle in new[] { 0d, 90d })
            {
                var raw = tool.EvaluateFeatureSupport(source, model, center, angle, 1.5, false);
                var reversed = tool.EvaluateFeatureSupport(source, model, center, angle, 1.5, true);
                var expected = new[] { (0, 1, 1.0, 0.0), (1, 2, 0.0, 1.0), (3, 2, -1.0, 0.0), (2, 3, 0.6, 0.8) };
                Require(raw.Points.Count == 4 && raw.ObservedCount == 4 && raw.ObservedFraction == 1 && raw.SearchRoi == roi &&
                    raw.ModelSourceId == "authored-support" && raw.InputImageSize == source.Size(), "Report identity, frame and counts.");
                double total = 0;
                for (int i = 0; i < expected.Length; i++)
                {
                    var (x, y, nx, ny) = expected[i];
                    double px = x - 2, py = y - 2;
                    double vx = angle == 0 ? nx : ny, vy = angle == 0 ? ny : -nx;
                    double signed = (3 * vx + 2 * vy) / Math.Sqrt(13);
                    total += signed;
                    var p = raw.Points[i];
                    Require(p.PointId == i && p.TemplatePoint == new Point(x, y) && p.Status == EdgeFeatureSupportStatus.Observed, "Frozen base-point identity.");
                    RequireApproximately(p.SourcePoint.X, center.X + 1.5 * (angle == 0 ? px : py), 1e-12, "Global pose x.");
                    RequireApproximately(p.SourcePoint.Y, center.Y + 1.5 * (angle == 0 ? py : -px), 1e-12, "Global pose y.");
                    RequireApproximately(p.InterpolatedUnitMagnitude.Value, 1, 1e-12, "Analytic linear ramp coherent across the cell.");
                    RequireApproximately(p.RawSignedCosine.Value, signed, 1e-12, "Analytic Sobel direction vs authored model normal.");
                    RequireApproximately(reversed.Points[i].RawSignedCosine.Value, signed, 1e-12, "Explicit reversal does not rewrite the raw signed observation.");
                    RequireApproximately(reversed.Points[i].AlignedCosine.Value, -signed, 1e-12, "One reversal sign for all four features.");
                }
                RequireApproximately(raw.MeanRawContribution, total / 4, 1e-12, "All-model denominator.");
                RequireApproximately(reversed.MeanObservedAlignedCosine.Value, -total / 4, 1e-12, "Observed signed mean.");
            }
            Require(tool.results.Count == 0 && tool.imageSource.Empty() && source.At<byte>(4, 3) == 31,
                "Explicit evidence must not search, retain a scene or modify the caller's pixels.");
        }

        private static void TestGradients()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            using var flat = new Mat(18, 18, MatType.CV_8UC1, Scalar.All(70));
            var clipped = tool.EvaluateFeatureSupport(flat, model, new Point2d(6, 6), 0, 1, false, new Rect(6, 5, 5, 5));
            Require(clipped.OutsideCount == 2 && clipped.NoDirectionalSupportCount == 2 && clipped.ObservedCount == 0 &&
                clipped.MeanObservedRawCosine == null && clipped.MeanRawContribution == 0, "Unobserved support uses an explicit count and no observed-only mean.");
            Require(clipped.Points[0].Status == EdgeFeatureSupportStatus.Outside && clipped.Points[0].InterpolatedUnitMagnitude == null &&
                clipped.Points[3].Status == EdgeFeatureSupportStatus.NoDirectionalSupport && clipped.Points[3].InterpolatedUnitMagnitude == 0 &&
                clipped.Points[3].AlignedCosine == null, "Exact left boundary remains in-domain; outside/zero direction are different.");
            using var ridge = new Mat(18, 18, MatType.CV_8UC1, Scalar.All(80));
            // Two bright columns have equal positive and negative Sobel directions at x=6 and x=7.
            for (int y = 0; y < ridge.Height; y++) { ridge.Set(y, 6, (byte)100); ridge.Set(y, 7, (byte)100); }
            var canceledDirection = tool.EvaluateFeatureSupport(ridge, model, new Point2d(8.5, 8), 0, 1, false);
            Require(canceledDirection.Points[0].Status == EdgeFeatureSupportStatus.NoDirectionalSupport &&
                canceledDirection.Points[0].RawSignedCosine == null, "Opposite source normals cancel exactly halfway between pixels.");
            var weaker = tool.EvaluateFeatureSupport(ridge, model, new Point2d(8.25, 8), 0, 1, false);
            RequireApproximately(weaker.Points[0].InterpolatedUnitMagnitude.Value, .5, 1e-12, "Bilinear norm reveals the partly canceled neighborhood.");
            RequireApproximately(weaker.Points[0].RawSignedCosine.Value, 1, 1e-12, "Renormalized signed agreement alone does not express coherence.");
            model = Configure(tool, new EdgeBasedTemplateMatchingToolProperty { MIN_GRADIENT_MAGNITUDE = 8 });
            for (int y = 0; y < ridge.Height; y++)
                for (int x = 0; x < ridge.Width; x++) ridge.Set(y, x, (byte)(40 + x));
            var equal = tool.EvaluateFeatureSupport(ridge, model, new Point2d(8, 8), 0, 1, false);
            Require(equal.NoDirectionalSupportCount == 4 && equal.OutsideCount == 0, "The interior Sobel magnitude is exactly 8; the existing cutoff rejects equality.");
        }

        private static void TestState()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            using var template = EdgePoseRefinementSmokeSuite.CreateTemplate();
            var settings = new EdgeBasedTemplateMatchingToolProperty { SCORE_MIN = 0.6, USE_POSITION_REFINE = true, USE_DRAW_IMAGE = false };
            tool.SetProperty(settings); tool.SetTemplateImage(template);
            var model = tool.PrepareLearnedModel("signed-features-state");
            byte[] original = EdgeTemplateModelArtifactCodec.Encode(model);
            using var scene = new Mat(96, 108, MatType.CV_8UC1, Scalar.All(17));
            using (var target = scene.SubMat(new Rect(23, 17, template.Width, template.Height))) template.CopyTo(target);
            using var result = tool.Execute(scene);
            Require(result.Success && tool.results.Count == 1, "Actual matching must succeed before the standalone evidence call.");
            MatchingResult saved = tool.results[0];
            Mat savedInput = tool.imageSource, savedResult = tool.imageResult;
            var center = new Point2d(template.Width / 2d, template.Height / 2d);
            var independent = tool.EvaluateFeatureSupport(template, model, center, 0, 1, false);
            Require(independent.ObservedCount == model.Points.Count && independent.MeanRawContribution > .99999, "Unmodified taught image at its known identity pose must support its learned signed directions.");
            using var rgb = new Mat();
            Cv2.CvtColor(template, rgb, ColorConversionCodes.GRAY2RGB);
            var rgbResult = tool.EvaluateFeatureSupport(rgb, model, center, 0, 1, false);
            RequireApproximately(rgbResult.MeanRawContribution, independent.MeanRawContribution, 1e-12, "Grayscale-equivalent RGB supports the same artifact.");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            RequireThrows<OperationCanceledException>(() => tool.EvaluateFeatureSupport(template, model, center, 0, 1, false, cancellationToken: cancel.Token));
            RequireThrows<ArgumentOutOfRangeException>(() => tool.EvaluateFeatureSupport(template, model, center, 0, 0, false));
            RequireThrows<ArgumentOutOfRangeException>(() => tool.EvaluateFeatureSupport(template, model, center, double.NaN, 1, false));
            RequireThrows<ArgumentOutOfRangeException>(() => tool.EvaluateFeatureSupport(template, model, center, 0, 1, false, new Rect(-1, 0, 5, 5)));
            settings.USE_MULTI_ROI = true;
            RequireThrows<ArgumentException>(() => tool.EvaluateFeatureSupport(template, model, center, 0, 1, false));
            var selected = tool.EvaluateFeatureSupport(template, model, center, 0, 1, false, new Rect(0, 0, template.Width, template.Height));
            settings.USE_MULTI_ROI = false;
            settings.USE_BITWISENOT = true;
            RequireThrows<ArgumentException>(() => tool.EvaluateFeatureSupport(template, model, center, 0, 1, false));
            settings.USE_BITWISENOT = false;
            Require(ReferenceEquals(saved, tool.results.Single()) && ReferenceEquals(savedInput, tool.imageSource) && ReferenceEquals(savedResult, tool.imageResult) &&
                EdgeTemplateModelArtifactCodec.Encode(model).SequenceEqual(original), "Evidence and errors must preserve actual matching state and exact v1 model bytes.");
            using var recovered = tool.Execute(scene);
            Require(recovered.Success && tool.results.Single().Center == saved.Center && tool.results[0].Score == saved.Score, "Explicit sampling must not change the next detector result.");
            template.SetTo(Scalar.Black);
            tool.Dispose();
            Require(selected.ObservedCount == independent.ObservedCount && independent.MeanObservedRawCosine > .99999, "Evidence survives source mutation and tool disposal.");
        }
    }
}
