using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    public enum EdgeFeatureSupportStatus { Outside, NoDirectionalSupport, Observed }

    /// <summary>Diagnostic observation of one base-model point. IDs follow the order of the exact learned artifact supplied.</summary>
    public readonly struct EdgeFeatureSupportPoint
    {
        internal EdgeFeatureSupportPoint(int pointId, Point templatePoint, Point2d sourcePoint, EdgeFeatureSupportStatus status,
            double? interpolatedUnitMagnitude, double? rawSignedCosine, bool reversed)
        {
            PointId = pointId;
            TemplatePoint = templatePoint;
            SourcePoint = sourcePoint;
            Status = status;
            InterpolatedUnitMagnitude = interpolatedUnitMagnitude;
            RawSignedCosine = rawSignedCosine;
            AlignedCosine = reversed ? -rawSignedCosine : rawSignedCosine;
        }

        public int PointId { get; }
        public Point TemplatePoint { get; }
        public Point2d SourcePoint { get; }
        public EdgeFeatureSupportStatus Status { get; }
        /// <summary>Length of the bilinearly interpolated, thresholded unit-gradient vector (0..1). This is not the Sobel contrast magnitude.</summary>
        public double? InterpolatedUnitMagnitude { get; }
        public double? RawSignedCosine { get; }
        /// <summary>RawSignedCosine with the caller's one polarity choice applied to the entire observation.</summary>
        public double? AlignedCosine { get; }

        internal bool MeetsSupportThresholds(double minimumCosine, double minimumMagnitude) =>
            Status == EdgeFeatureSupportStatus.Observed && AlignedCosine >= minimumCosine && InterpolatedUnitMagnitude >= minimumMagnitude;
    }

    /// <summary>Independent snapshot at a supplied continuous pose. Observed denotes a nonzero directional sample, not physical visibility or a match decision.</summary>
    public sealed class EdgeFeatureSupportEvidence
    {
        internal EdgeFeatureSupportEvidence(string modelSourceId, string modelSha256, string decodedFrameSha256, Size inputImageSize, Rect searchRoi, Point2d templateCenter,
            double angleDegrees, double scale, bool polarityReversed, double minimumGradientMagnitude,
            EdgeFeatureSupportPoint[] points, int outsideCount, int observedCount, double rawSum)
        {
            ModelSourceId = modelSourceId;
            ModelSha256 = modelSha256;
            DecodedFrameSha256 = decodedFrameSha256;
            InputImageSize = inputImageSize;
            SearchRoi = searchRoi;
            TemplateCenter = templateCenter;
            AngleDegrees = angleDegrees;
            Scale = scale;
            PolarityReversed = polarityReversed;
            MinimumGradientMagnitude = minimumGradientMagnitude;
            Points = Array.AsReadOnly(points);
            OutsideCount = outsideCount;
            ObservedCount = observedCount;
            MeanRawContribution = rawSum / points.Length;
            MeanAlignedContribution = polarityReversed ? -MeanRawContribution : MeanRawContribution;
            if (observedCount > 0)
            {
                MeanObservedRawCosine = rawSum / observedCount;
                MeanObservedAlignedCosine = polarityReversed ? -MeanObservedRawCosine : MeanObservedRawCosine;
            }
        }

        /// <summary>Source label from the supplied artifact. For cross-frame point identity, retain the hash of that exact encoded artifact.</summary>
        public string ModelSourceId { get; }
        /// <summary>Uppercase SHA-256 of the canonical complete encoded OVEM artifact, including its trailing integrity digest.</summary>
        public string ModelSha256 { get; }
        /// <summary>Uppercase SHA-256 of ASCII OVL-EdgeFeatureSupport:decoded-u8:v1 followed by a NUL byte, little-endian Int32 width, height and channels, then every tightly packed row's original 8-bit channel bytes, top to bottom. Encoding, padding, cropping for search, and preprocessing are excluded.</summary>
        public string DecodedFrameSha256 { get; }
        public Size InputImageSize { get; }
        public Rect SearchRoi { get; }
        public Point2d TemplateCenter { get; }
        public double AngleDegrees { get; }
        public double Scale { get; }
        public bool PolarityReversed { get; }
        public double MinimumGradientMagnitude { get; }
        public IReadOnlyList<EdgeFeatureSupportPoint> Points { get; }
        public int ModelPointCount => Points.Count;
        public int OutsideCount { get; }
        public int ObservedCount { get; }
        public int NoDirectionalSupportCount => ModelPointCount - OutsideCount - ObservedCount;
        public double ObservedFraction => (double)ObservedCount / ModelPointCount;
        /// <summary>Sum of raw point cosines divided by the total number of learned points. Unobserved points contribute zero.</summary>
        public double MeanRawContribution { get; }
        public double MeanAlignedContribution { get; }
        /// <summary>Mean over observed points only; null when there are none.</summary>
        public double? MeanObservedRawCosine { get; }
        public double? MeanObservedAlignedCosine { get; }
    }
}
