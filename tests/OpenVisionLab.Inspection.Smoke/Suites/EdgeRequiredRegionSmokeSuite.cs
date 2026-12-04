using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using System;
using System.Collections.Generic;
using System.Linq;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class EdgeRequiredRegionSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Edge required region counts all role point-frame pairs and inclusive signed support", Denominators);
            yield return new SmokeCase("Edge required region distinguishes zero features, missing roles and invalid rectangles", EmptyAndInvalid);
            yield return new SmokeCase("Edge required region rejects absent physical regions of a corner-concentrated learned candidate", ConcentratedModel);
        }

        private static void Denominators()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            var cohort = new EdgeFeatureStabilityCohort(model, 1, 1);
            using var pixels = new Mat(18, 18, MatType.CV_8UC1, Scalar.All(70));
            var center = new Point2d(8, 8);
            var flat = tool.EvaluateFeatureSupport(pixels, model, new Point2d(6, 6), 0, 1, false, new Rect(6, 5, 5, 5));
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, flat);
            Ramp(pixels, true, false);
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, tool.EvaluateFeatureSupport(pixels, model, center, 0, 1, false));
            Ramp(pixels, true, true);
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, tool.EvaluateFeatureSupport(pixels, model, center, 0, 1, true));
            Ramp(pixels, false, false);
            cohort.AddFrame(EdgeFeatureFrameRole.Negative, tool.EvaluateFeatureSupport(pixels, model, center, 0, 1, false));
            var report = cohort.Finish();
            // Fixed OVEM order and normals are (0,1):+X, (1,2):+Y, (3,2):-X, (2,3):(.6,.8).
            Require(report.Points.Select(p => p.TemplatePoint).SequenceEqual(new[] { new Point(0, 1), new Point(1, 2), new Point(3, 2), new Point(2, 3) }),
                "The evaluation must use frozen template coordinates.");
            var window = new Rect(0, 1, 2, 2);
            var e = report.EvaluateRegion(window, 3, 1d / 3, .5, 1);
            Require(e.Status == EdgeFeatureRegionStatus.Accepted && e.Accepted && e.Region == window && e.ModelPointCount == 2 &&
                e.PositiveFrameCount == 3 && e.NegativeFrameCount == 1 && e.PositiveSupportedCount == 2 && e.NegativeSupportedCount == 1 &&
                e.PositivePointFrameCount == 6 && e.NegativePointFrameCount == 2 && e.PositiveSupportFraction == 1d / 3 && e.NegativeSupportFraction == .5,
                "Both signed X frames support point 0, and the negative Y frame supports point 1. Equality must pass.");
            Require(e.ModelSha256 == report.ModelSha256 && e.MinimumAlignedCosine == 1 && e.MinimumInterpolatedUnitMagnitude == 1 &&
                e.MinimumPositiveFrames == 3 && e.MinimumPositiveSupportFraction == 1d / 3 && e.MaximumNegativeSupportFraction == .5 && e.MinimumNegativeFrames == 1,
                "Region evidence must retain the model, alignment and admission settings.");
            Require(report.EvaluateRegion(window, 3, .34, .5).Status == EdgeFeatureRegionStatus.LowPositiveSupport &&
                report.EvaluateRegion(window, 3, 1d / 3, .49).Status == EdgeFeatureRegionStatus.ExcessNegativeSupport, "Threshold direction differs from the contract.");
            var overlap = report.EvaluateRegion(new Rect(1, 2, 3, 1), 3, 0, .5);
            Require(overlap.Accepted && overlap.ModelPointCount == 2 && overlap.PositiveSupportedCount == 0 && overlap.NegativeSupportedCount == 1 &&
                overlap.PositivePointFrameCount == 6, "An overlapping region must reuse its shared point and retain half-open Y boundaries.");
            var outside = report.Points[0].Positive; var directionless = report.Points[2].Positive;
            Require(outside.OutsideCount == 1 && directionless.NoDirectionalSupportCount == 1 &&
                report.EvaluateRegion(new Rect(0, 1, 1, 1), 1, 0).PositivePointFrameCount == 3 &&
                report.EvaluateRegion(new Rect(3, 2, 1, 1), 1, 0).PositivePointFrameCount == 3,
                "An outside opportunity and an observed-footprint-without-direction opportunity both remain in the denominator.");
        }

        private static void EmptyAndInvalid()
        {
            using var tool = new EdgeBasedTemplateMatchingTool();
            var model = EdgeFeatureSupportSmokeSuite.Configure(tool, new EdgeBasedTemplateMatchingToolProperty());
            var empty = new EdgeFeatureStabilityCohort(model, .8, .5).Finish();
            var full = new Rect(0, 0, 4, 4);
            Require(empty.TemplateSize == new Size(4, 4), "Bounds come from the frozen raster.");
            var noCohort = empty.EvaluateRegion(full, 1, 0, 1);
            Require(noCohort.Status == EdgeFeatureRegionStatus.InsufficientPositiveFrames && noCohort.ModelPointCount == 4 &&
                noCohort.PositiveSupportFraction == null && noCohort.NegativeSupportFraction == null, "An empty role cannot manufacture a zero-valued observation.");
            var cohort = new EdgeFeatureStabilityCohort(model, .8, .5);
            using var pixels = new Mat(18, 18, MatType.CV_8UC1, Scalar.All(80));
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, tool.EvaluateFeatureSupport(pixels, model, new Point2d(8, 8), 0, 1, false));
            var onlyPositive = cohort.Finish();
            var optional = onlyPositive.EvaluateRegion(full, 1, 0);
            Require(optional.Accepted && optional.PositiveSupportFraction == 0 && optional.NegativeSupportFraction == null &&
                optional.NegativePointFrameCount == 0 && optional.MaximumNegativeSupportFraction == null, "Disabled negative gate cannot imply negative support.");
            Require(onlyPositive.EvaluateRegion(full, 1, 0, 1).Status == EdgeFeatureRegionStatus.InsufficientNegativeFrames &&
                onlyPositive.EvaluateRegion(full, 2, 0).Status == EdgeFeatureRegionStatus.InsufficientPositiveFrames, "A required role needs enough independent frames.");
            var noFeatures = onlyPositive.EvaluateRegion(new Rect(0, 0, 1, 1), 1, 0, 1);
            Require(noFeatures.Status == EdgeFeatureRegionStatus.MissingModelPoints && !noFeatures.Accepted && noFeatures.ModelPointCount == 0 &&
                noFeatures.PositiveFrameCount == 1 && noFeatures.PositivePointFrameCount == 0 && noFeatures.PositiveSupportFraction == null,
                "A region without frozen points cannot be accepted by a zero support threshold.");
            foreach (var invalid in new[] { new Rect(-1, 0, 1, 1), new Rect(0, 0, 0, 1), new Rect(3, 0, 2, 1), new Rect(int.MaxValue, 0, 1, 1) })
                RequireThrows<ArgumentOutOfRangeException>(() => onlyPositive.EvaluateRegion(invalid, 1, 0));
            RequireThrows<ArgumentOutOfRangeException>(() => onlyPositive.EvaluateRegion(full, 0, 0));
            RequireThrows<ArgumentOutOfRangeException>(() => onlyPositive.EvaluateRegion(full, 1, double.NaN));
            RequireThrows<ArgumentOutOfRangeException>(() => onlyPositive.EvaluateRegion(full, 1, 0, 1.01));
            RequireThrows<ArgumentOutOfRangeException>(() => onlyPositive.EvaluateRegion(full, 1, 0, null, 0));
        }

        private static void ConcentratedModel()
        {
            using var raster = new Mat(64, 64, MatType.CV_8UC1, Scalar.All(20));
            Cv2.Rectangle(raster, new Rect(5, 4, 5, 16), Scalar.All(235), -1);
            Cv2.Rectangle(raster, new Rect(5, 15, 14, 5), Scalar.All(235), -1);
            using var tool = new EdgeBasedTemplateMatchingTool();
            tool.SetProperty(new EdgeBasedTemplateMatchingToolProperty());
            tool.SetTemplateImage(raster);
            var model = tool.PrepareLearnedModel("local-corner");
            var cohort = new EdgeFeatureStabilityCohort(model, .8, .5);
            cohort.AddFrame(EdgeFeatureFrameRole.Positive, tool.EvaluateFeatureSupport(raster, model, new Point2d(32, 32), 0, 1, false));
            var report = cohort.Finish();
            var corner = report.EvaluateRegion(new Rect(0, 0, 24, 24), 1, 0.5);
            var right = report.EvaluateRegion(new Rect(24, 0, 40, 32), 1, 0);
            var bottom = report.EvaluateRegion(new Rect(0, 32, 64, 32), 1, 0);
            Require(model.Points.Count > 0 && corner.ModelPointCount == model.Points.Count && corner.Accepted &&
                right.Status == EdgeFeatureRegionStatus.MissingModelPoints && bottom.Status == EdgeFeatureRegionStatus.MissingModelPoints,
                "A self-supported corner cannot establish the other two declared features.");
            Require(right.ModelSha256 == corner.ModelSha256 && bottom.ModelSha256 == corner.ModelSha256 && tool.results.Count == 0,
                "Every report must describe the same artifact without running a detector.");
        }

        private static void Ramp(Mat image, bool horizontal, bool reverse)
        {
            for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                image.Set(y, x, (byte)((reverse ? 210 : 18) + (reverse ? -3 : 3) * (horizontal ? x : y)));
        }
    }
}
