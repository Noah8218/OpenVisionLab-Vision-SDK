using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Immutable measurements from a single original gray8 region. Ratios use all region pixels as the denominator.</summary>
    public sealed class GrayRegionStatisticsEvidence
    {
        internal GrayRegionStatisticsEvidence(Rect roi, int lowThreshold, int highThreshold, long lowCount, long highCount,
            int p05, int p95, double horizontalDifferenceSum, double verticalDifferenceSum)
        {
            AppliedRoi = roi;
            LowClipThreshold = lowThreshold;
            HighClipThreshold = highThreshold;
            LowClippedCount = lowCount;
            HighClippedCount = highCount;
            P05 = p05;
            P95 = p95;
            if (HorizontalPairCount > 0) MeanAbsDx = horizontalDifferenceSum / HorizontalPairCount;
            if (VerticalPairCount > 0) MeanAbsDy = verticalDifferenceSum / VerticalPairCount;
        }

        public Rect AppliedRoi { get; }
        public int LowClipThreshold { get; }
        public int HighClipThreshold { get; }
        public long PixelCount => (long)AppliedRoi.Width * AppliedRoi.Height;
        public long LowClippedCount { get; }
        public long HighClippedCount { get; }
        public double LowClippedRatio => (double)LowClippedCount / PixelCount;
        public double HighClippedRatio => (double)HighClippedCount / PixelCount;
        /// <summary>Gray level at nearest rank ceil(0.05 * pixel count), counting from one.</summary>
        public int P05 { get; }
        /// <summary>Gray level at nearest rank ceil(0.95 * pixel count), counting from one.</summary>
        public int P95 { get; }
        public int RobustContrast => P95 - P05;
        public long HorizontalPairCount => (long)(AppliedRoi.Width - 1) * AppliedRoi.Height;
        public long VerticalPairCount => (long)(AppliedRoi.Height - 1) * AppliedRoi.Width;
        /// <summary>Mean absolute difference of consecutive horizontal gray values within the ROI, or null for a single column.</summary>
        public double? MeanAbsDx { get; }
        /// <summary>Mean absolute difference of consecutive vertical gray values within the ROI, or null for a single row.</summary>
        public double? MeanAbsDy { get; }
    }
}
