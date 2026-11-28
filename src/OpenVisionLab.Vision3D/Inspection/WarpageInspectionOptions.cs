using OpenVisionLab.Vision3D.Geometry;

namespace OpenVisionLab.Vision3D.Inspection
{
    public sealed class WarpageInspectionOptions
    {
        public HeightMapRoi? Roi { get; set; }

        public double MaximumPeakToValley { get; set; }

        public double? MaximumRms { get; set; }

        public int MinimumValidSamples { get; set; } = 3;

        /// <summary>
        /// Fraction of ROI samples excluded from each end of the sorted plane-fit residuals
        /// before peak-to-valley is evaluated. 0 (default) keeps the full range, so a single
        /// flying pixel can set the result. Valid range is [0, 0.5). The excluded count per
        /// end is floor(fraction * validSampleCount). Only peak-to-valley is trimmed; the plane
        /// fit, RMS and the minimum/maximum residual metrics still use every valid sample.
        /// </summary>
        public double PeakToValleyTrimFraction { get; set; }

        public double MinimumValidCoverageRatio { get; set; }

        public HeightMapInputRequirements InputRequirements { get; set; }
    }
}
