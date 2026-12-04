using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>One training-region decision, in evaluation precedence order.</summary>
    public enum EdgeFeatureRegionStatus
    {
        MissingModelPoints, InsufficientPositiveFrames, InsufficientNegativeFrames, LowPositiveSupport, ExcessNegativeSupport, Accepted
    }

    /// <summary>Immutable point-by-frame support counts and the caller's decision for one region of a frozen model.</summary>
    /// <remarks>Accepted denotes satisfaction of the declared cohort thresholds at supplied poses. It is not a probability of physical visibility or a machine disposition.</remarks>
    public sealed class EdgeFeatureRegionEvaluation
    {
        internal EdgeFeatureRegionEvaluation(EdgeFeatureStabilityReport report, Rect region, int pointCount, long positiveSupport, long negativeSupport,
            int minimumPositiveFrames, double minimumPositiveSupportFraction, double? maximumNegativeSupportFraction, int minimumNegativeFrames)
        {
            ModelSha256 = report.ModelSha256;
            MinimumAlignedCosine = report.MinimumAlignedCosine;
            MinimumInterpolatedUnitMagnitude = report.MinimumInterpolatedUnitMagnitude;
            Region = region;
            ModelPointCount = pointCount;
            PositiveFrameCount = report.PositiveFrameCount;
            NegativeFrameCount = report.NegativeFrameCount;
            PositiveSupportedCount = positiveSupport;
            NegativeSupportedCount = negativeSupport;
            MinimumPositiveFrames = minimumPositiveFrames;
            MinimumPositiveSupportFraction = minimumPositiveSupportFraction;
            MaximumNegativeSupportFraction = maximumNegativeSupportFraction;
            MinimumNegativeFrames = minimumNegativeFrames;

            if (pointCount == 0) Status = EdgeFeatureRegionStatus.MissingModelPoints;
            else if (PositiveFrameCount < minimumPositiveFrames) Status = EdgeFeatureRegionStatus.InsufficientPositiveFrames;
            else if (maximumNegativeSupportFraction.HasValue && NegativeFrameCount < minimumNegativeFrames) Status = EdgeFeatureRegionStatus.InsufficientNegativeFrames;
            else if (PositiveSupportFraction.Value < minimumPositiveSupportFraction) Status = EdgeFeatureRegionStatus.LowPositiveSupport;
            else if (maximumNegativeSupportFraction.HasValue && NegativeSupportFraction.Value > maximumNegativeSupportFraction.Value) Status = EdgeFeatureRegionStatus.ExcessNegativeSupport;
            else Status = EdgeFeatureRegionStatus.Accepted;
        }

        public string ModelSha256 { get; }
        public double MinimumAlignedCosine { get; }
        public double MinimumInterpolatedUnitMagnitude { get; }
        public Rect Region { get; }
        public int ModelPointCount { get; }
        public int PositiveFrameCount { get; }
        public int NegativeFrameCount { get; }
        public long PositiveSupportedCount { get; }
        public long NegativeSupportedCount { get; }
        public long PositivePointFrameCount => (long)ModelPointCount * PositiveFrameCount;
        public long NegativePointFrameCount => (long)ModelPointCount * NegativeFrameCount;
        /// <summary>Supported positive point/frame pairs divided by all positive pairs. Empty denominator gives null.</summary>
        public double? PositiveSupportFraction => PositivePointFrameCount == 0 ? (double?)null : (double)PositiveSupportedCount / PositivePointFrameCount;
        /// <summary>Supported negative point/frame pairs divided by all negative pairs. Empty denominator gives null, even when the negative gate is disabled.</summary>
        public double? NegativeSupportFraction => NegativePointFrameCount == 0 ? (double?)null : (double)NegativeSupportedCount / NegativePointFrameCount;
        public int MinimumPositiveFrames { get; }
        public double MinimumPositiveSupportFraction { get; }
        public int MinimumNegativeFrames { get; }
        public double? MaximumNegativeSupportFraction { get; }
        public EdgeFeatureRegionStatus Status { get; }
        public bool Accepted => Status == EdgeFeatureRegionStatus.Accepted;
    }
}
