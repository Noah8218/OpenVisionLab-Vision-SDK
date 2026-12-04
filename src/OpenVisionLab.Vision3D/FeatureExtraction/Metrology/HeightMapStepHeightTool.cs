using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;
using System;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public enum HeightMapStepHeightStatus
    {
        Measured, InvalidInput, InputContractMismatch, InvalidRoi, OverlappingRois, InsufficientCoverage, Unrepresentable
    }

    /// <summary>Raw finite-sample evidence in one declared plateau ROI. An unavailable mean or extremum is null.</summary>
    public sealed class HeightMapStepPlateauEvidence
    {
        internal HeightMapStepPlateauEvidence(HeightMapRoi roi, HeightMapRegionStatisticsResult statistics, int minimumCount, double minimumCoverage)
        {
            Roi = roi;
            TotalCellCount = statistics.TotalCellCount;
            ValidCellCount = statistics.FiniteCellCount;
            ValidCoverageRatio = statistics.FiniteCoverageRatio;
            MeetsCoverageRequirements = ValidCellCount >= minimumCount && ValidCoverageRatio >= minimumCoverage;
            if (statistics.HasFiniteSamples)
            {
                MinimumHeight = statistics.Minimum;
                MaximumHeight = statistics.Maximum;
                double mean = statistics.Mean;
                // The mean of a constant plateau is its exact height, even when summing many finite copies would overflow.
                if (statistics.Minimum == statistics.Maximum) MeanHeight = statistics.Minimum;
                else if (HeightMapRegionStatisticsTool.IsFinite(mean)) MeanHeight = Math.Max(statistics.Minimum, Math.Min(statistics.Maximum, mean));
            }
        }

        public HeightMapRoi Roi { get; }
        public int TotalCellCount { get; }
        public int ValidCellCount { get; }
        public int MissingCellCount => TotalCellCount - ValidCellCount;
        public double ValidCoverageRatio { get; }
        public bool MeetsCoverageRequirements { get; }
        public double? MeanHeight { get; }
        public double? MinimumHeight { get; }
        public double? MaximumHeight { get; }
    }

    public sealed class HeightMapStepHeightResult
    {
        internal HeightMapStepHeightResult(HeightMap3D source, HeightMapStepHeightStatus status, int minimumValidSamples, double minimumCoverage,
            HeightMapStepPlateauEvidence reference, HeightMapStepPlateauEvidence measurement, double? signedStepHeight)
        {
            Status = status;
            SourceId = source?.SourceId;
            FrameId = source?.FrameId;
            PlanarUnit = source?.PlanarUnit;
            HeightUnit = source?.HeightUnit;
            MinimumValidSamples = minimumValidSamples;
            MinimumValidCoverageRatio = minimumCoverage;
            Reference = reference;
            Measurement = measurement;
            SignedStepHeight = signedStepHeight;
        }

        public HeightMapStepHeightStatus Status { get; }
        public bool Success => Status == HeightMapStepHeightStatus.Measured;
        public string SourceId { get; }
        public string FrameId { get; }
        public string PlanarUnit { get; }
        public string HeightUnit { get; }
        public int MinimumValidSamples { get; }
        public double MinimumValidCoverageRatio { get; }
        public HeightMapStepPlateauEvidence Reference { get; }
        public HeightMapStepPlateauEvidence Measurement { get; }
        /// <summary>Mean scalar height of the measurement plateau minus that of the reference plateau, in HeightUnit.</summary>
        public double? SignedStepHeight { get; }
    }

    /// <summary>Measures signed vertical step height on an already leveled, regular scalar height map.
    /// The caller supplies two disjoint plateau regions in the same declared frame.</summary>
    /// <remarks>Raw counts and extrema describe the sampled ROIs. They do not certify that surfaces are flat,
    /// level or calibrated. A slope across the ROIs contributes to the returned height difference.
    /// Calibration, plateau selection and tolerance decisions remain with the caller.</remarks>
    public sealed class HeightMapStepHeightTool
    {
        public HeightMapStepHeightResult Execute(HeightMap3D source, HeightMapRoi referenceRoi, HeightMapRoi measurementRoi,
            HeightMapInputRequirements requirements, int minimumValidSamples, double minimumValidCoverageRatio,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            HeightMapStepHeightResult Result(HeightMapStepHeightStatus status, HeightMapStepPlateauEvidence reference = null,
                HeightMapStepPlateauEvidence measurement = null, double? step = null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new HeightMapStepHeightResult(source, status, minimumValidSamples, minimumValidCoverageRatio, reference, measurement, step);
            }

            if (source == null || requirements == null || minimumValidSamples <= 0 ||
                !HeightMapRegionStatisticsTool.IsFinite(minimumValidCoverageRatio) || minimumValidCoverageRatio < 0 || minimumValidCoverageRatio > 1)
                return Result(HeightMapStepHeightStatus.InvalidInput);
            if (!string.Equals(source.PlanarUnit, requirements.PlanarUnit, StringComparison.Ordinal) ||
                !string.Equals(source.HeightUnit, requirements.HeightUnit, StringComparison.Ordinal) ||
                !string.Equals(source.FrameId, requirements.FrameId, StringComparison.Ordinal))
                return Result(HeightMapStepHeightStatus.InputContractMismatch);
            if (!referenceRoi.IsValidFor(source) || !measurementRoi.IsValidFor(source)) return Result(HeightMapStepHeightStatus.InvalidRoi);
            if (referenceRoi.Row < measurementRoi.Row + measurementRoi.RowCount && measurementRoi.Row < referenceRoi.Row + referenceRoi.RowCount &&
                referenceRoi.Column < measurementRoi.Column + measurementRoi.ColumnCount && measurementRoi.Column < referenceRoi.Column + referenceRoi.ColumnCount)
                return Result(HeightMapStepHeightStatus.OverlappingRois);

            var values = source.RowMajorValues;
            var statistics = new HeightMapRegionStatisticsTool();
            HeightMapStepPlateauEvidence Observe(HeightMapRoi roi)
            {
                var region = new HeightGridRegion(roi.Row, roi.Column, roi.RowCount, roi.ColumnCount);
                var result = statistics.ExecuteForMean(source.Rows, source.Columns, values, region, cancellationToken);
                return new HeightMapStepPlateauEvidence(roi, result, minimumValidSamples, minimumValidCoverageRatio);
            }
            var referencePlateau = Observe(referenceRoi);
            var measurementPlateau = Observe(measurementRoi);
            if (!referencePlateau.MeetsCoverageRequirements || !measurementPlateau.MeetsCoverageRequirements)
                return Result(HeightMapStepHeightStatus.InsufficientCoverage, referencePlateau, measurementPlateau);
            double? difference = measurementPlateau.MeanHeight - referencePlateau.MeanHeight;
            if (!difference.HasValue || !HeightMapRegionStatisticsTool.IsFinite(difference.Value))
                return Result(HeightMapStepHeightStatus.Unrepresentable, referencePlateau, measurementPlateau);
            return Result(HeightMapStepHeightStatus.Measured, referencePlateau, measurementPlateau, difference);
        }
    }
}
