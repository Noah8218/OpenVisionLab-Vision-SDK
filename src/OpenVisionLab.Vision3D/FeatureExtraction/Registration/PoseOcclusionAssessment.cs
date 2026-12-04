using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public sealed class OccludedPoseCase
    {
        public OccludedPoseCase(string id, double visibleFraction, bool estimatorAccepted, WorkPointPoseResult comparison)
        {
            Id = id; VisibleFraction = visibleFraction; EstimatorAccepted = estimatorAccepted; Comparison = comparison;
        }
        public string Id { get; }
        public double VisibleFraction { get; }
        public bool EstimatorAccepted { get; }
        public WorkPointPoseResult Comparison { get; }
    }

    public sealed class PoseOcclusionBin
    {
        internal PoseOcclusionBin(double lower, double upper) { LowerOcclusion = lower; UpperOcclusion = upper; }
        public double LowerOcclusion { get; }
        public double UpperOcclusion { get; }
        public int Cases { get; internal set; }
        public int NoAcceptedPose { get; internal set; }
        public int CorrectlyAccepted { get; internal set; }
        public int FalselyAccepted { get; internal set; }
        public int AcceptedWithoutReference { get; internal set; }
    }

    /// <summary>Counts independent work-point validation outcomes by occluded fraction (1 - visible fraction).
    /// Bins are (previous upper, upper], with 0 included in the first bin. Unverifiable acceptances
    /// retain their own count. The dataset supplies visibility, reference poses and estimator decisions.</summary>
    public static class PoseOcclusionAssessment
    {
        public static IReadOnlyList<PoseOcclusionBin> Summarize(IReadOnlyList<OccludedPoseCase> cases, IReadOnlyList<double> upperBounds,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cases == null) throw new ArgumentNullException(nameof(cases));
            if (upperBounds == null) throw new ArgumentNullException(nameof(upperBounds));
            if (upperBounds.Count == 0 || upperBounds[upperBounds.Count - 1] != 1)
                throw new ArgumentException("Bin bounds must end at full occlusion.", nameof(upperBounds));
            var bins = new PoseOcclusionBin[upperBounds.Count];
            double lower = 0;
            for (int i = 0; i < bins.Length; i++)
            {
                double upper = upperBounds[i];
                if (!(upper > lower && upper <= 1)) throw new ArgumentException("Use strictly increasing bounds inside (0,1].", nameof(upperBounds));
                bins[i] = new PoseOcclusionBin(lower, upper);
                lower = upper;
            }
            var observed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in cases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item == null || string.IsNullOrWhiteSpace(item.Id) || !observed.Add(item.Id) || !(item.VisibleFraction >= 0 && item.VisibleFraction <= 1))
                    throw new ArgumentException("Each observation must have a unique ID and a finite visible fraction in [0,1].", nameof(cases));
                double occlusion = 1 - item.VisibleFraction;
                int i = 0;
                while (occlusion > bins[i].UpperOcclusion) i++;
                var bin = bins[i];
                bin.Cases++;
                if (!item.EstimatorAccepted) bin.NoAcceptedPose++;
                else if (item.Comparison == null || !item.Comparison.Pose.Success || !item.Comparison.MaximumWorkPointError.HasValue) bin.AcceptedWithoutReference++;
                else if (item.Comparison.Accepted) bin.CorrectlyAccepted++;
                else bin.FalselyAccepted++;
            }
            return Array.AsReadOnly(bins);
        }
    }
}
