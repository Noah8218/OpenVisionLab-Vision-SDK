using System;
using System.Threading;
using OpenVisionLab.Vision3D.Geometry;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public enum ProjectiveDepthStatus
    {
        NoRenderedSurface, InsufficientSupport, FreeSpaceContradiction, Accepted
    }

    public sealed class ProjectiveDepthEvidence
    {
        internal ProjectiveDepthEvidence(int supported, int conflicting, int occluded, int missing,
            int minimumSupport, double minimumSupportedFraction, double minimumAgreement)
        {
            SupportedPixels = supported;
            FreeSpaceConflictPixels = conflicting;
            ForegroundOccludedPixels = occluded;
            MissingDepthPixels = missing;
            RenderedPixels = supported + conflicting + occluded + missing;
            TestablePixels = supported + conflicting;
            if (RenderedPixels > 0) SupportedFraction = (double)supported / RenderedPixels;
            if (TestablePixels > 0) AgreementAmongTestable = (double)supported / TestablePixels;

            if (RenderedPixels == 0) Status = ProjectiveDepthStatus.NoRenderedSurface;
            else if (supported < minimumSupport || SupportedFraction < minimumSupportedFraction)
                Status = ProjectiveDepthStatus.InsufficientSupport;
            else if (AgreementAmongTestable < minimumAgreement) Status = ProjectiveDepthStatus.FreeSpaceContradiction;
            else Status = ProjectiveDepthStatus.Accepted;
        }

        public int RenderedPixels { get; }
        public int TestablePixels { get; }
        public int SupportedPixels { get; }
        public int FreeSpaceConflictPixels { get; }
        public int ForegroundOccludedPixels { get; }
        public int MissingDepthPixels { get; }
        public double? SupportedFraction { get; }
        public double? AgreementAmongTestable { get; }
        public ProjectiveDepthStatus Status { get; }
    }

    /// <summary>Checks the frontmost rendered optical Z for a proposed pose against a registered optical-Z image.
    /// The caller owns camera projection, the candidate surface and acceptance limits. A positive measurement
    /// in front of the model can occlude it. A measurement behind it places the model in observed free space.
    /// Depths and the inclusive tolerance use the same height unit. Zero and NaN denote absent depth.</summary>
    public static class ProjectiveDepthConsistency
    {
        public static ProjectiveDepthEvidence Evaluate(HeightMap3D rendered, HeightMap3D observed, double depthTolerance,
            int minimumSupportedPixels, double minimumSupportedFraction, double minimumAgreementAmongTestable,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rendered == null) throw new ArgumentNullException(nameof(rendered));
            if (observed == null) throw new ArgumentNullException(nameof(observed));
            if (rendered.Rows != observed.Rows || rendered.Columns != observed.Columns ||
                rendered.OriginX != observed.OriginX || rendered.OriginY != observed.OriginY ||
                rendered.ColumnPitch != observed.ColumnPitch || rendered.RowPitch != observed.RowPitch ||
                rendered.PlanarUnit != observed.PlanarUnit || rendered.HeightUnit != observed.HeightUnit ||
                rendered.FrameId != observed.FrameId)
                throw new ArgumentException("Camera grid, units and coordinate frame must match.", nameof(observed));
            if (!(depthTolerance >= 0) || double.IsInfinity(depthTolerance)) throw new ArgumentOutOfRangeException(nameof(depthTolerance));
            if (minimumSupportedPixels < 1) throw new ArgumentOutOfRangeException(nameof(minimumSupportedPixels));
            if (!(minimumSupportedFraction >= 0 && minimumSupportedFraction <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumSupportedFraction));
            if (!(minimumAgreementAmongTestable > 0 && minimumAgreementAmongTestable <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumAgreementAmongTestable));

            var model = rendered.RowMajorValues;
            var image = observed.RowMajorValues;
            int supported = 0, conflict = 0, occluded = 0, missing = 0;
            for (int i = 0; i < model.Count; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                double z = model[i], depth = image[i];
                if (z < 0) throw new ArgumentException("Optical depth cannot be negative.", nameof(rendered));
                if (depth < 0) throw new ArgumentException("Optical depth cannot be negative.", nameof(observed));
                if (!(z > 0)) continue;
                if (!(depth > 0)) missing++;
                else
                {
                    double difference = depth - z;
                    if (difference < -depthTolerance) occluded++;
                    else if (difference > depthTolerance) conflict++;
                    else supported++;
                }
            }
            return new ProjectiveDepthEvidence(supported, conflict, occluded, missing, minimumSupportedPixels,
                minimumSupportedFraction, minimumAgreementAmongTestable);
        }
    }
}
