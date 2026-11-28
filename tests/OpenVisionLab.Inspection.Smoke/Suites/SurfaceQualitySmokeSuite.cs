using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision3D.FeatureExtraction;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class SurfaceQualitySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Surface final quality compares refined competitors separately from coarse evidence", TestFinalCompetition);
            yield return new SmokeCase("Surface final quality marks budget exhaustion and invalid policies with recovery", TestBudget);
            yield return new SmokeCase("Surface final quality maps both competitors through multiple claims", TestMultiple);
            yield return new SmokeCase("Surface final quality cancels during added comparison and recovers", TestCancellation);
            yield return new SmokeCase("Surface retained fit floor separates trimming from full support without changing defaults", TestFitFloor);
            yield return new SmokeCase("Surface retained fit floor validates independent limits and preserves evidence across scales", TestFitFloorLimits);
            yield return new SmokeCase("Surface quality limit distinguishes retained contamination from execution success across scales", TestResidualQuality);
            yield return new SmokeCase("Surface quality limit validates inclusive missing and malformed evidence with cancellation recovery", TestResidualQualityGuards);
            yield return new SmokeCase("Surface quality limit preserves ambiguous symmetric solutions and incomplete comparison", TestResidualSymmetry);
            yield return new SmokeCase("Surface quality limit preserves occlusion support rejection and multiple original IDs", TestResidualOcclusion);
        }

        internal static SurfaceMatchSample[] Samples(IEnumerable<ThreeDPoint> points) => points.Select((p, i) => new SurfaceMatchSample(i, p)).ToArray();
        internal static RigidSurfacePose Pose(double x, double y, double z, double degrees = 0)
        {
            double angle = degrees * Math.PI / 180;
            return new RigidSurfacePose(Math.Cos(angle), -Math.Sin(angle), 0, Math.Sin(angle), Math.Cos(angle), 0, 0, 0, 1, x, y, z);
        }
        internal static ThreeDPoint Transform(ThreeDPoint p, RigidSurfacePose pose) => new ThreeDPoint(
            pose.M11 * p.X + pose.M12 * p.Y + pose.M13 * p.Z + pose.TranslationX,
            pose.M21 * p.X + pose.M22 * p.Y + pose.M23 * p.Z + pose.TranslationY,
            pose.M31 * p.X + pose.M32 * p.Y + pose.M33 * p.Z + pose.TranslationZ);
        internal static SurfaceMatchSample[] Tetrahedron() => Samples(new[]
        {
            new ThreeDPoint(0,0,0), new ThreeDPoint(2,0.3,0.2), new ThreeDPoint(0.4,2,0.1), new ThreeDPoint(0.1,0.5,2.4)
        });
        internal static DeterministicRigidSurfacePoseSearchOptions Options(int minimum = 4, double scale = 1) => new DeterministicRigidSurfacePoseSearchOptions
        {
            MinimumRotationXDegrees = 0, MaximumRotationXDegrees = 0, RotationStepXDegrees = 1,
            MinimumRotationYDegrees = 0, MaximumRotationYDegrees = 0, RotationStepYDegrees = 1,
            MinimumRotationZDegrees = -2, MaximumRotationZDegrees = 2, RotationStepZDegrees = 4,
            MinimumTranslationX = -20 * scale, MaximumTranslationX = 20 * scale,
            MinimumTranslationY = -20 * scale, MaximumTranslationY = 20 * scale,
            MinimumTranslationZ = -20 * scale, MaximumTranslationZ = 20 * scale,
            MaximumCorrespondenceDistance = 0.7 * scale, MinimumMatchedSampleCount = minimum, MaximumCandidateCount = 100000,
            UseSamplePairTranslationCandidates = true,
            RefinementOptions = new SurfacePoseRefinementOptions { MaximumIterations = 10, MinimumRmseImprovement = 1e-12 * scale },
            AmbiguityOptions = new SurfacePoseAmbiguityOptions
            {
                MinimumRotationSeparationDegrees = 10, MinimumTranslationSeparation = 1 * scale,
                MaximumTranslationSeparation = 20 * scale, MaximumMatchedSampleCountDifference = 0, MaximumRmseDifference = 1e-8 * scale
            }
        };
        internal static SurfaceMatchSample[] Competitors(SurfaceMatchSample[] model) => Samples(
            model.Select(p => Transform(p.Position, Pose(-4, 0, 0))).Concat(model.Select(p => Transform(p.Position, Pose(4, 0, 0, 1)))));

        private static void TestFinalCompetition()
        {
            SurfaceMatchSample[] model = Tetrahedron(), scene = Competitors(model);
            var tool = new DeterministicRigidSurfacePoseSearchTool();
            var options = Options();
            var baseline = tool.Execute(model, scene, options);
            Require(baseline.Success && baseline.Matched && baseline.FinalAmbiguityEvidence == null, "Default search failed.");
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1000;
            var result = tool.Execute(model, scene, options);
            var final = result.FinalAmbiguityEvidence;
            Require(result.Success && result.Matched && final != null && final.ComparisonComplete && final.IsRefinedComparison, "Final comparison did not complete.");
            Require(final.IsAmbiguous && !result.AmbiguityEvidence.IsAmbiguous, "An off-grid competitor must become equivalent after refinement, separately from coarse evidence.");
            RequireApproximately(result.Pose.TranslationX, baseline.Pose.TranslationX, 1e-12, "Optional evidence changed the selected pose.");
            Require(ReferenceEquals(final.ReferencePose, result.Pose) && ReferenceEquals(final.ReferenceCoverage, result.Coverage), "Final reference differs from the returned pose/coverage.");
            Require(final.AlternativeCoverage.MatchedModelSampleCount == 4 && final.AlternativeCoverage.InlierRmse < 1e-8, "Final alternative lacks full analytic support.");
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1;
            Require(final.MaximumRefinedCandidateCount == 1000, "Evidence retained a mutable policy reference.");
        }
        private static void TestBudget()
        {
            SurfaceMatchSample[] model = Tetrahedron(), scene = Competitors(model);
            var options = Options(); var tool = new DeterministicRigidSurfacePoseSearchTool();
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1;
            var result = tool.Execute(model, scene, options);
            Require(result.Success && result.Matched && !result.FinalAmbiguityEvidence.ComparisonComplete
                && result.FinalAmbiguityEvidence.RefinedCandidateCount == 1, "Budget exhaustion was interpreted as complete evidence or changed raw matching.");
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 0;
            Require(!tool.Execute(model, scene, options).Success, "Zero final-comparison budget was accepted.");
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1000;
            var saved = options.RefinementOptions; options.RefinementOptions = null;
            Require(!tool.Execute(model, scene, options).Success, "Final comparison accepted missing refinement.");
            options.RefinementOptions = saved;
            Require(tool.Execute(model, scene, options).FinalAmbiguityEvidence.ComparisonComplete, "Valid recovery failed.");
        }
        private static void TestMultiple()
        {
            SurfaceMatchSample[] model = Tetrahedron(), scene = Competitors(model);
            var options = Options(); options.AmbiguityOptions.MaximumRefinedCandidateCount = 1000;
            var result = new DeterministicMultipleSurfaceMatchTool().Execute(model, scene, new DeterministicMultipleSurfaceMatchOptions
            {
                PoseSearchOptions = options, MaximumMatchCount = 2, MaximumExpandedCandidateCount = 2000
            });
            Require(result.Success && result.Matches.Count == 2, "Multiple matching failed.");
            var first = result.Matches[0]; var second = result.Matches[1];
            Require(first.FinalAmbiguityEvidence.IsAmbiguous && first.FinalAmbiguityEvidence.ComparisonComplete, "First instance lacks its refined competitor.");
            Require(second.FinalAmbiguityEvidence.ComparisonComplete && !second.FinalAmbiguityEvidence.IsAmbiguous, "Claimed instance remained a competitor.");
            var firstIds = first.Coverage.Matches.Select(p => p.SceneSampleOrder).ToArray();
            var secondIds = second.Coverage.Matches.Select(p => p.SceneSampleOrder).ToArray();
            Require(!firstIds.Intersect(secondIds).Any() && firstIds.Concat(secondIds).OrderBy(i => i).SequenceEqual(Enumerable.Range(0, 8)), "Claims lost original scene IDs.");
            Require(first.FinalAmbiguityEvidence.ReferenceCoverage.Matches.Select(p => p.SceneSampleOrder).SequenceEqual(firstIds), "Final reference IDs do not match instance IDs.");
            Require(first.FinalAmbiguityEvidence.AlternativeCoverage.Matches.Select(p => p.SceneSampleOrder).OrderBy(i => i).SequenceEqual(secondIds.OrderBy(i => i)), "Final alternative IDs were not mapped.");
        }
        private static void TestCancellation()
        {
            SurfaceMatchSample[] model = Tetrahedron(), scene = Competitors(model); var options = Options();
            var tool = new DeterministicRigidSurfacePoseSearchTool(); var baselineReads = new ReadProbe<SurfaceMatchSample>(model);
            Require(tool.Execute(baselineReads, scene, options).Success, "Read-count baseline failed.");
            using var cancellation = new CancellationTokenSource();
            var canceledReads = new ReadProbe<SurfaceMatchSample>(model, baselineReads.Reads + 50, cancellation);
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1000;
            RequireThrows<OperationCanceledException>(() => tool.Execute(canceledReads, scene, options, cancellation.Token));
            Require(canceledReads.Reads > baselineReads.Reads, "Cancellation did not reach the added path.");
            Require(tool.Execute(model, scene, options).FinalAmbiguityEvidence.ComparisonComplete, "Search did not recover after cancellation.");
        }

        internal sealed class ContaminationInput
        {
            internal SurfaceMatchSample[] Model, Scene;
            internal RigidSurfacePose Seed, Truth;
            internal int OutlierCount;
        }
        internal static ContaminationInput Contamination(int count, int seed, double fraction, double scale = 1)
        {
            Random random = new Random(seed);
            var model = Samples(Enumerable.Range(0, count).Select(i => new ThreeDPoint(
                (i % 13 * 3 + random.NextDouble() * 0.1) * scale,
                (i / 13 * 3 + random.NextDouble() * 0.1) * scale,
                (2 * Math.Sin(i * 0.47 + seed * 0.03) + Math.Cos(i * 0.19)) * scale)));
            var truth = Pose(0.2 * scale, -0.1 * scale, 0.15 * scale);
            int outliers = (int)Math.Round(count * fraction);
            var order = Enumerable.Range(0, count).OrderBy(_ => random.Next()).Take(outliers).ToHashSet();
            var scene = Samples(model.Select((p,i) =>
            {
                ThreeDPoint transformed = Transform(p.Position, truth);
                return new ThreeDPoint(transformed.X, transformed.Y, transformed.Z + (order.Contains(i) ? 0.35 * scale : 0));
            }));
            return new ContaminationInput { Model = model, Scene = scene, Truth = truth, Seed = Pose(0.23 * scale, -0.12 * scale, 0.16 * scale), OutlierCount = outliers };
        }
        internal static double PoseError(RigidSurfacePose actual, RigidSurfacePose truth) => Math.Sqrt(
            Math.Pow(actual.TranslationX - truth.TranslationX, 2) + Math.Pow(actual.TranslationY - truth.TranslationY, 2)
            + Math.Pow(actual.TranslationZ - truth.TranslationZ, 2));
        internal static double RotationCoefficientError(RigidSurfacePose actual, RigidSurfacePose truth) => new[] {
            Math.Abs(actual.M11-truth.M11), Math.Abs(actual.M12-truth.M12), Math.Abs(actual.M13-truth.M13),
            Math.Abs(actual.M21-truth.M21), Math.Abs(actual.M22-truth.M22), Math.Abs(actual.M23-truth.M23),
            Math.Abs(actual.M31-truth.M31), Math.Abs(actual.M32-truth.M32), Math.Abs(actual.M33-truth.M33)
        }.Max();
        private static void TestFitFloor()
        {
            var input = Contamination(100, 691, 0.4); var options = Options(65);
            options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
            var tool = new DeterministicSurfacePoseRefinementTool();
            var baseline = tool.Execute(input.Model, input.Scene, input.Seed, options);
            Require(baseline.Success && baseline.RetainedCorrespondenceCount == 65 && baseline.MinimumRetainedCorrespondenceCount == null, "Null floor changed legacy behavior.");
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
            var result = tool.Execute(input.Model, input.Scene, input.Seed, options);
            Require(result.Success && result.RetainedCorrespondenceCount == 60 && result.MinimumRetainedCorrespondenceCount == 4, "Independent fixed-k floor was not applied.");
            Require(result.Coverage.MatchedModelSampleCount == result.InitialCoverage.MatchedModelSampleCount
                && result.Coverage.Matches.Count == 100 && result.LastFitCorrespondences.Count <= 64, "Raw support or bounded fit was changed.");
            Require(PoseError(result.Pose, input.Truth) < 1e-8 && RotationCoefficientError(result.Pose, input.Truth) < 1e-8
                && PoseError(result.Pose, input.Truth) < PoseError(baseline.Pose, input.Truth), "Independent floor did not recover analytic truth.");
            Require(result.Coverage.InlierRmse > 0.1, "Biased raw observations were hidden.");
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = 40;
            Require(result.MinimumRetainedCorrespondenceCount == 4, "Retained-fit evidence changed after policy mutation.");
        }
        private static void TestFitFloorLimits()
        {
            var tool = new DeterministicSurfacePoseRefinementTool();
            foreach (double scale in new[] { 0.01, 1.0, 1000.0 })
            {
                var input = Contamination(100, 713, 0.4, scale); var options = Options(65, scale);
                options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
                Require(!tool.Execute(input.Model, input.Scene, input.Seed, options).Success, "Independent floor accepted absent trimming.");
                options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
                options.RefinementOptions.MinimumRetainedCorrespondenceCount = 3;
                Require(!tool.Execute(input.Model, input.Scene, input.Seed, options).Success, "Fewer than four fit samples were admitted.");
                options.RefinementOptions.MinimumRetainedCorrespondenceCount = 101;
                Require(!tool.Execute(input.Model, input.Scene, input.Seed, options).Success, "Floor exceeding the model was accepted.");
                options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
                var result = tool.Execute(input.Model, input.Scene, input.Seed, options);
                Require(result.Success && PoseError(result.Pose, input.Truth) < 1e-8 * scale
                    && RotationCoefficientError(result.Pose, input.Truth) < 1e-8, "Scaled truth/recovery failed.");
                using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
                RequireThrows<OperationCanceledException>(() => tool.Execute(input.Model, input.Scene, input.Seed, options, cancellation.Token));
                Require(tool.Execute(input.Model, input.Scene, input.Seed, options).Success, "Refinement did not recover.");
            }
        }


        private static void TestResidualQuality()
        {
            var tool = new DeterministicSurfacePoseRefinementTool();
            foreach (int count in new[] { 100, 120, 160, 200 })
            foreach (double fraction in new[] { 0.2, 0.3, 0.4, 0.45 })
            foreach (double scale in new[] { 0.01, 1.0, 1000.0 })
            {
                int seed = 9101 + count * 7 + (int)(fraction * 100);
                var input = Contamination(count, seed, fraction, scale);
                var options = Options((int)Math.Ceiling(count * 0.65), scale);
                options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
                options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
                var baseline = tool.Execute(input.Model, input.Scene, input.Seed, options);
                Require(baseline.Success && baseline.MaximumTrimmedRmse == null && baseline.MeetsTrimmedRmseLimit == null, "Unrequested residual quality must remain unclassified.");
                options.RefinementOptions.MaximumTrimmedRmse = 0.05 * scale;
                var result = tool.Execute(input.Model, input.Scene, input.Seed, options);
                Require(result.Success && result.MeetsTrimmedRmseLimit == (fraction <= 0.4), "Residual quality did not distinguish the frozen contamination boundary.");
                Require(PoseError(result.Pose, baseline.Pose) == 0 && RotationCoefficientError(result.Pose, baseline.Pose) == 0
                    && result.Coverage.InlierRmse == baseline.Coverage.InlierRmse && result.StopReason == baseline.StopReason, "A diagnostic limit changed the existing execution or pose.");
                Require(result.Coverage.MatchedModelSampleCount == count && result.Coverage.Matches.All(m => m.ModelSampleOrder == m.SceneSampleOrder)
                    && result.RetainedCorrespondenceCount == (int)Math.Ceiling(count * 0.6), "Raw physical IDs, support or fixed retained count changed.");
                if (fraction <= 0.4)
                    Require(PoseError(result.Pose, input.Truth) < 1e-8 * scale && RotationCoefficientError(result.Pose, input.Truth) < 1e-8, "Existing independent pose truth changed.");
                else
                {
                    Require(PoseError(result.Pose, input.Truth) > 1e-8 * scale && result.StopReason == SurfacePoseRefinementStopReason.BoundsRejected, "The retained 45% pose failure was hidden.");
                    RequireApproximately(result.TrimmedRmse.Value, 0.105 * scale, 1e-10 * scale, "Independent fixed-count residual differs from the authored geometry.");
                }
            }

            // At 129 samples, rounding 40% contamination leaves 77 clean pairs but ceil(0.6*129) requires 78.
            var odd = Contamination(129, 12011, 0.4);
            var oddOptions = Options(84);
            oddOptions.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
            oddOptions.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
            oddOptions.RefinementOptions.MaximumTrimmedRmse = 0.05;
            var oddResult = tool.Execute(odd.Model, odd.Scene, odd.Seed, oddOptions);
            double expectedRmse = Math.Sqrt((77 * (0.03 * 0.03 + 0.02 * 0.02 + 0.01 * 0.01)
                + 0.03 * 0.03 + 0.02 * 0.02 + 0.34 * 0.34) / 78);
            Require(oddResult.Success && oddResult.RetainedCorrespondenceCount == 78 && oddResult.MeetsTrimmedRmseLimit == false
                && PoseError(oddResult.Pose, odd.Truth) > 1e-8, "Odd-count contamination was silently treated as correct.");
            RequireApproximately(oddResult.TrimmedRmse.Value, expectedRmse, 1e-10, "Odd-count residual differs from independent arithmetic.");
        }

        private static void TestResidualQualityGuards()
        {
            var input = Contamination(100, 9841, 0.4);
            var options = Options(65);
            options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
            var tool = new DeterministicSurfacePoseRefinementTool();
            var search = new DeterministicRigidSurfacePoseSearchTool();
            var multiple = new DeterministicMultipleSurfaceMatchTool();
            foreach (double invalid in new[] { -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                options.RefinementOptions.MaximumTrimmedRmse = invalid;
                Require(!tool.Execute(input.Model, input.Scene, input.Seed, options).Success
                    && !search.Execute(input.Model, input.Scene, options).Success
                    && !multiple.Execute(input.Model, input.Scene, new DeterministicMultipleSurfaceMatchOptions { PoseSearchOptions = options }).Success,
                    "An invalid residual limit was accepted by an independent caller.");
            }
            options.RefinementOptions.MaximumTrimmedRmse = 0.05;
            options.RefinementOptions.RetainedCorrespondenceFraction = null;
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = null;
            Require(!tool.Execute(input.Model, input.Scene, input.Seed, options).Success
                && !search.Execute(input.Model, input.Scene, options).Success
                && !multiple.Execute(input.Model, input.Scene, new DeterministicMultipleSurfaceMatchOptions { PoseSearchOptions = options }).Success,
                "A residual limit accepted disabled trimming.");
            options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
            options.MinimumMatchedSampleCount = 3;
            var missing = tool.Execute(input.Model, input.Scene.Take(3).ToArray(), input.Seed, options);
            Require(missing.Success && missing.TrimmedRmse == null && missing.MeetsTrimmedRmseLimit == false
                && missing.StopReason == SurfacePoseRefinementStopReason.InsufficientCorrespondences, "Absent fixed-count evidence was declared within the limit.");
            options.MinimumMatchedSampleCount = 65;
            var valid = tool.Execute(input.Model, input.Scene, input.Seed, options);
            Require(valid.Success && valid.MeetsTrimmedRmseLimit == true, "Valid recovery failed.");
            options.RefinementOptions.MaximumTrimmedRmse = double.NaN;
            Require(valid.MaximumTrimmedRmse == 0.05 && valid.MeetsTrimmedRmseLimit == true, "The result retained mutable quality policy.");

            options.RefinementOptions.MaximumTrimmedRmse = 0.05;
            using var cancellation = new CancellationTokenSource();
            var canceling = new ReadProbe<SurfaceMatchSample>(input.Model, 150, cancellation);
            RequireThrows<OperationCanceledException>(() => tool.Execute(canceling, input.Scene, input.Seed, options, cancellation.Token));
            Require(tool.Execute(input.Model, input.Scene, input.Seed, options).MeetsTrimmedRmseLimit == true, "Canceled refinement did not recover.");

            SurfaceMatchSample[] exact = Tetrahedron();
            options = Options();
            options.RefinementOptions.RetainedCorrespondenceFraction = 0.75;
            options.RefinementOptions.MaximumTrimmedRmse = 0;
            var zero = tool.Execute(exact, exact, Pose(0, 0, 0), options);
            Require(zero.Success && zero.TrimmedRmse == 0 && zero.MeetsTrimmedRmseLimit == true, "The inclusive zero residual boundary failed.");
        }

        private static void TestResidualSymmetry()
        {
            SurfaceMatchSample[] cube = Samples(Enumerable.Range(0, 8).Select(i => new ThreeDPoint(
                (i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
            SurfaceMatchSample[] scene = Samples(cube.Select(p => new ThreeDPoint(p.Position.X + 6, p.Position.Y - 3, p.Position.Z + 2)));
            var options = Options(8);
            options.MinimumRotationZDegrees = 0; options.MaximumRotationZDegrees = 90; options.RotationStepZDegrees = 90;
            options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
            options.RefinementOptions.MaximumTrimmedRmse = 1e-8;
            options.AmbiguityOptions.MinimumRotationSeparationDegrees = 45;
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1000;
            var tool = new DeterministicRigidSurfacePoseSearchTool();
            var result = tool.Execute(cube, scene, options);
            Require(result.Success && result.Matched && result.RefinementEvidence.MeetsTrimmedRmseLimit == true
                && result.FinalAmbiguityEvidence.ComparisonComplete && result.FinalAmbiguityEvidence.IsAmbiguous,
                "A low residual was interpreted as resolved symmetric identity.");
            foreach (RigidSurfacePose pose in new[] { result.Pose, result.FinalAmbiguityEvidence.AlternativePose })
            foreach (SurfaceMatchSample sample in cube)
            {
                ThreeDPoint p = Transform(sample.Position, pose);
                Require(scene.Any(s => Math.Abs(p.X - s.Position.X) < 1e-8 && Math.Abs(p.Y - s.Position.Y) < 1e-8
                    && Math.Abs(p.Z - s.Position.Z) < 1e-8), "A symmetric candidate does not fit the independently authored point set.");
            }
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1;
            var incomplete = tool.Execute(cube, scene, options);
            Require(incomplete.Success && incomplete.Matched && incomplete.RefinementEvidence.MeetsTrimmedRmseLimit == true
                && !incomplete.FinalAmbiguityEvidence.ComparisonComplete, "An exhausted comparison budget was treated as uniqueness.");
            options.AmbiguityOptions.MaximumRefinedCandidateCount = 1000;
            Require(tool.Execute(cube, scene, options).FinalAmbiguityEvidence.IsAmbiguous, "Symmetry comparison did not recover.");
        }

        private static void TestResidualOcclusion()
        {
            SurfaceMatchSample[] model = Samples(new[] { new ThreeDPoint(0,0,0), new ThreeDPoint(3,0,0), new ThreeDPoint(0,4,0),
                new ThreeDPoint(0,0,5), new ThreeDPoint(2,3,1), new ThreeDPoint(4,1,2) });
            int[] visible = { 0, 2, 3, 5 };
            SurfaceMatchSample[] scene = Samples(visible.Select(i => new ThreeDPoint(model[i].Position.X + 6, model[i].Position.Y - 3, model[i].Position.Z + 2))
                .Concat(new[] { new ThreeDPoint(50,-40,90) }));
            var options = Options(4);
            options.MinimumRotationZDegrees = 0; options.MaximumRotationZDegrees = 0;
            options.MaximumCorrespondenceDistance = 1e-3;
            options.RefinementOptions.RetainedCorrespondenceFraction = 0.6;
            options.RefinementOptions.MinimumRetainedCorrespondenceCount = 4;
            options.RefinementOptions.MaximumTrimmedRmse = 1e-8;
            var tool = new DeterministicRigidSurfacePoseSearchTool();
            var result = tool.Execute(model, scene, options);
            Require(result.Success && result.Matched && result.RefinementEvidence.MeetsTrimmedRmseLimit == true
                && result.Coverage.MatchedModelSampleCount == 4 && PoseError(result.Pose, Pose(6,-3,2)) < 1e-8
                && RotationCoefficientError(result.Pose, Pose(6,-3,2)) < 1e-8, "Visible support lost the independent partial-object pose.");
            Require(result.Coverage.Matches.Select(m => m.ModelSampleOrder).SequenceEqual(visible)
                && result.Coverage.Matches.Select(m => m.SceneSampleOrder).SequenceEqual(Enumerable.Range(0, 4)), "Partial physical IDs changed.");
            options.MinimumMatchedSampleCount = 5;
            var rejected = tool.Execute(model, scene, options);
            Require(rejected.Success && !rejected.Matched && rejected.RefinementEvidence == null, "Insufficient support was confused with execution failure or residual approval.");
            options.MinimumMatchedSampleCount = 4;
            Require(tool.Execute(model, scene, options).RefinementEvidence.MeetsTrimmedRmseLimit == true, "Support rejection did not recover.");

            SurfaceMatchSample[] two = Samples(scene.Take(4).Select(p => p.Position)
                .Concat(visible.Select(i => new ThreeDPoint(model[i].Position.X - 6, model[i].Position.Y + 3, model[i].Position.Z + 2))));
            var multiple = new DeterministicMultipleSurfaceMatchTool().Execute(model, two, new DeterministicMultipleSurfaceMatchOptions
            { PoseSearchOptions = options, MaximumMatchCount = 2, MaximumExpandedCandidateCount = 10000 });
            Require(multiple.Success && multiple.Matches.Count == 2 && multiple.Matches.All(m => m.RefinementEvidence.MeetsTrimmedRmseLimit == true
                && m.RefinementEvidence.MaximumTrimmedRmse == 1e-8), "Mapped multiple evidence lost its quality policy.");
            Require(multiple.Matches.SelectMany(m => m.Coverage.Matches).Select(m => m.SceneSampleOrder).OrderBy(i => i)
                .SequenceEqual(Enumerable.Range(0, 8)), "Multiple claims lost original scene IDs.");
            options.RefinementOptions.MaximumTrimmedRmse = 100;
            Require(multiple.Matches.All(m => m.RefinementEvidence.MaximumTrimmedRmse == 1e-8), "Mapped evidence retained a mutable limit.");
        }

        internal sealed class ReadProbe<T> : IReadOnlyList<T>
        {
            private readonly IReadOnlyList<T> values;
            private readonly int cancelAt;
            private readonly CancellationTokenSource cancellation;
            internal ReadProbe(IReadOnlyList<T> values, int cancelAt = int.MaxValue, CancellationTokenSource cancellation = null)
            { this.values = values; this.cancelAt = cancelAt; this.cancellation = cancellation; }
            internal int Reads { get; private set; }
            public int Count => values.Count;
            public T this[int index] { get { if (++Reads == cancelAt) cancellation?.Cancel(); return values[index]; } }
            public IEnumerator<T> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
