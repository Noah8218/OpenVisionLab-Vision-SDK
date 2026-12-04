using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class EdgeFeatureStabilitySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Edge feature stability separates labeled role and observation denominators including signed polarity", TestCohort);
            yield return new SmokeCase("Edge feature stability binds exact OVEM and full decoded rows across encoding, ROI, stride and channels", TestIdentity);
            yield return new SmokeCase("Edge feature stability honors inclusive coherence limits, atomic admission, finalization and cancellation", TestAdmission);
        }

        private static void FillRamp(Mat target, bool acrossX, bool reverse)
        {
            for (int y = 0; y < target.Height; y++)
                for (int x = 0; x < target.Width; x++)
                    target.Set(y, x, (byte)((reverse ? 210 : 18) + (reverse ? -3 : 3) * (acrossX ? x : y)));
        }

        private static void TestCohort()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            var cohort = new EdgeFeatureStabilityCohort(model, 1, 1);
            using var image = new Mat(18, 18, MatType.CV_8UC1, Scalar.All(70));
            var center = new Point2d(8, 8);
            var flat = tool.EvaluateFeatureSupport(image, model, new Point2d(6, 6), 0, 1, false, new Rect(6, 5, 5, 5));
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, flat);
            FillRamp(image, true, false);
            var forward = tool.EvaluateFeatureSupport(image, model, center, 0, 1, false);
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, forward);
            FillRamp(image, true, true);
            var reversed = tool.EvaluateFeatureSupport(image, model, center, 0, 1, true);
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, reversed);
            FillRamp(image, false, false);
            var vertical = tool.EvaluateFeatureSupport(image, model, center, 0, 1, false);
            cohort.AddFrame(EdgeFeatureFrameRole.Negative, vertical);
            var report = cohort.Finish();
            Require(report.Points.Count == 4 && report.PositiveFrameCount == 3 && report.NegativeFrameCount == 1 &&
                report.FrameRoles.Count == 4 && report.FrameRoles[vertical.DecodedFrameSha256] == EdgeFeatureFrameRole.Negative, "Every decoded frame needs one role.");
            var first = report.Points[0].Positive;
            Require(report.Points[0].PointId == 0 && report.Points[0].TemplatePoint == new Point(0, 1) &&
                first.FrameCount == 3 && first.ObservedCount == 2 && first.OutsideCount == 1 && first.NoDirectionalSupportCount == 0 &&
                first.SupportedCount == 2 && first.AgreementFraction == 1, "Outside positive frames stay in the role denominator, not the observed denominator.");
            RequireApproximately(first.SupportedFraction.Value, 2d / 3, 1e-12, "Total positive role fraction.");
            RequireApproximately(first.ObservedFraction.Value, 2d / 3, 1e-12, "Observed positive role fraction.");
            RequireApproximately(first.MeanObservedRawCosine.Value, 0, 1e-12, "Raw means retain opposite gradient signs.");
            RequireApproximately(first.MeanObservedAlignedCosine.Value, 1, 1e-12, "Global polarity choice is applied per frame.");
            var third = report.Points[2].Positive;
            Require(third.OutsideCount == 0 && third.NoDirectionalSupportCount == 1 && third.ObservedCount == 2 && third.SupportedCount == 0,
                "No source direction and anti-aligned observations have distinct counts.");
            Require(report.Points[0].Negative.AgreementFraction == 0 && report.Points[1].Negative.AgreementFraction == 1 &&
                report.Points[1].Negative.MeanObservedRawCosine == 1, "Negative samples can support a feature at the supplied hypothesis.");
            Require(tool.results.Count == 0 && tool.imageSource.Empty(), "Streaming a training cohort must not run detection or update its model.");
            Require(ReferenceEquals(report, cohort.Finish()), "The finalized report is stable.");
            RequireThrows<NotSupportedException>(() => ((IList<EdgeFeatureStabilityPoint>)report.Points)[0] = default);
            RequireThrows<NotSupportedException>(() => ((IDictionary<string, EdgeFeatureFrameRole>)report.FrameRoles).Clear());
        }

        private static void TestIdentity()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            var other = EdgeFeatureSupportSmokeSuite.Authored(model.LearningParameters, true);
            var center = new Point2d(8, 8);
            using var padded = new Mat(23, 27, MatType.CV_8UC1, Scalar.All(201));
            using var view = padded.SubMat(new Rect(2, 3, 18, 18));
            FillRamp(view, true, false);
            var evidence = tool.EvaluateFeatureSupport(view, model, center, 0, 1, false);
            var wrong = tool.EvaluateFeatureSupport(view, other, center, 0, 1, false);
            Require(model.SourceId == other.SourceId && wrong.Points.Select(p => p.TemplatePoint).SequenceEqual(evidence.Points.Select(p => p.TemplatePoint)) &&
                wrong.ModelSha256 != evidence.ModelSha256, "A changed gradient direction must invalidate model identity even with identical ID, pixels and point order.");
            Require(evidence.ModelSha256 == Convert.ToHexString(SHA256.HashData(EdgeTemplateModelArtifactCodec.Encode(model))), "Model identity covers the complete frozen OVEM.");
            // Literal dimensions/channel bytes are independent of the encoder used by the production method.
            var hashInput = Encoding.ASCII.GetBytes("OVL-EdgeFeatureSupport:decoded-u8:v1\0").Concat(new byte[] { 18,0,0,0,18,0,0,0,1,0,0,0 })
                .Concat(Enumerable.Range(0, 18).SelectMany(y => Enumerable.Range(0, 18).Select(x => (byte)(18 + 3*x)))).ToArray();
            Require(evidence.DecodedFrameSha256 == Convert.ToHexString(SHA256.HashData(hashInput)), "Use all decoded rows, no parent padding or file metadata.");
            using var packed = view.Clone();
            using var pngData = new MemoryStream(packed.ToBytes(".png")); using var bmpData = new MemoryStream(packed.ToBytes(".bmp"));
            using var png = Mat.FromStream(pngData, ImreadModes.Unchanged);
            using var bmp = Mat.FromStream(bmpData, ImreadModes.Unchanged);
            var a = tool.EvaluateFeatureSupport(png, model, center, 0, 1, false, new Rect(2, 2, 12, 12));
            var b = tool.EvaluateFeatureSupport(bmp, model, center, 15, 1, true);
            Require(a.DecodedFrameSha256 == evidence.DecodedFrameSha256 && b.DecodedFrameSha256 == evidence.DecodedFrameSha256,
                "Packing, file encoding, search region, angle and polarity may not turn one decoded frame into more observations.");
            using var rgb = new Mat(); Cv2.CvtColor(packed, rgb, ColorConversionCodes.GRAY2RGB);
            var color = tool.EvaluateFeatureSupport(rgb, model, center, 0, 1, false);
            Require(color.DecodedFrameSha256 != a.DecodedFrameSha256, "Encoded source channel count and raw bytes distinguish grayscale-equivalent RGB.");
            var cohort = new EdgeFeatureStabilityCohort(model, 0.5, 0.5);
            RequireThrows<ArgumentException>(() => cohort.AddFrame(EdgeFeatureFrameRole.Positive, wrong));
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, a);
            RequireThrows<ArgumentException>(() => cohort.AddFrame(EdgeFeatureFrameRole.Positive, evidence));
            RequireThrows<ArgumentException>(() => cohort.AddFrame(EdgeFeatureFrameRole.Negative, b));
            var copyModel = EdgeTemplateModelArtifactCodec.Decode(EdgeTemplateModelArtifactCodec.Encode(model));
            packed.Set(0, 0, (byte)77); // Outside the explicit ROI: feature measurements stay the same but the full decoded frame changes.
            var distinct = tool.EvaluateFeatureSupport(packed, copyModel, center, 0, 1, false, new Rect(2, 2, 12, 12));
            Require(distinct.DecodedFrameSha256 != a.DecodedFrameSha256 && distinct.ModelSha256 == a.ModelSha256, "Exact model round trip and full-frame identity.");
            cohort.AddFrame(EdgeFeatureFrameRole.Negative, distinct);
            var report = cohort.Finish();
            Require(report.FrameRoles.Count == 2 && report.PositiveFrameCount == 1 && report.NegativeFrameCount == 1, "Rejected admissions cannot reserve a frame ID.");
        }

        private static void TestAdmission()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            using var ridge = new Mat(18, 18, MatType.CV_8UC1, Scalar.All(80));
            for (int y = 0; y < ridge.Height; y++) { ridge.Set(y, 6, (byte)100); ridge.Set(y, 7, (byte)100); }
            var evidence = tool.EvaluateFeatureSupport(ridge, model, new Point2d(8.25, 8), 0, 1, false);
            RequireThrows<ArgumentOutOfRangeException>(() => _ = new EdgeFeatureStabilityCohort(model, double.NaN, 0));
            RequireThrows<ArgumentOutOfRangeException>(() => _ = new EdgeFeatureStabilityCohort(model, 0, 1.01));
            var strict = new EdgeFeatureStabilityCohort(model, 1, 0.51);
            var inclusive = new EdgeFeatureStabilityCohort(model, 1, 0.5);
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            RequireThrows<OperationCanceledException>(() => inclusive.AddFrame(EdgeFeatureFrameRole.Positive, evidence, canceled.Token));
            RequireThrows<OperationCanceledException>(() => inclusive.Finish(canceled.Token));
            RequireThrows<ArgumentOutOfRangeException>(() => inclusive.AddFrame((EdgeFeatureFrameRole)9, evidence));
            strict.AddFrame(EdgeFeatureFrameRole.Positive, evidence); inclusive.AddFrame(EdgeFeatureFrameRole.Positive, evidence);
            var weak = strict.Finish().Points[0].Positive; var accepted = inclusive.Finish().Points[0];
            Require(weak.ObservedCount == 1 && weak.SupportedCount == 0 && accepted.Positive.SupportedCount == 1 &&
                accepted.Positive.MeanObservedRawCosine == 1, "An interpolated unit magnitude of 0.5 must pass equality and fail a higher required coherence.");
            Require(accepted.Negative.FrameCount == 0 && accepted.Negative.AgreementFraction == null && accepted.Negative.SupportedFraction == null &&
                accepted.Negative.MeanObservedAlignedCosine == null && accepted.Negative.ObservedFraction == null, "A missing role has no measured fraction or mean.");
            RequireThrows<InvalidOperationException>(() => inclusive.AddFrame(EdgeFeatureFrameRole.Negative, evidence));

            var concurrent = new EdgeFeatureStabilityCohort(model, 0, 0);
            int duplicate = 0;
            Parallel.ForEach(new[] { EdgeFeatureFrameRole.Positive, EdgeFeatureFrameRole.Negative }, role =>
            {
                try { concurrent.AddFrame(role, evidence); }
                catch (ArgumentException) { Interlocked.Increment(ref duplicate); }
            });
            var result = concurrent.Finish();
            Require(duplicate == 1 && result.FrameRoles.Count == 1 && result.PositiveFrameCount + result.NegativeFrameCount == 1, "Concurrent duplicate roles may admit only one frame.");
        }
    }
}
