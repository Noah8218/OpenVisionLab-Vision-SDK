using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Role assigned by the caller for a training frame and its evaluated pose.</summary>
    public enum EdgeFeatureFrameRole { Positive, Negative }

    /// <summary>Unweighted observations of one frozen feature for one labeled role. Empty denominators produce null.</summary>
    public readonly struct EdgeFeatureRoleStatistics
    {
        internal EdgeFeatureRoleStatistics(int frames, int observed, int outside, int supported, double rawSum, double alignedSum)
        {
            FrameCount = frames; ObservedCount = observed; OutsideCount = outside; SupportedCount = supported;
            MeanObservedRawCosine = observed > 0 ? rawSum / observed : (double?)null;
            MeanObservedAlignedCosine = observed > 0 ? alignedSum / observed : (double?)null;
        }

        public int FrameCount { get; }
        public int OutsideCount { get; }
        public int NoDirectionalSupportCount => FrameCount - OutsideCount - ObservedCount;
        public int ObservedCount { get; }
        /// <summary>Observed frames that meet both the inclusive aligned-cosine and interpolated-unit-magnitude thresholds.</summary>
        public int SupportedCount { get; }
        public double? ObservedFraction => FrameCount > 0 ? (double)ObservedCount / FrameCount : (double?)null;
        public double? SupportedFraction => FrameCount > 0 ? (double)SupportedCount / FrameCount : (double?)null;
        /// <summary>Fraction meeting both thresholds among frames with an observed gradient.</summary>
        public double? AgreementFraction => ObservedCount > 0 ? (double)SupportedCount / ObservedCount : (double?)null;
        public double? MeanObservedRawCosine { get; }
        public double? MeanObservedAlignedCosine { get; }
    }

    public readonly struct EdgeFeatureStabilityPoint
    {
        internal EdgeFeatureStabilityPoint(int id, Point point, EdgeFeatureRoleStatistics positive, EdgeFeatureRoleStatistics negative)
        {
            PointId = id; TemplatePoint = point; Positive = positive; Negative = negative;
        }
        public int PointId { get; }
        public Point TemplatePoint { get; }
        public EdgeFeatureRoleStatistics Positive { get; }
        public EdgeFeatureRoleStatistics Negative { get; }
    }

    /// <summary>Final diagnostic summary for one exact model, preserving base-model point order and labeled decoded-frame identities.</summary>
    public sealed class EdgeFeatureStabilityReport
    {
        internal EdgeFeatureStabilityReport(string modelSha256, Size templateSize, double minCosine, double minMagnitude, int positive, int negative,
            EdgeFeatureStabilityPoint[] points, Dictionary<string, EdgeFeatureFrameRole> admissions)
        {
            ModelSha256 = modelSha256; TemplateSize = templateSize; MinimumAlignedCosine = minCosine; MinimumInterpolatedUnitMagnitude = minMagnitude;
            PositiveFrameCount = positive; NegativeFrameCount = negative;
            Points = Array.AsReadOnly(points);
            FrameRoles = new ReadOnlyDictionary<string, EdgeFeatureFrameRole>(admissions);
        }

        public string ModelSha256 { get; }
        /// <summary>Raster dimensions of the frozen artifact, including margins without learned points.</summary>
        public Size TemplateSize { get; }
        public double MinimumAlignedCosine { get; }
        public double MinimumInterpolatedUnitMagnitude { get; }
        public int PositiveFrameCount { get; }
        public int NegativeFrameCount { get; }
        public IReadOnlyDictionary<string, EdgeFeatureFrameRole> FrameRoles { get; }
        public IReadOnlyList<EdgeFeatureStabilityPoint> Points { get; }

        /// <summary>Checks a template-local rectangle against caller-selected role support fractions and minimum frame counts. The right and bottom boundaries are excluded.</summary>
        /// <remarks>The denominator for each role is all learned points inside the region times all admitted frames of that role.
        /// The negative gate applies only when maximumNegativeSupportFraction has a value. Both configured minimum frame counts must be at least one.
        /// Overlapping regions are evaluated independently; the report and matching model are immutable.</remarks>
        public EdgeFeatureRegionEvaluation EvaluateRegion(Rect region, int minimumPositiveFrames, double minimumPositiveSupportFraction,
            double? maximumNegativeSupportFraction = null, int minimumNegativeFrames = 1)
        {
            long right = (long)region.X + region.Width, bottom = (long)region.Y + region.Height;
            if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 || right > TemplateSize.Width || bottom > TemplateSize.Height)
                throw new ArgumentOutOfRangeException(nameof(region), "The region must be a positive rectangle wholly inside the template.");
            if (minimumPositiveFrames < 1) throw new ArgumentOutOfRangeException(nameof(minimumPositiveFrames));
            if (minimumNegativeFrames < 1) throw new ArgumentOutOfRangeException(nameof(minimumNegativeFrames));
            if (!(minimumPositiveSupportFraction >= 0 && minimumPositiveSupportFraction <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumPositiveSupportFraction));
            if (maximumNegativeSupportFraction.HasValue && !(maximumNegativeSupportFraction.Value >= 0 && maximumNegativeSupportFraction.Value <= 1))
                throw new ArgumentOutOfRangeException(nameof(maximumNegativeSupportFraction));
            int pointCount = 0;
            long positiveSupport = 0, negativeSupport = 0;
            foreach (var point in Points)
            {
                Point p = point.TemplatePoint;
                if (p.X < region.X || p.X >= right || p.Y < region.Y || p.Y >= bottom) continue;
                pointCount++;
                positiveSupport += point.Positive.SupportedCount;
                negativeSupport += point.Negative.SupportedCount;
            }
            return new EdgeFeatureRegionEvaluation(this, region, pointCount, positiveSupport, negativeSupport,
                minimumPositiveFrames, minimumPositiveSupportFraction, maximumNegativeSupportFraction, minimumNegativeFrames);
        }
    }

    /// <summary>Accumulates a caller-labeled training cohort at supplied poses. Frame roles and statistics never train, prune or modify the detector.</summary>
    /// <remarks>Each decoded frame can be admitted only once across both roles. A negative-frame observation describes gradient agreement at the hypothesis supplied by the caller.
    /// These fractions are descriptive counts, not probabilities of visibility, correct identity or physical conformity.
    /// Memory grows with feature count and admitted frame IDs; raw frames and per-frame diagnostic arrays are not retained.</remarks>
    public sealed class EdgeFeatureStabilityCohort
    {
        private readonly object sync = new object();
        private readonly string modelHash;
        private readonly Size templateSize;
        private readonly double minCosine, minMagnitude;
        private readonly IReadOnlyList<EdgeTemplateModelPoint> modelPoints;
        private readonly Dictionary<string, EdgeFeatureFrameRole> admissions = new Dictionary<string, EdgeFeatureFrameRole>(StringComparer.OrdinalIgnoreCase);
        private Totals[] positive, negative;
        private int positiveCount, negativeCount;
        private EdgeFeatureStabilityReport finished;

        public EdgeFeatureStabilityCohort(EdgeTemplateModelArtifact model, double minimumAlignedCosine, double minimumInterpolatedUnitMagnitude,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (model.Points.Count == 0) throw new ArgumentException("A stability cohort needs a nonempty frozen feature set.", nameof(model));
            if (!(minimumAlignedCosine >= -1 && minimumAlignedCosine <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumAlignedCosine));
            if (!(minimumInterpolatedUnitMagnitude >= 0 && minimumInterpolatedUnitMagnitude <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumInterpolatedUnitMagnitude));
            modelHash = model.GetCanonicalSha256(cancellationToken);
            templateSize = new Size(model.Width, model.Height);
            modelPoints = model.Points;
            minCosine = minimumAlignedCosine;
            minMagnitude = minimumInterpolatedUnitMagnitude;
        }

        /// <summary>Admits one complete diagnostics snapshot. Cancellation or validation failure leaves all counts and frame identities unchanged.</summary>
        public void AddFrame(EdgeFeatureFrameRole role, EdgeFeatureSupportEvidence evidence, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (evidence == null) throw new ArgumentNullException(nameof(evidence));
            if (role != EdgeFeatureFrameRole.Positive && role != EdgeFeatureFrameRole.Negative) throw new ArgumentOutOfRangeException(nameof(role));
            lock (sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (finished != null) throw new InvalidOperationException("The stability cohort has been finalized.");
                if (!string.Equals(evidence.ModelSha256, modelHash, StringComparison.OrdinalIgnoreCase) || evidence.ModelPointCount != modelPoints.Count)
                    throw new ArgumentException("Evidence belongs to a different frozen model.", nameof(evidence));
                if (admissions.ContainsKey(evidence.DecodedFrameSha256)) throw new ArgumentException("Decoded frame already admitted to this cohort.", nameof(evidence));
                int count = checked((role == EdgeFeatureFrameRole.Positive ? positiveCount : negativeCount) + 1);
                Totals[] previous = role == EdgeFeatureFrameRole.Positive ? positive : negative;
                Totals[] next = previous == null ? new Totals[modelPoints.Count] : (Totals[])previous.Clone();
                for (int i = 0; i < next.Length; i++)
                {
                    if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    EdgeFeatureSupportPoint p = evidence.Points[i];
                    if (p.PointId != i || p.TemplatePoint.X != modelPoints[i].X || p.TemplatePoint.Y != modelPoints[i].Y)
                        throw new ArgumentException("Evidence point order or template coordinates differ from the frozen model.", nameof(evidence));
                    switch (p.Status)
                    {
                        case EdgeFeatureSupportStatus.Outside: next[i].Outside++; break;
                        case EdgeFeatureSupportStatus.NoDirectionalSupport: break;
                        case EdgeFeatureSupportStatus.Observed:
                            next[i].Observed++;
                            next[i].RawSum += p.RawSignedCosine.Value;
                            next[i].AlignedSum += p.AlignedCosine.Value;
                            if (p.MeetsSupportThresholds(minCosine, minMagnitude)) next[i].Supported++;
                            break;
                        default: throw new ArgumentException("Unexpected feature observation state.", nameof(evidence));
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                admissions.Add(evidence.DecodedFrameSha256, role);
                if (role == EdgeFeatureFrameRole.Positive) { positive = next; positiveCount = count; }
                else { negative = next; negativeCount = count; }
            }
        }

        /// <summary>Freezes all observations and returns their immutable report. Repeated calls return the same report.</summary>
        public EdgeFeatureStabilityReport Finish(CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (finished != null) return finished;
                var points = new EdgeFeatureStabilityPoint[modelPoints.Count];
                for (int i = 0; i < points.Length; i++)
                {
                    if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var position = new Point(modelPoints[i].X, modelPoints[i].Y);
                    points[i] = new EdgeFeatureStabilityPoint(i, position,
                        (positive == null ? default(Totals) : positive[i]).Snapshot(positiveCount),
                        (negative == null ? default(Totals) : negative[i]).Snapshot(negativeCount));
                }
                cancellationToken.ThrowIfCancellationRequested();
                finished = new EdgeFeatureStabilityReport(modelHash, templateSize, minCosine, minMagnitude, positiveCount, negativeCount, points, admissions);
                positive = null; negative = null;
                return finished;
            }
        }

        private struct Totals
        {
            internal int Outside, Observed, Supported;
            internal double RawSum, AlignedSum;
            internal EdgeFeatureRoleStatistics Snapshot(int frames) => new EdgeFeatureRoleStatistics(frames, Observed, Outside, Supported, RawSum, AlignedSum);
        }
    }
}
