using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class EdgeJointSupportSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Edge joint support separates marginal support from same-frame coexistence", Coexistence);
            yield return new SmokeCase("Edge joint support validates model, overlaps, identities and cancellation", Validation);
        }

        private static EdgeFeatureSupportEvidence Observe(EdgeBasedTemplateMatchingTool tool, EdgeTemplateModelArtifact model, int dx, int dy)
        {
            using var image = new Mat(24, 24, MatType.CV_8UC1);
            for (int y = 0; y < image.Rows; y++)
            for (int x = 0; x < image.Cols; x++) image.Set(y, x, (byte)(20 + dx * x + dy * y));
            return tool.EvaluateFeatureSupport(image, model, new Point2d(12, 12), 0, 1, false);
        }

        private static KeyValuePair<EdgeFeatureFrameRole, EdgeFeatureSupportEvidence> Frame(EdgeFeatureSupportEvidence e,
            EdgeFeatureFrameRole role = EdgeFeatureFrameRole.Positive) => new KeyValuePair<EdgeFeatureFrameRole, EdgeFeatureSupportEvidence>(role, e);

        private static void Coexistence()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            var regions = new[] { new Rect(0, 1, 1, 1), new Rect(1, 2, 1, 1) };
            var alternating = new[] { Frame(Observe(tool, model, 3, 0)), Frame(Observe(tool, model, 0, 3)),
                Frame(Observe(tool, model, 3, 3), EdgeFeatureFrameRole.Negative) };
            var joint = EdgeFeatureJointSupport.Evaluate(model, regions, alternating, .7, .9, 1);
            foreach (Rect r in regions)
                Require(joint.Cohort.EvaluateRegion(r, 2, .5).Accepted, "Both separate regions should meet the marginal threshold.");
            Require(joint.PositiveJointFrames == 0 && joint.PositiveJointFraction == 0 && joint.NegativeJointFrames == 1 &&
                joint.NegativeJointFraction == 1 && joint.RegionPointCounts.SequenceEqual(new[] { 1, 1 }), "Wrong joint denominator.");
            Require(joint.Frames[0].SupportedPointCounts.SequenceEqual(new[] { 1, 0 }) &&
                joint.Frames[1].SupportedPointCounts.SequenceEqual(new[] { 0, 1 }) && joint.Frames[2].AllRegionsSupported,
                "Required regions were pooled across poses.");
            regions[0] = new Rect();
            Require(joint.Regions[0].Width == 1 && tool.results.Count == 0, "Result changed with caller input or changed detector state.");
        }

        private static void Validation()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            var observed = Observe(tool, model, 3, 3);
            var frame = Frame(observed);
            var full = new Rect(0, 0, 4, 4);
            var regions = new[] { full, new Rect(0, 1, 1, 1), new Rect(0, 0, 1, 1) };
            var report = EdgeFeatureJointSupport.Evaluate(model, regions, new[] { frame }, .7, .9, .5);
            Require(report.RegionPointCounts.SequenceEqual(new[] { 4, 1, 0 }) && report.Frames[0].SupportedPointCounts.SequenceEqual(new[] { 3, 1, 0 }) &&
                report.PositiveJointFrames == 0 && report.NegativeJointFraction == null, "Overlap, empty or absent-role evidence differs.");
            RequireThrows<ArgumentException>(() => EdgeFeatureJointSupport.Evaluate(model, regions,
                new[] { frame, Frame(observed, EdgeFeatureFrameRole.Negative) }, .7, .9, .5));
            var foreign = tool.PrepareLearnedModel("different-frozen-template");
            RequireThrows<ArgumentException>(() => EdgeFeatureJointSupport.Evaluate(foreign, new[] { full }, new[] { frame }, .7, .9, .5));
            RequireThrows<ArgumentOutOfRangeException>(() => EdgeFeatureJointSupport.Evaluate(model,
                new[] { new Rect(3, 0, int.MaxValue, 1) }, new[] { frame }, .7, .9, .5));
            RequireThrows<OperationCanceledException>(() => EdgeFeatureJointSupport.Evaluate(model, regions, new[] { frame }, .7, .9, .5, new CancellationToken(true)));
            var empty = EdgeFeatureJointSupport.Evaluate(model, regions, Array.Empty<KeyValuePair<EdgeFeatureFrameRole, EdgeFeatureSupportEvidence>>(), .7, .9, .5);
            Require(empty.PositiveJointFraction == null && empty.NegativeJointFraction == null, "Empty roles have no measured fraction.");
        }
    }
}
