using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Blob;
using OpenVisionLab.Vision2D.Pipeline;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class BlobShapeGateSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Blob shape gate occupancy and range priority", OccupancyAndRanges);
            yield return new SmokeCase("Blob shape gate rotated point moments and singleton", PointMoments);
            yield return new SmokeCase("Blob shape gate old XML, new XML and invalid range recovery", PersistenceAndRecovery);
            yield return new SmokeCase("Blob shape gate preserves translated asymmetric legacy angle and custom property", LegacyMoments);
        }

        private static void OccupancyAndRanges()
        {
            using Mat image = new Mat(12, 32, MatType.CV_8UC1, Scalar.Black);
            Cv2.Rectangle(image, new Rect(2, 2, 5, 5), Scalar.White, Cv2.FILLED);
            Cv2.Rectangle(image, new Rect(12, 2, 5, 5), Scalar.White, 1);
            foreach (Point p in new[] { new Point(22, 2), new Point(23, 2), new Point(24, 2), new Point(22, 3), new Point(22, 4) })
                image.Set(p.Y, p.X, (byte)255);
            var settings = new BlobToolProperty { MIN_AREA = 1 };
            using var tool = new BlobTool();
            tool.SetProperty(settings);
            using (var result = tool.Execute(image))
            {
                Require(result.Success && tool.candidates.Count == 3 && tool.candidates.All(c => c.Accepted), "Default Blob shape gates must be disabled.");
                double[] fills = { 1, 16D / 25, 5D / 9 };
                for (int i = 0; i < fills.Length; i++)
                {
                    RequireApproximately(tool.candidates[i].FillFraction.Value, fills[i], 0, "Incorrect occupancy.");
                    RequireApproximately(tool.results[i].FillFraction.Value, fills[i], 0, "Legacy-list observation lost occupancy.");
                }
                RequireApproximately(tool.candidates[0].Eccentricity.Value, 0, 0, "Solid square is isotropic.");
                RequireApproximately(tool.candidates[1].Eccentricity.Value, 0, 0, "Symmetric ring is isotropic.");
                RequireApproximately(tool.candidates[2].Eccentricity.Value, Math.Sqrt(0.72D), 1e-14, "Asymmetric L has the wrong covariance eccentricity.");
                Require(tool.candidates.All(c => !c.AppliedLimits.MinimumFillFraction.HasValue && !c.AppliedLimits.MinimumEccentricity.HasValue),
                    "Disabled shape thresholds must be absent from the candidate snapshot.");
            }

            settings.FillFractionGateEnabled = true;
            settings.MinimumFillFraction = settings.MaximumFillFraction = 16D / 25;
            using (var result = tool.Execute(image))
            {
                Require(result.Success && tool.results.Count == 3, "Opt-in candidate gates must preserve the legacy area-filtered results.");
                Require(tool.candidates.Select(c => c.RejectReasonCode).SequenceEqual(new[] {
                    VisionObjectCandidateRejectReasonCode.FillFractionAboveMaximum, VisionObjectCandidateRejectReasonCode.None,
                    VisionObjectCandidateRejectReasonCode.FillFractionBelowMinimum }), "Inclusive fill range or candidate order changed.");
                var applied = tool.candidates[1].AppliedLimits;
                settings.MinimumFillFraction = 0;
                Require(applied.MinimumFillFraction == 16D / 25 && applied.MaximumFillFraction == 16D / 25, "Candidate limits must snapshot the executed recipe.");
            }
            settings.CvMASKS.Add(new Rect(1, 1, 7, 7));
            settings.MIN_AREA = 6;
            settings.MAX_WIDTH = 4;
            using (var result = tool.Execute(image))
            {
                Require(result.Success && tool.results.Count == 1, "Mask and area must still select the legacy list.");
                Require(tool.candidates.Select(c => c.RejectReasonCode).SequenceEqual(new[] {
                    VisionObjectCandidateRejectReasonCode.Masked, VisionObjectCandidateRejectReasonCode.WidthAboveMaximum,
                    VisionObjectCandidateRejectReasonCode.AreaBelowMinimum }), "Mask, area and size must precede newly enabled gates.");
            }
        }

        private static void PointMoments()
        {
            using Mat image = new Mat(24, 45, MatType.CV_8UC1, Scalar.Black);
            Cv2.Rectangle(image, new Rect(1, 2, 6, 3), Scalar.White, Cv2.FILLED);
            Cv2.Rectangle(image, new Rect(12, 2, 3, 6), Scalar.White, Cv2.FILLED);
            image.Set(2, 19, (byte)255);
            for (int i = 0; i < 4; i++) image.Set(2 + i, 24 + i, (byte)255);
            Cv2.Rectangle(image, new Rect(32, 2, 3, 3), Scalar.White, Cv2.FILLED);
            using var tool = new BlobTool();
            var settings = new BlobToolProperty { MIN_AREA = 1, EccentricityGateEnabled = true, MinimumEccentricity = 0.8, MaximumEccentricity = 0.9 };
            tool.SetProperty(settings);
            using (var result = tool.Execute(image))
            {
                Require(result.Success && tool.results.Count == 5, "Five observed labels required.");
                for (int i = 0; i < 2; i++)
                {
                    RequireApproximately(tool.candidates[i].Eccentricity.Value, Math.Sqrt(27D / 35), 1e-14, "Quarter-turn changed shape eccentricity.");
                    Require(tool.candidates[i].Accepted && tool.results[i].Eccentricity == tool.candidates[i].Eccentricity, "Elongated rectangle evidence missing.");
                }
                Require(tool.candidates[2].FillFraction == 1 && !tool.candidates[2].Eccentricity.HasValue && !tool.results[2].Eccentricity.HasValue &&
                    tool.candidates[2].RejectReasonCode == VisionObjectCandidateRejectReasonCode.EccentricityUndefined, "Zero-spread pixel must have no eccentricity.");
                Require(tool.candidates[3].Eccentricity == 1 && tool.candidates[3].RejectReasonCode == VisionObjectCandidateRejectReasonCode.EccentricityAboveMaximum,
                    "An 8-connected diagonal line has rank-one pixel covariance.");
                Require(tool.candidates[4].Eccentricity == 0 && tool.candidates[4].RejectReasonCode == VisionObjectCandidateRejectReasonCode.EccentricityBelowMinimum,
                    "Isotropic square must fail a positive lower eccentricity bound.");
            }
            settings.MinimumEccentricity = 0;
            settings.MaximumEccentricity = 1;
            using var inclusive = tool.Execute(image);
            Require(inclusive.Success && tool.candidates.Count(c => c.Accepted) == 4 &&
                tool.candidates[2].RejectReasonCode == VisionObjectCandidateRejectReasonCode.EccentricityUndefined,
                "Full inclusive range must retain defined endpoints but must reject a singleton.");
        }

        private static void PersistenceAndRecovery()
        {
            const string oldXml = "<VisionPipeline schemaVersion=\"2\"><Steps><Step><ToolType>blob</ToolType></Step></Steps></VisionPipeline>";
            VisionPipeline pipeline = VisionPipelineSerializer.Deserialize(oldXml);
            VisionPipelineStep step = pipeline.Steps.Single();
            using (var old = (BlobTool)VisionPipelineBlobToolFactory.Create(step))
            {
                var config = (BlobToolProperty)old.property;
                Require(!config.FillFractionGateEnabled && !config.EccentricityGateEnabled, "Old XML must not activate shape gates.");
            }
            step.Parameters[nameof(BlobToolProperty.MIN_AREA)] = "1";
            step.Parameters[nameof(BlobToolProperty.FillFractionGateEnabled)] = "true";
            step.Parameters[nameof(BlobToolProperty.MinimumFillFraction)] = "0.75";
            step.Parameters[nameof(BlobToolProperty.MaximumFillFraction)] = "1";
            step.Parameters[nameof(BlobToolProperty.EccentricityGateEnabled)] = "true";
            step.Parameters[nameof(BlobToolProperty.MinimumEccentricity)] = "0";
            step.Parameters[nameof(BlobToolProperty.MaximumEccentricity)] = "0.5";
            using var tool = (BlobTool)VisionPipelineBlobToolFactory.Create(VisionPipelineSerializer.Deserialize(VisionPipelineSerializer.Serialize(pipeline)).Steps.Single());
            var settings = (BlobToolProperty)tool.property;
            using Mat image = new Mat(4, 4, MatType.CV_8UC1, Scalar.White);
            using (var result = tool.Execute(image))
            {
                var limits = tool.candidates.Single().AppliedLimits;
                Require(result.Success && limits.MinimumFillFraction == 0.75 && limits.MaximumFillFraction == 1 &&
                    limits.MinimumEccentricity == 0 && limits.MaximumEccentricity == 0.5, "XML factory must restore all enabled bounds.");
            }
            foreach (double value in new[] { double.NaN, double.NegativeInfinity, -0.1, 1.1 })
            {
                settings.MinimumFillFraction = value;
                using var invalid = tool.Execute(image);
                Require(!invalid.Success && invalid.ErrorCode == VisionToolErrorCode.InvalidParameter && tool.candidates.Count == 0 &&
                    tool.results.Count == 0, "Invalid active fill range must clear stale output.");
            }
            settings.FillFractionGateEnabled = false;
            settings.MinimumEccentricity = 0.8;
            using (var inverted = tool.Execute(image))
                Require(!inverted.Success && inverted.ErrorCode == VisionToolErrorCode.InvalidParameter, "Inverted eccentricity interval must fail.");
            settings.MinimumEccentricity = 0;
            using var restored = tool.Execute(image);
            Require(restored.Success && tool.candidates.Single().Accepted, "Disabled fill bounds must not prevent recovery.");
        }

        private static void LegacyMoments()
        {
            Point[] positions = { new Point(50001, 5), new Point(50002, 5), new Point(50003, 5), new Point(50001, 6), new Point(50002, 6), new Point(50001, 7), new Point(50001, 8) };
            using Mat image = new Mat(11, 50008, MatType.CV_8UC1, Scalar.Black);
            foreach (Point p in positions) image.Set(p.Y, p.X, (byte)255);
            double sx = positions.Sum(p => (double)p.X), sy = positions.Sum(p => (double)p.Y);
            double uxx = positions.Sum(p => (double)p.X * p.X) - sx * sx / positions.Length;
            double uyy = positions.Sum(p => (double)p.Y * p.Y) - sy * sy / positions.Length;
            double uxy = positions.Sum(p => (double)p.X * p.Y) - sx * sy / positions.Length;
            using var tool = new BlobTool();
            tool.SetProperty(new CustomBlobProperty());
            using var result = tool.Execute(image);
            Require(result.Success, "External IOpenCVPropertyBlob implementations must remain usable.");
            VisionObjectCandidate c = tool.candidates.Single();
            RequireApproximately(c.Angle, 0.5D * Math.Atan2(2D * uxy, uxx - uyy), 0, "Legacy raw-moment angle changed.");
            Require(c.Center.X == sx / positions.Length && c.Center.Y == sy / positions.Length, "Legacy centroid changed.");
            Require(c.FillFraction == 7D / 12 && c.Eccentricity.HasValue && c.Accepted, "Existing custom property must receive shape observations without gates.");
        }

        private sealed class CustomBlobProperty : OpenCvToolPropertyBase, IOpenCVPropertyBlob
        {
            internal CustomBlobProperty() : base("Custom Blob") { }
            public int MIN_AREA { get; set; } = 1;
            public int MAX_AREA { get; set; } = 100;
        }
    }
}
