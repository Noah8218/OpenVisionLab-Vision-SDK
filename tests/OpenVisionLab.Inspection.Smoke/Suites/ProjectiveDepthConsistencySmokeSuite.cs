using System;
using System.Collections.Generic;
using System.Threading;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class ProjectiveDepthConsistencySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Projective depth verifies supported, free-space, occluded and missing pixels", DepthBuckets);
            yield return new SmokeCase("Projective depth rejects hidden, mismatched and canceled input", DepthGuard);
        }

        private static HeightMap3D Map(double[] values, string frame = "camera", string unit = "mm")
        {
            return new HeightMap3D(1, values.Length, 0, 0, 1, 1, values, "px", unit, frame, "input");
        }

        private static void DepthBuckets()
        {
            var model = Map(new[] { 10d, 10, 10, 10, 10, 10, 0, double.NaN });
            var scene = Map(new[] { 12d, 8, 13, 7, 0, double.NaN, 100, 30 });
            var evidence = ProjectiveDepthConsistency.Evaluate(model, scene, 2, 2, 1d / 3, 2d / 3);
            Require(evidence.Status == ProjectiveDepthStatus.Accepted && evidence.RenderedPixels == 6 &&
                evidence.TestablePixels == 3 && evidence.SupportedPixels == 2 && evidence.FreeSpaceConflictPixels == 1 &&
                evidence.ForegroundOccludedPixels == 1 && evidence.MissingDepthPixels == 2 &&
                evidence.SupportedFraction == 1d / 3 && evidence.AgreementAmongTestable == 2d / 3, "Depth partition and inclusive bounds.");
            Require(ProjectiveDepthConsistency.Evaluate(model, scene, 2, 2, .33, .7).Status == ProjectiveDepthStatus.FreeSpaceContradiction,
                "Surface predicted in front of actual returns must reduce agreement.");
            Require(ProjectiveDepthConsistency.Evaluate(model, scene, 2, 2, .34, .5).Status == ProjectiveDepthStatus.InsufficientSupport,
                "A small visible sliver cannot qualify the complete pose.");
        }

        private static void DepthGuard()
        {
            var model = Map(new[] { 10d, 10 });
            var hidden = ProjectiveDepthConsistency.Evaluate(model, Map(new[] { 3d, double.NaN }), 1, 1, 0, .5);
            Require(hidden.Status == ProjectiveDepthStatus.InsufficientSupport && hidden.AgreementAmongTestable == null && hidden.SupportedFraction == 0, "Occlusion provides no positive agreement.");
            var empty = ProjectiveDepthConsistency.Evaluate(Map(new[] { 0d, double.NaN }), model, 0, 1, 0, 1);
            Require(empty.Status == ProjectiveDepthStatus.NoRenderedSurface && empty.SupportedFraction == null, "Empty render has no denominator.");
            RequireThrows<ArgumentException>(() => ProjectiveDepthConsistency.Evaluate(model, Map(new[] { 10d, 10 }, "other"), 0, 1, 0, 1));
            RequireThrows<ArgumentException>(() => ProjectiveDepthConsistency.Evaluate(model, Map(new[] { 10d, 10 }, unit: "m"), 0, 1, 0, 1));
            RequireThrows<ArgumentException>(() => ProjectiveDepthConsistency.Evaluate(Map(new[] { -1d, 0 }), model, 0, 1, 0, 1));
            RequireThrows<ArgumentOutOfRangeException>(() => ProjectiveDepthConsistency.Evaluate(model, model, double.NaN, 1, 0, 1));
            RequireThrows<OperationCanceledException>(() => ProjectiveDepthConsistency.Evaluate(model, model, 0, 1, 0, 1, new CancellationToken(true)));
        }
    }
}
