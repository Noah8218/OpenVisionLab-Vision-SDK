using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenVisionLab.Vision2D.Components;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Blob
{
    /// <summary>
    /// Labels thresholded blobs and publishes deterministic, source-coordinate results.
    /// </summary>
    public partial class BlobTool : OpenCvAlgorithmBase
    {
        /// <summary>The active preprocessing, ROI, and area-filter configuration.</summary>
        public IOpenCVPropertyBlob property;

        /// <summary>The detected blobs in stable one-based index order after a successful execution.</summary>
        public List<BlobResult> results = new List<BlobResult>();

        /// <summary>All source-coordinate candidates produced by the last execution, including rejected candidates.</summary>
        public List<VisionObjectCandidate> candidates = new List<VisionObjectCandidate>();

        private MatchingCoordinateTransform executionFixture;
        private Rect2d executionReferenceRegion;

        public BlobTool() { }

        public void SetProperty(IOpenCVPropertyBlob propertyBase) => property = propertyBase;

        public override VisionToolResult Execute(Mat source)
        {
            results?.Clear();
            candidates?.Clear();
            return base.Execute(source);
        }

        /// <summary>Labels only thresholded pixels inside the supplied transformed reference rectangle and
        /// the configured source ROIs. Components crossing the window are clipped before labeling.
        /// Results, masks and candidate coordinates use the original source-image frame.</summary>
        public VisionToolResult ExecuteInReferenceRegion(Mat source, MatchingCoordinateTransform referenceToSource,
            Rect2d referenceRegion, CancellationToken cancellationToken = default(CancellationToken))
        {
            results?.Clear();
            candidates?.Clear();
            cancellationToken.ThrowIfCancellationRequested();
            if (referenceToSource == null) throw new System.ArgumentNullException(nameof(referenceToSource));
            referenceToSource.TransformRoi(referenceRegion);
            executionReferenceRegion = referenceRegion;
            executionFixture = referenceToSource;
            try { return ExecuteWithCancellation(source, cancellationToken); }
            finally { executionFixture = null; }
        }

        protected override bool TryValidateBeforeRun(out VisionToolErrorCode errorCode, out string message)
        {
            if (!base.TryValidateBeforeRun(out errorCode, out message))
            {
                return false;
            }

            if (!TryValidateAreaRange(
                property.MIN_AREA,
                property.MAX_AREA,
                VisionToolErrorCode.BlobInvalidAreaRange,
                "Blob",
                out errorCode,
                out message))
            {
                return false;
            }

            if (!TryValidateAdaptiveThreshold(
                property,
                VisionToolErrorCode.BlobInvalidAdaptiveBlockSize,
                out errorCode,
                out message))
            {
                return false;
            }

            if (!TryValidateRoiSet(
                property,
                property.USE_ROI,
                true,
                VisionToolErrorCode.BlobRoiInvalid,
                "Blob",
                out errorCode,
                out message))
            {
                return false;
            }

            BlobToolProperty shape = property as BlobToolProperty;
            if (shape != null && shape.FillFractionGateEnabled && !ValidUnitRange(shape.MinimumFillFraction, shape.MaximumFillFraction))
            {
                errorCode = VisionToolErrorCode.InvalidParameter;
                message = "Blob fill fraction requires an inclusive range within [0, 1].";
                return false;
            }
            if (shape != null && shape.EccentricityGateEnabled && !ValidUnitRange(shape.MinimumEccentricity, shape.MaximumEccentricity))
            {
                errorCode = VisionToolErrorCode.InvalidParameter;
                message = "Blob eccentricity requires an inclusive range within [0, 1].";
                return false;
            }

            errorCode = VisionToolErrorCode.None;
            message = string.Empty;
            return true;
        }

        private static bool ValidUnitRange(double minimum, double maximum) => 0D <= minimum && minimum <= maximum && maximum <= 1D;

        protected override bool TryValidateAfterRun(out VisionToolErrorCode errorCode, out string message)
        {
            if (results == null || results.Count == 0)
            {
                errorCode = VisionToolErrorCode.BlobNoResult;
                message = $"Blob found no result. Area={property.MIN_AREA}..{property.MAX_AREA}, ROI={FormatBlobRoi()}";
                return false;
            }

            errorCode = VisionToolErrorCode.None;
            message = string.Empty;
            return true;
        }

        protected override VisionToolErrorCode ResolveExecutionErrorCode(System.Exception exception)
        {
            VisionToolErrorCode baseCode = base.ResolveExecutionErrorCode(exception);
            return baseCode == VisionToolErrorCode.OpenCvExecutionFailed
                ? VisionToolErrorCode.BlobLabelingFailed
                : baseCode;
        }

        public override void Run()
        {
            if (property.USE_MULTI_ROI)
            {
                MultiRun();
            }
            else
            {
                SingleRun();
            }
        }

        protected bool SingleRun()
        {
            swTaktTimems.Restart();
            results.Clear();
            candidates.Clear();

            if (!PrepareSourceImage())
            {
                return false;
            }

            Rect roi = NormalizeSingleRoi();
            BlobDetectionBatch batch = RunBlobLabeling(roi, property.USE_ROI, 0);
            results = ReindexBlobs(batch.Results.OrderBy(result => result.Index))
                .ToList();
            candidates = OrderCandidates(batch.Candidates).ToList();

            swTaktTimems.Stop();
            return true;
        }

        protected bool MultiRun()
        {
            swTaktTimems.Restart();
            results.Clear();
            candidates.Clear();

            if (!PrepareSourceImage())
            {
                return false;
            }

            for (int i = 0; i < property.CvROIS.Count; i++)
            {
                Rect roi = NormalizeMultiRoi(i);
                BlobDetectionBatch batch = RunBlobLabeling(roi, true, i);
                results.AddRange(batch.Results.OrderBy(result => result.Index));
                candidates.AddRange(batch.Candidates);
            }

            results = ReindexBlobs(results).ToList();
            candidates = OrderCandidates(candidates).ToList();
            swTaktTimems.Stop();
            return true;
        }

        private bool PrepareSourceImage()
        {
            if (OpenCvHelper.IsImageEmpty(imageSource))
            {
                return false;
            }

            return true;
        }

        private Rect NormalizeSingleRoi()
        {
            return NormalizeBlobRoi(property.CvROI);
        }

        private Rect NormalizeMultiRoi(int index)
        {
            return NormalizeBlobRoi(property.CvROIS[index]);
        }

        private Rect NormalizeBlobRoi(Rect roi)
        {
            return roi.Width == 0 || roi.Height == 0
                ? new Rect(0, 0, imageSource.Width, imageSource.Height)
                : roi;
        }

        private string FormatBlobRoi()
        {
            if (property.USE_MULTI_ROI)
            {
                return $"Multi({property.CvROIS?.Count ?? 0})";
            }

            Rect roi = NormalizeBlobRoi(property.CvROI);
            return $"{roi.X},{roi.Y},{roi.Width},{roi.Height}";
        }

        private static IEnumerable<BlobResult> ReindexBlobs(IEnumerable<BlobResult> source)
        {
            int index = 1;
            foreach (BlobResult result in source)
            {
                result.Index = index++;
                yield return result;
            }
        }

        private BlobDetectionBatch RunBlobLabeling(Rect roi, bool useRoi, int regionIndex)
        {
            using (Mat imageBlob = CreatePreprocessedImage(roi, useRoi, property))
            {
                if (executionFixture != null)
                {
                    Rect window = useRoi ? roi : new Rect(0, 0, imageBlob.Width, imageBlob.Height);
                    using (Mat mask = executionFixture.CreateRoiMask(executionReferenceRegion, window, ExecutionCancellationToken))
                    {
                        Cv2.BitwiseNot(mask, mask);
                        imageBlob.SetTo(Scalar.Black, mask);
                    }
                }
                IReadOnlyList<BinaryComponent> blobs = BinaryShapeCompatibility.LabelComponents(imageBlob);

                ConcurrentBag<BlobResult> detectedBlobs = new ConcurrentBag<BlobResult>();
                ConcurrentBag<VisionObjectCandidate> detectedCandidates = new ConcurrentBag<VisionObjectCandidate>();
                VisionObjectCandidateLimits limits = ResolveCandidateLimits();
                Parallel.ForEach(blobs, (item, state, index) =>
                {
                    Rect bounds = useRoi
                        ? new Rect(item.Bounds.X + roi.X, item.Bounds.Y + roi.Y, item.Bounds.Width, item.Bounds.Height)
                        : item.Bounds;
                    Point2d center = useRoi
                        ? new Point2d(item.Center.X + roi.X, item.Center.Y + roi.Y)
                        : item.Center;

                    bool masked = IsMasked(bounds);
                    VisionObjectCandidateDecision decision = masked
                        ? new VisionObjectCandidateDecision(
                            VisionObjectCandidateRejectReasonCode.Masked,
                            "Candidate is inside a configured mask.")
                        : VisionObjectCandidateEvaluator.Evaluate(
                            item.Area,
                            bounds.Width,
                            bounds.Height,
                            limits);
                    if (decision.Accepted)
                        decision = ApplyShapeLimits(item, limits, decision);
                    detectedCandidates.Add(new VisionObjectCandidate
                    {
                        CandidateId = VisionObjectCandidate.CreateCandidateId(
                            VisionObjectCandidateGenerationStage.BlobLabeling,
                            regionIndex,
                            item.NativeIndex),
                        RegionIndex = regionIndex,
                        NativeIndex = item.NativeIndex,
                        Area = item.Area,
                        Center = center,
                        Bounding = new Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height),
                        Angle = item.Angle,
                        FillFraction = item.FillFraction,
                        Eccentricity = item.Eccentricity,
                        Accepted = decision.Accepted,
                        RejectReasonCode = decision.Code,
                        RejectReasonText = decision.Text,
                        AppliedLimits = limits,
                        Drawing = new VisionToolOverlay
                        {
                            Kind = VisionToolOverlayKind.Rectangle,
                            Label = "Blob candidate",
                            Bounds = new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height),
                            Center = new PointF((float)center.X, (float)center.Y),
                            Angle = item.Angle
                        },
                        GenerationStage = VisionObjectCandidateGenerationStage.BlobLabeling,
                        CoordinateFrame = VisionObjectCandidateCoordinateFrame.SourceImage
                    });

                    // Keep the legacy results list area-filtered. The application applies
                    // its existing dimension filter to that list after consuming candidates.
                    if (!masked
                        && item.Area >= property.MIN_AREA
                        && item.Area <= property.MAX_AREA)
                    {
                        detectedBlobs.Add(new BlobResult((int)index, item.Area, center, bounds, item.Angle)
                        {
                            FillFraction = item.FillFraction,
                            Eccentricity = item.Eccentricity
                        });
                    }
                });

                return new BlobDetectionBatch
                {
                    Results = detectedBlobs.ToList(),
                    Candidates = detectedCandidates.ToList()
                };
            }
        }

        private VisionObjectCandidateLimits ResolveCandidateLimits()
        {
            IVisionObjectFilterProperty filter = property as IVisionObjectFilterProperty;
            VisionObjectCandidateLimits limits = new VisionObjectCandidateLimits(
                property.MIN_AREA,
                property.MAX_AREA,
                filter?.MIN_WIDTH ?? 0,
                filter?.MAX_WIDTH ?? int.MaxValue,
                filter?.MIN_HEIGHT ?? 0,
                filter?.MAX_HEIGHT ?? int.MaxValue);
            if (property is BlobToolProperty shape)
            {
                if (shape.FillFractionGateEnabled)
                {
                    limits.MinimumFillFraction = shape.MinimumFillFraction;
                    limits.MaximumFillFraction = shape.MaximumFillFraction;
                }
                if (shape.EccentricityGateEnabled)
                {
                    limits.MinimumEccentricity = shape.MinimumEccentricity;
                    limits.MaximumEccentricity = shape.MaximumEccentricity;
                }
            }
            return limits;
        }

        private static VisionObjectCandidateDecision ApplyShapeLimits(BinaryComponent item, VisionObjectCandidateLimits limits, VisionObjectCandidateDecision accepted)
        {
            if (item.FillFraction < limits.MinimumFillFraction)
                return new VisionObjectCandidateDecision(VisionObjectCandidateRejectReasonCode.FillFractionBelowMinimum, $"Fill fraction {item.FillFraction:R} < {limits.MinimumFillFraction:R}.");
            if (item.FillFraction > limits.MaximumFillFraction)
                return new VisionObjectCandidateDecision(VisionObjectCandidateRejectReasonCode.FillFractionAboveMaximum, $"Fill fraction {item.FillFraction:R} > {limits.MaximumFillFraction:R}.");
            if (limits.MinimumEccentricity.HasValue && !item.Eccentricity.HasValue)
                return new VisionObjectCandidateDecision(VisionObjectCandidateRejectReasonCode.EccentricityUndefined, "Eccentricity is undefined for a component with zero spatial variance.");
            if (item.Eccentricity < limits.MinimumEccentricity)
                return new VisionObjectCandidateDecision(VisionObjectCandidateRejectReasonCode.EccentricityBelowMinimum, $"Eccentricity {item.Eccentricity:R} < {limits.MinimumEccentricity:R}.");
            if (item.Eccentricity > limits.MaximumEccentricity)
                return new VisionObjectCandidateDecision(VisionObjectCandidateRejectReasonCode.EccentricityAboveMaximum, $"Eccentricity {item.Eccentricity:R} > {limits.MaximumEccentricity:R}.");
            return accepted;
        }

        private static IEnumerable<VisionObjectCandidate> OrderCandidates(
            IEnumerable<VisionObjectCandidate> source)
        {
            return (source ?? Enumerable.Empty<VisionObjectCandidate>())
                .Where(candidate => candidate != null)
                .OrderBy(candidate => candidate.RegionIndex)
                .ThenBy(candidate => candidate.NativeIndex);
        }

        private sealed class BlobDetectionBatch
        {
            public List<BlobResult> Results { get; set; } = new List<BlobResult>();
            public List<VisionObjectCandidate> Candidates { get; set; } = new List<VisionObjectCandidate>();
        }

        private bool IsMasked(Rect bounds)
        {
            if (property.CvMASKS == null || property.CvMASKS.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < property.CvMASKS.Count; i++)
            {
                if (property.CvMASKS[i].Contains(bounds))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
