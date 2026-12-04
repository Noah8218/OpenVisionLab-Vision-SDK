using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Counts supported points in each required region at one caller-supplied pose.</summary>
    public sealed class EdgeFeatureJointFrame
    {
        internal EdgeFeatureJointFrame(EdgeFeatureFrameRole role, EdgeFeatureSupportEvidence evidence, int[] supported, bool all)
        {
            Role = role; DecodedFrameSha256 = evidence.DecodedFrameSha256; Center = evidence.TemplateCenter;
            AngleDegrees = evidence.AngleDegrees; Scale = evidence.Scale; PolarityReversed = evidence.PolarityReversed;
            SupportedPointCounts = Array.AsReadOnly(supported); AllRegionsSupported = all;
        }
        public EdgeFeatureFrameRole Role { get; }
        public string DecodedFrameSha256 { get; }
        public Point2d Center { get; }
        public double AngleDegrees { get; }
        public double Scale { get; }
        public bool PolarityReversed { get; }
        public IReadOnlyList<int> SupportedPointCounts { get; }
        public bool AllRegionsSupported { get; }
    }

    /// <summary>Joint region support at the same pose in the same frame, with point and frame denominators.
    /// This training diagnostic retains compact per-frame counts and the corresponding ordinary cohort report.</summary>
    public sealed class EdgeFeatureJointSupport
    {
        private EdgeFeatureJointSupport(EdgeFeatureStabilityReport cohort, Rect[] regions, int[] counts,
            double minimumFraction, List<EdgeFeatureJointFrame> frames)
        {
            Cohort = cohort; Regions = Array.AsReadOnly(regions); RegionPointCounts = Array.AsReadOnly(counts);
            MinimumRegionFraction = minimumFraction; Frames = frames.AsReadOnly();
            PositiveJointFrames = frames.Count(f => f.Role == EdgeFeatureFrameRole.Positive && f.AllRegionsSupported);
            NegativeJointFrames = frames.Count(f => f.Role == EdgeFeatureFrameRole.Negative && f.AllRegionsSupported);
        }
        public EdgeFeatureStabilityReport Cohort { get; }
        public IReadOnlyList<Rect> Regions { get; }
        public IReadOnlyList<int> RegionPointCounts { get; }
        public double MinimumRegionFraction { get; }
        public IReadOnlyList<EdgeFeatureJointFrame> Frames { get; }
        public int PositiveJointFrames { get; }
        public int NegativeJointFrames { get; }
        public double? PositiveJointFraction => Cohort.PositiveFrameCount > 0 ? (double)PositiveJointFrames / Cohort.PositiveFrameCount : (double?)null;
        public double? NegativeJointFraction => Cohort.NegativeFrameCount > 0 ? (double)NegativeJointFrames / Cohort.NegativeFrameCount : (double?)null;

        /// <summary>Each nonempty half-open region needs at least the given fraction of all its learned points.
        /// A region without model points never passes. Overlaps count independently, once per region.
        /// Each decoded frame can be admitted once across both roles. Absent roles have null fractions.</summary>
        public static EdgeFeatureJointSupport Evaluate(EdgeTemplateModelArtifact model, IReadOnlyList<Rect> requiredRegions,
            IEnumerable<KeyValuePair<EdgeFeatureFrameRole, EdgeFeatureSupportEvidence>> frames, double minimumAlignedCosine,
            double minimumInterpolatedUnitMagnitude, double minimumRegionFraction, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (frames == null) throw new ArgumentNullException(nameof(frames));
            if (requiredRegions == null) throw new ArgumentNullException(nameof(requiredRegions));
            if (requiredRegions.Count == 0) throw new ArgumentException("At least one required region is needed.", nameof(requiredRegions));
            if (!(minimumRegionFraction > 0 && minimumRegionFraction <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumRegionFraction));
            var cohort = new EdgeFeatureStabilityCohort(model, minimumAlignedCosine, minimumInterpolatedUnitMagnitude, cancellationToken);
            Rect[] regions = requiredRegions.ToArray();
            var indices = new int[regions.Length][];
            for (int i = 0; i < regions.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Rect region = regions[i];
                if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
                    (long)region.X + region.Width > model.Width || (long)region.Y + region.Height > model.Height)
                    throw new ArgumentOutOfRangeException(nameof(requiredRegions), "A required region exceeds the frozen template.");
                var members = new List<int>();
                for (int j = 0; j < model.Points.Count; j++)
                {
                    if ((j & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var point = model.Points[j];
                    if (region.Contains(new Point(point.X, point.Y))) members.Add(j);
                }
                indices[i] = members.ToArray();
            }
            var counts = indices.Select(points => points.Length).ToArray();
            var observations = new List<EdgeFeatureJointFrame>();
            foreach (var frame in frames)
            {
                cohort.AddFrame(frame.Key, frame.Value, cancellationToken);
                var supported = new int[regions.Length];
                bool all = true;
                for (int i = 0; i < regions.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (int j in indices[i])
                        if (frame.Value.Points[j].MeetsSupportThresholds(minimumAlignedCosine, minimumInterpolatedUnitMagnitude)) supported[i]++;
                    if (counts[i] == 0 || (double)supported[i] / counts[i] < minimumRegionFraction) all = false;
                }
                observations.Add(new EdgeFeatureJointFrame(frame.Key, frame.Value, supported, all));
            }
            return new EdgeFeatureJointSupport(cohort.Finish(cancellationToken), regions, counts, minimumRegionFraction, observations);
        }
    }
}
