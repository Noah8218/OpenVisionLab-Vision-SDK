using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;
using System;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public enum HeightMapBeadProfileStatus
    {
        InvalidInput, Measured, InputContractMismatch, OutsideGrid, InsufficientCoverage,
        NoBead, OpenBead, MultipleBeads, Unrepresentable
    }

    public sealed class HeightMapBeadProfileResult
    {
        internal HeightMapBeadProfileResult(HeightMapBeadProfileStatus status, HeightMapLineProfileResult profile, double? peak = null)
        {
            Status = status;
            Profile = profile;
            PeakExcessHeight = peak;
        }

        public HeightMapBeadProfileStatus Status { get; }
        public bool Success => Status == HeightMapBeadProfileStatus.Measured;
        public HeightMapLineProfileResult Profile { get; }
        public double? Width => Success ? Profile.LengthAboveLevel : null;
        public double? PeakExcessHeight { get; }
        public double? ExcessArea => Success ? Profile.PositiveExcessIntegral : null;
    }

    /// <summary>Measures one connected interval above a declared baseline on a fully supported,
    /// piecewise-linear line profile. Both endpoints must be at or below baseline.
    /// Width uses the planar unit, peak uses the height unit, and area uses their product.</summary>
    public sealed class HeightMapBeadProfileTool
    {
        public HeightMapBeadProfileResult Execute(HeightMap3D source, double startX, double startY, double endX, double endY,
            int sampleCount, double baseline, HeightMapInputRequirements requirements, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source == null || requirements == null) return new HeightMapBeadProfileResult(HeightMapBeadProfileStatus.InvalidInput, null);
            if (!string.Equals(source.PlanarUnit, requirements.PlanarUnit, StringComparison.Ordinal) ||
                !string.Equals(source.HeightUnit, requirements.HeightUnit, StringComparison.Ordinal) ||
                !string.Equals(source.FrameId, requirements.FrameId, StringComparison.Ordinal))
                return new HeightMapBeadProfileResult(HeightMapBeadProfileStatus.InputContractMismatch, null);

            var profile = new HeightMapLineProfileTool().Execute(source, startX, startY, endX, endY, sampleCount, baseline, false, cancellationToken);
            HeightMapBeadProfileResult Result(HeightMapBeadProfileStatus status, double? peak = null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new HeightMapBeadProfileResult(status, profile, peak);
            }
            switch (profile.Status)
            {
                case HeightMapLineProfileStatus.Measured: break;
                case HeightMapLineProfileStatus.InvalidInput: return Result(HeightMapBeadProfileStatus.InvalidInput);
                case HeightMapLineProfileStatus.OutsideGrid: return Result(HeightMapBeadProfileStatus.OutsideGrid);
                case HeightMapLineProfileStatus.Unrepresentable: return Result(HeightMapBeadProfileStatus.Unrepresentable);
                default: return Result(HeightMapBeadProfileStatus.InsufficientCoverage);
            }

            var samples = profile.Samples;
            if (samples[0].Height > baseline || samples[samples.Count - 1].Height > baseline)
                return Result(HeightMapBeadProfileStatus.OpenBead);
            int runs = 0;
            double maximum = baseline;
            for (int i = 1; i < samples.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double height = samples[i].Height;
                if (height > baseline && samples[i - 1].Height <= baseline && ++runs > 1)
                    return Result(HeightMapBeadProfileStatus.MultipleBeads);
                maximum = Math.Max(maximum, height);
            }

            if (runs == 0) return Result(HeightMapBeadProfileStatus.NoBead);
            double peakExcess = maximum - baseline;
            if (!HeightMapRegionStatisticsTool.IsFinite(peakExcess) || !(profile.LengthAboveLevel > 0) || !(profile.PositiveExcessIntegral > 0))
                return Result(HeightMapBeadProfileStatus.Unrepresentable);
            return Result(HeightMapBeadProfileStatus.Measured, peakExcess);
        }
    }
}
