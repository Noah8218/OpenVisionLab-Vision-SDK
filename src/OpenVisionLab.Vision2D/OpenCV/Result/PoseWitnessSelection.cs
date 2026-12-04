using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    public enum PoseWitnessStatus { Selected, InsufficientWitnesses, Ambiguous }

    public sealed class PoseWitnessObservation
    {
        internal PoseWitnessObservation(Rect region, int count, double? correlation)
        { Region = region; ValidPixels = count; Correlation = correlation; }

        public Rect Region { get; }
        public int ValidPixels { get; }
        /// <summary>Signed normalized correlation; null when texture or image support is insufficient.</summary>
        public double? Correlation { get; }
    }

    public sealed class PoseWitnessCandidate
    {
        internal PoseWitnessCandidate(MatchingCoordinateTransform pose, PoseWitnessObservation[] observations, int agreeing, double score)
        { Pose = pose; Observations = Array.AsReadOnly(observations); AgreeingRegions = agreeing; Score = score; }

        public MatchingCoordinateTransform Pose { get; }
        public IReadOnlyList<PoseWitnessObservation> Observations { get; }
        public int AgreeingRegions { get; }
        /// <summary>Mean over all requested regions; each unavailable region contributes -1.</summary>
        public double Score { get; }
    }

    /// <summary>Verifies competing reference-to-observation poses on disjoint reference-image regions.
    /// Supply one proposal per distinct pose and regions separate from the feature used to propose it.</summary>
    public sealed class PoseWitnessSelection
    {
        private PoseWitnessSelection(PoseWitnessStatus status, int? selected, PoseWitnessCandidate[] candidates)
        { Status = status; SelectedIndex = selected; Candidates = Array.AsReadOnly(candidates); }

        public PoseWitnessStatus Status { get; }
        public int? SelectedIndex { get; }
        public IReadOnlyList<PoseWitnessCandidate> Candidates { get; }

        public static PoseWitnessSelection Evaluate(Mat reference, Mat observed, IReadOnlyList<MatchingCoordinateTransform> proposals,
            IReadOnlyList<Rect> regions, int minimumAgreeingRegions, double minimumCorrelation, double minimumStandardDeviation,
            double minimumCoverage, double minimumScoreMargin, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppearanceGray8.Check(reference, nameof(reference));
            AppearanceGray8.Check(observed, nameof(observed));
            if (proposals == null) throw new ArgumentNullException(nameof(proposals));
            if (regions == null) throw new ArgumentNullException(nameof(regions));
            if (regions.Count == 0) throw new ArgumentException("At least one verification region is required.", nameof(regions));
            if (minimumAgreeingRegions < 1 || minimumAgreeingRegions > regions.Count) throw new ArgumentOutOfRangeException(nameof(minimumAgreeingRegions));
            if (!(minimumCorrelation >= -1 && minimumCorrelation <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumCorrelation));
            if (!(minimumStandardDeviation > 0 && minimumStandardDeviation <= 255)) throw new ArgumentOutOfRangeException(nameof(minimumStandardDeviation));
            if (!(minimumCoverage > 0 && minimumCoverage <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumCoverage));
            if (!(minimumScoreMargin >= 0 && minimumScoreMargin <= 2)) throw new ArgumentOutOfRangeException(nameof(minimumScoreMargin));
            for (int i = 0; i < regions.Count; i++)
            {
                Rect r = regions[i];
                if (r.X < 0 || r.Y < 0 || r.Width < 1 || r.Height < 1 || (long)r.X + r.Width > reference.Width
                    || (long)r.Y + r.Height > reference.Height || (long)r.Width * r.Height > int.MaxValue)
                    throw new ArgumentException("Region must lie within the reference image.", nameof(regions));
                for (int j = 0; j < i; j++)
                {
                    Rect p = regions[j];
                    if (p.X < r.X + r.Width && r.X < p.X + p.Width && p.Y < r.Y + r.Height && r.Y < p.Y + p.Height)
                        throw new ArgumentException("Verification regions must be disjoint.", nameof(regions));
                }
            }

            var sampler = new Gray8BilinearSampler(observed);
            var candidates = new PoseWitnessCandidate[proposals.Count];
            int best = -1;
            double runnerUp = double.NegativeInfinity;
            for (int i = 0; i < proposals.Count; i++)
            {
                var pose = proposals[i] ?? throw new ArgumentException("Null pose proposal.", nameof(proposals));
                var evidence = new PoseWitnessObservation[regions.Count];
                int agreeing = 0;
                double sum = 0;
                for (int j = 0; j < regions.Count; j++)
                {
                    var observation = Observe(reference, sampler, pose, regions[j], minimumStandardDeviation, minimumCoverage, cancellationToken);
                    evidence[j] = observation;
                    sum += observation.Correlation ?? -1;
                    if (observation.Correlation >= minimumCorrelation) agreeing++;
                }
                var candidate = new PoseWitnessCandidate(pose, evidence, agreeing, sum / regions.Count);
                candidates[i] = candidate;
                if (agreeing < minimumAgreeingRegions) continue;
                if (best < 0 || candidate.Score > candidates[best].Score)
                {
                    if (best >= 0) runnerUp = candidates[best].Score;
                    best = i;
                }
                else runnerUp = Math.Max(runnerUp, candidate.Score);
            }
            if (best < 0) return new PoseWitnessSelection(PoseWitnessStatus.InsufficientWitnesses, null, candidates);
            if (candidates[best].Score - runnerUp <= minimumScoreMargin)
                return new PoseWitnessSelection(PoseWitnessStatus.Ambiguous, null, candidates);
            return new PoseWitnessSelection(PoseWitnessStatus.Selected, best, candidates);
        }

        private static PoseWitnessObservation Observe(Mat reference, Gray8BilinearSampler sampler, MatchingCoordinateTransform pose,
            Rect region, double minimumStandardDeviation, double minimumCoverage, CancellationToken token)
        {
            int count = 0;
            double avgA = 0, avgB = 0, varianceA = 0, varianceB = 0, covariance = 0;
            for (int y = region.Y; y < region.Y + region.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = region.X; x < region.X + region.Width; x++)
                {
                    if (((x - region.X) & 1023) == 0) token.ThrowIfCancellationRequested();
                    Point2d q;
                    try { q = pose.TransformPoint(new Point2d(x, y)); }
                    catch (OverflowException) { continue; }
                    if (!sampler.TrySample(q.X, q.Y, out double b)) continue;
                    double a = reference.At<byte>(y, x);
                    count++;
                    double da = a - avgA, db = b - avgB;
                    avgA += da / count;
                    avgB += db / count;
                    varianceA += da * (a - avgA);
                    varianceB += db * (b - avgB);
                    covariance += da * (b - avgB);
                }
            }
            double floor = minimumStandardDeviation * minimumStandardDeviation * count;
            double? score = null;
            if (count >= 2 && count >= minimumCoverage * ((long)region.Width * region.Height)
                && varianceA > 0 && varianceB > 0 && varianceA >= floor && varianceB >= floor)
                score = Math.Max(-1, Math.Min(1, covariance / Math.Sqrt(varianceA * varianceB)));
            return new PoseWitnessObservation(region, count, score);
        }
    }
}
