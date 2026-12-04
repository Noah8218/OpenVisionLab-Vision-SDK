using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;

namespace OpenVisionLab.Vision2D.Tool
{
    /// <summary>Fits a line or circle to explicitly sampled subpixel edges in a caller-owned CV_8UC1 Mat.</summary>
    /// <remarks>Success means geometry was established, not quality acceptance. Configure/Execute/Dispose must be serialized per instance.
    /// Profile contrast uses adjacent bins or explicitly configured flank means. Sampling uses no padding, implicit depth/unit conversion or physical calibration.</remarks>
    public sealed class RotatedCaliperTool : OpenCvAlgorithmBase, ICancellableVisionTool
    {
        public RotatedCaliperToolProperty property { get; private set; } = new RotatedCaliperToolProperty();
        // Per-instance test seam: one completed station before cancellation, no public progress or concurrency contract.
        internal Action SamplingCheckpoint;
        private double samplingFitMilliseconds;
        public CaliperMeasurementEvidence LatestMeasurement { get; private set; }
        /// <summary>Opt-in source-pixel station and fitted-geometry overlays. Does not change sampling, fitting or acceptance.</summary>
        public bool UseDiagnosticOverlays { get; set; }
        /// <summary>Opt-in retention of bin values, original signed responses and all pre-selection peaks.
        /// Storage grows with the number of stations times the number of scan bins.</summary>
        public bool CaptureStationProfiles { get; set; }

        public void SetProperty(RotatedCaliperToolProperty value) => property = value == null ? throw new ArgumentNullException(nameof(value)) : value.Copy();
        public override VisionToolResult Execute(Mat source) => Execute(source, CancellationToken.None);
        public VisionToolResult Execute(Mat source, CancellationToken cancellationToken)
        {
            ResetMeasurement();
            try
            {
                VisionToolResult result = ExecuteWithCancellation(source, cancellationToken);
                if (result.Exception != null) ResetMeasurement();
                return result;
            }
            catch { ResetMeasurement(); throw; }
        }

        /// <summary>Synchronously measures a caller-owned Gray8 frame and returns managed station evidence.
        /// The caller keeps the matrix alive and unchanged during the call. Invalid inputs throw, and missing
        /// geometry is represented by the returned evidence. No result image is allocated.</summary>
        public static CaliperMeasurementEvidence Measure(Mat source, RotatedCaliperToolProperty settings,
            bool captureStationProfiles = false, CancellationToken cancellationToken = default)
        {
            var snapshot = MeasurementSettings(source, settings, cancellationToken);
            return MeasureCore(new Gray8BilinearSampler(source), source.Size(), snapshot, captureStationProfiles, null, cancellationToken);
        }

        /// <summary>Measures in a supplied local pixel frame. Every local scan and tangent sample is mapped into the
        /// original Gray8 matrix for bilinear sampling. A sample outside the local extent or the four-pixel source
        /// footprint is missing. Returned line/circle geometry and quality settings are in the local frame.</summary>
        public static CaliperAffineMeasurement MeasureAffine(Mat source, OpenCvSharp.Size localImageSize, Point2d imageOrigin,
            Point2d imageXAxis, Point2d imageYAxis, RotatedCaliperToolProperty localSettings, bool captureStationProfiles = false,
            CancellationToken cancellationToken = default)
        {
            var snapshot = MeasurementSettings(source, localSettings, cancellationToken);
            var frame = new AffinePixelFrame(localImageSize, imageOrigin, imageXAxis, imageYAxis);
            var sampler = new Gray8BilinearSampler(source, localImageSize, frame.Basis);
            var evidence = MeasureCore(sampler, localImageSize, snapshot, captureStationProfiles, null, cancellationToken);
            return new CaliperAffineMeasurement(source.Size(), frame, evidence);
        }

        private static RotatedCaliperToolProperty MeasurementSettings(Mat source, RotatedCaliperToolProperty settings, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.IsDisposed || source.Empty() || source.Type() != MatType.CV_8UC1)
                throw new ArgumentException("Expected a nonempty Gray8 matrix.", nameof(source));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var snapshot = settings.Copy();
            if (!ValidSettings(snapshot)) throw new ArgumentException("Invalid caliper settings.", nameof(settings));
            return snapshot;
        }

        public override void Run()
        {
            ResetMeasurement();
            long samplingStarted = Stopwatch.GetTimestamp();
            try
            {
                ExecutionCancellationToken.ThrowIfCancellationRequested();
                if (!TryValidateBeforeRun(out _, out string message)) throw new InvalidOperationException(message);
                var evidence = MeasureCore(new Gray8BilinearSampler(imageSource), imageSource.Size(), property.Copy(),
                    CaptureStationProfiles, SamplingCheckpoint, ExecutionCancellationToken);
                ReplaceResultImage(imageSource.Clone());
                LatestMeasurement = evidence;
                samplingFitMilliseconds = (Stopwatch.GetTimestamp() - samplingStarted) * 1000D / Stopwatch.Frequency;
                ExecutionCancellationToken.ThrowIfCancellationRequested();
            }
            catch { ResetMeasurement(); throw; }
        }

        private static CaliperMeasurementEvidence MeasureCore(Gray8BilinearSampler sampler, OpenCvSharp.Size frameSize, RotatedCaliperToolProperty settings,
            bool captureProfiles, Action checkpoint, CancellationToken token)
        {
            CaliperStationEvidence[] stations = new CaliperStationEvidence[settings.StationCount];
            for (int id = 0; id < stations.Length; id++)
            {
                token.ThrowIfCancellationRequested();
                double angle = (settings.Shape == CaliperShape.Line ? settings.AngleDegrees : settings.StartAngleDegrees + id * settings.AngularPitchDegrees) * Math.PI / 180;
                Point2d tangent = new Point2d(Math.Cos(angle), Math.Sin(angle));
                Point2d normal = settings.Shape == CaliperShape.Line ? new Point2d(-tangent.Y, tangent.X) : tangent;
                double offset = (id - (stations.Length - 1) / 2.0) * settings.StationPitch;
                Point2d center = settings.Shape == CaliperShape.Line
                    ? new Point2d(settings.CenterX + offset * tangent.X, settings.CenterY + offset * tangent.Y)
                    : new Point2d(settings.CenterX + settings.Radius * normal.X, settings.CenterY + settings.Radius * normal.Y);
                if (settings.Shape == CaliperShape.Circle) tangent = new Point2d(-normal.Y, normal.X);
                stations[id] = SampleStation(sampler, id, center, normal, tangent, settings, captureProfiles, token);
                if (id == 0)
                {
                    checkpoint?.Invoke();
                    token.ThrowIfCancellationRequested();
                }
            }
            List<CaliperStationEvidence> used = stations.Where(s => s.EdgePoint.HasValue).ToList();
            List<int> excluded = new List<int>();
            CaliperLineGeometry line = null;
            CaliperCircleGeometry circle = null;
            double[] residuals = null;
            string reason = "Insufficient observed edge points.";
            bool fitted = false;
            for (int iteration = 0; ; iteration++)
            {
                token.ThrowIfCancellationRequested();
                fitted = TryFit(used, settings.Shape, settings.ConditioningEpsilon, out line, out circle, out residuals);
                if (!fitted) { reason = "Insufficient or ill-conditioned edge geometry."; break; }
                reason = string.Empty;
                if (!settings.OutlierRemovalEnabled || residuals.Max() <= settings.OutlierResidualCutoff) break;
                if (iteration >= settings.MaximumOutlierIterations) { reason = "Outlier iteration limit reached; residuals remain observable."; break; }
                // Remove one declared worst residual; exact ties use the stable original station ID.
                int worst = Enumerable.Range(0, used.Count).OrderByDescending(i => residuals[i]).ThenBy(i => used[i].StationId).First();
                excluded.Add(used[worst].StationId);
                used.RemoveAt(worst);
            }
            double? rms = null, max = null, coverage = null, gap = null;
            CaliperAcceptance acceptance = CaliperAcceptance.NotEvaluated;
            if (fitted)
            {
                rms = Math.Sqrt(residuals.Sum(r => r * r) / residuals.Length);
                max = residuals.Max();
                if (circle != null)
                {
                    double[] angles = used.Select(s => AngleOf(s.EdgePoint.Value, circle)).OrderBy(a => a).ToArray();
                    double maximumGap = angles[0] + 360 - angles[angles.Length - 1];
                    for (int i = 1; i < angles.Length; i++) maximumGap = Math.Max(maximumGap, angles[i] - angles[i - 1]);
                    gap = maximumGap; coverage = 360 - maximumGap;
                }
                if (settings.QualityGateEnabled)
                {
                    bool pointCountPassed = used.Count >= settings.MinimumPointCount;
                    bool rmsPassed = rms.Value <= settings.MaximumRmsResidual;
                    bool residualPassed = max.Value <= settings.MaximumResidual;
                    bool coveragePassed = circle == null || coverage.Value >= settings.MinimumCircleCoverageDegrees;
                    bool gapPassed = circle == null || gap.Value <= settings.MaximumCircleGapDegrees;
                    bool accepted = pointCountPassed && rmsPassed && residualPassed && coveragePassed && gapPassed;
                    acceptance = accepted ? CaliperAcceptance.Accepted : CaliperAcceptance.Rejected;
                    if (!accepted)
                    {
                        var failures = new List<string>(5);
                        if (!pointCountPassed)
                            failures.Add(FormattableString.Invariant($"UsedPointCount {used.Count} points < MinimumPointCount {settings.MinimumPointCount} points"));
                        if (!rmsPassed)
                            failures.Add(FailedLimit("RmsResidual", rms.Value, ">", nameof(settings.MaximumRmsResidual), settings.MaximumRmsResidual, "px"));
                        if (!residualPassed)
                            failures.Add(FailedLimit("MaxResidual", max.Value, ">", nameof(settings.MaximumResidual), settings.MaximumResidual, "px"));
                        if (!coveragePassed)
                            failures.Add(FailedLimit("CircleCoverage", coverage.Value, "<", nameof(settings.MinimumCircleCoverageDegrees), settings.MinimumCircleCoverageDegrees, "deg"));
                        if (!gapPassed)
                            failures.Add(FailedLimit("MaximumCircleGap", gap.Value, ">", nameof(settings.MaximumCircleGapDegrees), settings.MaximumCircleGapDegrees, "deg"));
                        reason = "Fit rejected. " + string.Join(". ", failures) + ".";
                    }
                }
            }
            else { line = null; circle = null; }
            token.ThrowIfCancellationRequested();
            var evidence = new CaliperMeasurementEvidence(frameSize, settings.Shape, stations, used.Select(s => s.StationId).ToArray(),
                excluded.ToArray(), line, circle, rms, max, coverage, gap, acceptance, reason, settings.ConditioningEpsilon);
            token.ThrowIfCancellationRequested();
            return evidence;
        }

        private static string FailedLimit(string name, double observed, string comparison, string limitName, double limit, string unit)
        {
            string relation = Finite(observed) ? comparison : "is nonfinite against";
            return FormattableString.Invariant($"{name} {observed:G17} {unit} {relation} {limitName} {limit:G17} {unit}");
        }

        protected override bool TryValidateBeforeRun(out VisionToolErrorCode errorCode, out string message)
        {
            if (!base.TryValidateBeforeRun(out errorCode, out message)) return false;
            if (imageSource == null || imageSource.IsDisposed || imageSource.Empty() || imageSource.Type() != MatType.CV_8UC1)
            { errorCode = VisionToolErrorCode.InputImageInvalid; message = "Caliper requires a nonempty CV_8UC1 Mat; conversion is explicit at the Host."; return false; }
            bool valid = ValidSettings(property);
            errorCode = valid ? VisionToolErrorCode.None : VisionToolErrorCode.InvalidParameter;
            message = valid ? string.Empty : "Caliper requires finite valid geometry, sampling, selection and quality settings; at most 4,000,000 samples; no common preprocessing/ROI/masks.";
            return valid;
        }

        internal static bool ValidSettings(RotatedCaliperToolProperty p)
        {
            if (p == null) return false;
            double[] values = { p.CenterX, p.CenterY, p.AngleDegrees, p.Radius, p.StartAngleDegrees, p.AngularPitchDegrees, p.StationPitch,
                p.ScanLength, p.TangentWidth, p.MinimumTangentCoverage, p.MinimumProfileCoverage, p.MinimumContrast, p.TieEpsilon, p.ConditioningEpsilon, p.OutlierResidualCutoff,
                p.MaximumRmsResidual, p.MaximumResidual, p.MinimumCircleCoverageDegrees, p.MaximumCircleGapDegrees };
            double extent = p.ScanLength / 2 + p.TangentWidth / 2 + (p.Shape == CaliperShape.Line ? p.StationPitch * (p.StationCount - 1) / 2 : p.Radius);
            bool valid = values.All(Finite) && Finite(extent) && Finite(p.CenterX - extent) && Finite(p.CenterX + extent)
                && Finite(p.CenterY - extent) && Finite(p.CenterY + extent) && Enum.IsDefined(typeof(CaliperShape), p.Shape) && Enum.IsDefined(typeof(CaliperPolarity), p.Polarity)
                && Enum.IsDefined(typeof(CaliperSelection), p.Selection) && p.StationCount >= 1 && p.StationCount <= 10000 && p.StationPitch > 0
                && p.ScanSampleCount >= 5 && p.ScanSampleCount <= 4096 && p.ScanLength > 0 && p.TangentSampleCount >= 1 && p.TangentSampleCount <= 1024
                && p.ContrastWindowSamples >= 1 && p.ContrastWindowSamples <= (p.ScanSampleCount - 2) / 2
                && p.TangentWidth >= 0 && p.MinimumTangentCoverage > 0 && p.MinimumTangentCoverage <= 1
                && p.MinimumProfileCoverage > 0 && p.MinimumProfileCoverage <= 1 && p.MinimumContrast > 0
                && Finite(p.ContrastNoiseMultiplier) && p.ContrastNoiseMultiplier >= 0
                && p.TieEpsilon >= 0 && p.ConditioningEpsilon > 0 && p.ConditioningEpsilon < 1 && p.OutlierResidualCutoff > 0
                && p.MaximumOutlierIterations >= 0 && p.MaximumOutlierIterations <= 10000 && p.MinimumPointCount >= 1 && p.MaximumRmsResidual >= 0
                && p.MaximumResidual >= 0 && p.MinimumCircleCoverageDegrees >= 0 && p.MinimumCircleCoverageDegrees <= 360
                && p.MaximumCircleGapDegrees >= 0 && p.MaximumCircleGapDegrees <= 360
                && (long)p.StationCount * p.ScanSampleCount * p.TangentSampleCount <= 4000000
                && Finite(p.StationPitch * (p.StationCount - 1)) && Finite(p.AngleDegrees * Math.PI / 180) && Finite(p.StartAngleDegrees * Math.PI / 180)
                && (p.Shape != CaliperShape.Circle || (p.Radius > 0 && p.AngularPitchDegrees > 0 && p.AngularPitchDegrees * (p.StationCount - 1) < 360));
            if (p.USE_THRESHOLD || p.USE_ADAPTIVE_THRESHOLD || p.USE_BITWISENOT || p.USE_ROI || p.USE_MULTI_ROI
                || (p.CvMASKS != null && p.CvMASKS.Count > 0)) valid = false;
            return valid;
        }

        protected override bool TryValidateAfterRun(out VisionToolErrorCode errorCode, out string message)
        {
            bool established = LatestMeasurement != null && LatestMeasurement.MeasurementEstablished;
            errorCode = established ? VisionToolErrorCode.None : LatestMeasurement == null || LatestMeasurement.OriginalPointIds.Count == 0
                ? VisionToolErrorCode.CaliperNoEdge : VisionToolErrorCode.CaliperGeometryDegenerate;
            message = established ? string.Empty : LatestMeasurement?.Reason ?? "Caliper did not complete.";
            return established;
        }
        protected override void AttachResultEvidence(VisionToolResult result) => result.CaliperMeasurement = LatestMeasurement;
        protected override IDictionary<string, double> CollectMetrics()
        {
            IDictionary<string, double> metrics = base.CollectMetrics();
            if (LatestMeasurement == null) return metrics;
            metrics["Caliper.SamplingFitMilliseconds"] = samplingFitMilliseconds;
            metrics["Caliper.ObservedPointCount"] = LatestMeasurement.OriginalPointIds.Count;
            metrics["Caliper.UsedPointCount"] = LatestMeasurement.UsedPointIds.Count;
            metrics["Caliper.MeasurementEstablished"] = LatestMeasurement.MeasurementEstablished ? 1 : 0;
            if (LatestMeasurement.RmsResidual.HasValue) metrics["Caliper.RmsResidualPx"] = LatestMeasurement.RmsResidual.Value;
            if (LatestMeasurement.MaxResidual.HasValue) metrics["Caliper.MaxResidualPx"] = LatestMeasurement.MaxResidual.Value;
            if (LatestMeasurement.Acceptance != CaliperAcceptance.NotEvaluated)
                metrics["Caliper.QualityAccepted"] = LatestMeasurement.Acceptance == CaliperAcceptance.Accepted ? 1D : 0D;
            if (LatestMeasurement.Circle != null)
            {
                metrics["Caliper.RadiusPx"] = LatestMeasurement.Circle.Radius;
                metrics["Caliper.DiameterPx"] = LatestMeasurement.Circle.Radius * 2D;
                metrics["Caliper.CircleCoverageDegrees"] = LatestMeasurement.CircleCoverageDegrees.Value;
                metrics["Caliper.MaximumCircleGapDegrees"] = LatestMeasurement.MaximumCircleGapDegrees.Value;
            }
            if (LatestMeasurement.Line != null)
            {
                metrics["Caliper.LineCenterXPx"] = LatestMeasurement.Line.CenterX;
                metrics["Caliper.LineCenterYPx"] = LatestMeasurement.Line.CenterY;
                metrics["Caliper.LineNormalX"] = LatestMeasurement.Line.NormalX;
                metrics["Caliper.LineNormalY"] = LatestMeasurement.Line.NormalY;
                metrics["Caliper.LineSignedDistancePx"] = LatestMeasurement.Line.SignedDistance;
            }
            return metrics;
        }
        protected override IEnumerable<VisionToolOverlay> CollectOverlays()
        {
            if (LatestMeasurement == null) yield break;
            VisionToolOverlay points = new VisionToolOverlay { Kind = VisionToolOverlayKind.Points, Label = "Caliper observed edges / input px" };
            foreach (CaliperStationEvidence station in LatestMeasurement.Stations)
                if (station.EdgePoint.HasValue) points.Points.Add(new PointF((float)station.EdgePoint.Value.X, (float)station.EdgePoint.Value.Y));
            yield return points;
            if (!UseDiagnosticOverlays) yield break;
            HashSet<int> used = new HashSet<int>(LatestMeasurement.UsedPointIds);
            HashSet<int> excluded = new HashSet<int>(LatestMeasurement.ExcludedPointIds);
            foreach (CaliperStationEvidence station in LatestMeasurement.Stations)
            {
                Point2d location = station.EdgePoint ?? station.StationCenter;
                string status = excluded.Contains(station.StationId) ? "excluded" : used.Contains(station.StationId) ? "used" : station.Status.ToString();
                yield return new VisionToolOverlay { Kind = VisionToolOverlayKind.Point, Center = new PointF((float)location.X, (float)location.Y), Label = "Caliper station " + station.StationId + ": " + status + " / input px" };
            }
            CaliperLineGeometry line = LatestMeasurement.Line;
            if (line != null && used.Count > 0)
            {
                double tx = -line.NormalY, ty = line.NormalX;
                double[] positions = LatestMeasurement.Stations.Where(s => used.Contains(s.StationId) && s.EdgePoint.HasValue)
                    .Select(s => (s.EdgePoint.Value.X - line.CenterX) * tx + (s.EdgePoint.Value.Y - line.CenterY) * ty).ToArray();
                yield return new VisionToolOverlay
                {
                    Kind = VisionToolOverlayKind.Line, Label = "Caliper fitted line / used station extent / input px",
                    Start = new PointF((float)(line.CenterX + positions.Min() * tx), (float)(line.CenterY + positions.Min() * ty)),
                    End = new PointF((float)(line.CenterX + positions.Max() * tx), (float)(line.CenterY + positions.Max() * ty))
                };
            }
            CaliperCircleGeometry circle = LatestMeasurement.Circle;
            if (circle != null)
            {
                yield return new VisionToolOverlay { Kind = VisionToolOverlayKind.Point, Center = new PointF((float)circle.CenterX, (float)circle.CenterY), Label = FormattableString.Invariant($"Caliper fitted circle center / radius {circle.Radius:0.####} input px (display rounding)") };
                const int segments = 64;
                for (int index = 0; index < segments; index++)
                {
                    double first = index * 2D * Math.PI / segments, last = (index + 1) * 2D * Math.PI / segments;
                    yield return new VisionToolOverlay
                    {
                        Kind = VisionToolOverlayKind.Line, Label = "Caliper fitted circle / display segment / input px",
                        Start = new PointF((float)(circle.CenterX + circle.Radius * Math.Cos(first)), (float)(circle.CenterY + circle.Radius * Math.Sin(first))),
                        End = new PointF((float)(circle.CenterX + circle.Radius * Math.Cos(last)), (float)(circle.CenterY + circle.Radius * Math.Sin(last)))
                    };
                }
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { LatestMeasurement = null; SamplingCheckpoint = null; }
            base.Dispose(disposing);
        }
        private void ResetMeasurement()
        {
            samplingFitMilliseconds = 0;
            LatestMeasurement = null;
            if (imageResult != null && !imageResult.IsDisposed) imageResult.Dispose();
            imageResult = null;
        }

        private static CaliperStationEvidence SampleStation(Gray8BilinearSampler sampler, int id, Point2d center, Point2d normal, Point2d tangent,
            RotatedCaliperToolProperty p, bool captureProfiles, CancellationToken token)
        {
            int valid = 0, validBins = 0;
            double[] profile = new double[p.ScanSampleCount];
            bool[] observed = new bool[profile.Length];
            double step = p.ScanLength / (profile.Length - 1);
            int minimum = (int)Math.Ceiling(p.MinimumTangentCoverage * p.TangentSampleCount);
            for (int j = 0; j < profile.Length; j++)
            {
                token.ThrowIfCancellationRequested();
                double along = -p.ScanLength / 2 + j * step, sum = 0;
                int count = 0;
                for (int k = 0; k < p.TangentSampleCount; k++)
                {
                    double across = p.TangentSampleCount == 1 ? 0 : -p.TangentWidth / 2 + k * (p.TangentWidth / (p.TangentSampleCount - 1));
                    double x = center.X + along * normal.X + across * tangent.X, y = center.Y + along * normal.Y + across * tangent.Y;
                    if (sampler.TrySample(x, y, out double sample)) { sum += sample; count++; }
                }
                valid += count;
                if (count >= minimum) { profile[j] = sum / count; observed[j] = true; validBins++; }
            }
            if ((double)validBins / profile.Length < p.MinimumProfileCoverage)
                return new CaliperStationEvidence(id, center, normal, p.ScanSampleCount * p.TangentSampleCount, valid, validBins, CaliperStationStatus.InsufficientCoverage)
                {
                    Profile = captureProfiles ? new CaliperStationProfile(-p.ScanLength / 2, step, p.ContrastWindowSamples,
                        profile, observed, null, null, Array.Empty<int>(),center,normal,p.Polarity,p.TieEpsilon) : null
                };
            double[] gradient = new double[profile.Length - 1];
            bool[] derivative = new bool[gradient.Length];
            int flank = p.ContrastWindowSamples;
            double[] windowContrast = flank > 1 ? WindowContrasts(profile, observed, flank, derivative, token) : null;
            List<int> peaks = new List<int>();
            var signed = p.ContrastNoiseMultiplier > 0 ? new List<double>(gradient.Length) : null;
            for (int j = 0; j < gradient.Length; j++)
            {
                if (flank == 1) derivative[j] = observed[j] && observed[j + 1];
                if (!derivative[j]) continue;
                double difference = flank == 1 ? profile[j + 1] - profile[j] : windowContrast[j];
                signed?.Add(difference);
                gradient[j] = CaliperStationProfile.Adjusted(difference,p.Polarity);
            }
            double? noise = null;
            double? threshold = p.MinimumContrast;
            if (signed != null)
            {
                if (signed.Count < 3) threshold = null;
                else
                {
                    signed.Sort();
                    double median = MedianOfSorted(signed);
                    for (int j = 0; j < signed.Count; j++) signed[j] = Math.Abs(signed[j] - median);
                    signed.Sort();
                    noise = 1.4826 * MedianOfSorted(signed);
                    threshold = Math.Max(p.MinimumContrast, Math.Min(double.MaxValue, noise.Value * p.ContrastNoiseMultiplier));
                }
            }
            for (int j = 0; j < gradient.Length; j++)
            {
                if (!threshold.HasValue || !derivative[j] || gradient[j] < threshold.Value) continue;
                if (j > 0 && derivative[j - 1] && gradient[j - 1] > gradient[j] + p.TieEpsilon) continue;
                if (j + 1 < gradient.Length && derivative[j + 1] && gradient[j + 1] > gradient[j] + p.TieEpsilon) continue;
                peaks.Add(j);
            }
            CaliperStationStatus status = validBins < 2 * flank + 2 ? CaliperStationStatus.InsufficientCoverage : CaliperStationStatus.NoEdge;
            double? raw = null, delta = null, contrast = null;
            Point2d? point = null;
            if (peaks.Count > 0)
            {
                int peak = p.Selection == CaliperSelection.First ? peaks[0] : p.Selection == CaliperSelection.Last ? peaks[peaks.Count - 1]
                    : peaks.OrderByDescending(i => gradient[i]).ThenBy(i => i).First();
                raw = peak + 0.5;
                contrast = flank == 1 ? profile[peak + 1] - profile[peak] : windowContrast[peak];
                bool ambiguous = p.Selection == CaliperSelection.Strongest && peaks.Any(i => i != peak && Math.Abs(i - peak) > 1 && Math.Abs(gradient[i] - gradient[peak]) <= p.TieEpsilon);
                if (ambiguous) status = CaliperStationStatus.Ambiguous;
                else status=CaliperStationProfile.Refine(peak,peak>0 && derivative[peak-1]?gradient[peak-1]:(double?)null,
                    gradient[peak],peak+1<gradient.Length && derivative[peak+1]?gradient[peak+1]:(double?)null,p.TieEpsilon,
                    -p.ScanLength/2,step,center,normal,out delta,out _,out point);
            }
            return new CaliperStationEvidence(id, center, normal, p.ScanSampleCount * p.TangentSampleCount, valid, validBins, status, raw, delta, contrast, point)
            {
                ContrastNoiseEstimate = noise, EffectiveMinimumContrast = threshold,
                Profile = captureProfiles ? new CaliperStationProfile(-p.ScanLength / 2, step, flank,
                    profile, observed, derivative, windowContrast, peaks.AsReadOnly(),center,normal,p.Polarity,p.TieEpsilon) : null
            };
        }

        private static double MedianOfSorted(List<double> numbers)
        {
            int middle = numbers.Count / 2;
            return numbers.Count % 2 == 0 ? (numbers[middle - 1] + numbers[middle]) * .5 : numbers[middle];
        }

        private static double[] WindowContrasts(double[] profile, bool[] observed, int flank, bool[] supported, CancellationToken token)
        {
            double[] contrast = new double[profile.Length - 1];
            double before = 0, after = 0;
            int missing = 0;
            for (int i = 0; i < flank; i++)
            {
                before += profile[i];
                after += profile[i + flank];
                if (!observed[i]) missing++;
                if (!observed[i + flank]) missing++;
            }
            // split is the first bin of the forward flank. Both flanks must be complete at split - 0.5.
            for (int split = flank; split <= profile.Length - flank; split++)
            {
                token.ThrowIfCancellationRequested();
                if (missing == 0)
                {
                    supported[split - 1] = true;
                    contrast[split - 1] = (after - before) / flank;
                }
                int entering = split + flank;
                if (entering == profile.Length) break;
                int leaving = split - flank;
                before += profile[split] - profile[leaving];
                after += profile[entering] - profile[split];
                if (!observed[leaving]) missing--;
                if (!observed[entering]) missing++;
            }
            return contrast;
        }

        internal static bool TryFit(List<CaliperStationEvidence> points, CaliperShape shape, double conditioningEpsilon,
            out CaliperLineGeometry line, out CaliperCircleGeometry circle, out double[] residuals)
        {
            line = null; circle = null; residuals = null;
            if (points.Count < (shape == CaliperShape.Line ? 2 : 3)) return false;
            double x = points.Average(s => s.EdgePoint.Value.X), y = points.Average(s => s.EdgePoint.Value.Y);
            double scale = points.Max(s => Math.Max(Math.Abs(s.EdgePoint.Value.X - x), Math.Abs(s.EdgePoint.Value.Y - y)));
            if (!Finite(scale) || scale <= 0) return false;
            double xx = 0, xy = 0, yy = 0, bx = 0, by = 0, qMean = 0;
            foreach (CaliperStationEvidence station in points)
            {
                double u = (station.EdgePoint.Value.X - x) / scale, v = (station.EdgePoint.Value.Y - y) / scale, q = u * u + v * v;
                xx += u * u / points.Count; xy += u * v / points.Count; yy += v * v / points.Count;
                bx += u * q / points.Count; by += v * q / points.Count; qMean += q / points.Count;
            }
            double trace = xx + yy, separation = Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy);
            if (trace <= 0 || !Finite(trace)) return false;
            if (shape == CaliperShape.Line)
            {
                if (separation <= conditioningEpsilon * trace) return false;
                double angle = 0.5 * Math.Atan2(2 * xy, xx - yy), nx = -Math.Sin(angle), ny = Math.Cos(angle);
                if (ny < 0 || (ny == 0 && nx < 0)) { nx = -nx; ny = -ny; }
                line = new CaliperLineGeometry(x, y, nx, ny);
                residuals = points.Select(s => Math.Abs(nx * (s.EdgePoint.Value.X - x) + ny * (s.EdgePoint.Value.Y - y))).ToArray();
            }
            else
            {
                double largest = (trace + separation) / 2, smallest = (trace - separation) / 2;
                if (smallest <= conditioningEpsilon * largest) return false;
                double determinant = xx * yy - xy * xy;
                double cx = (yy * bx - xy * by) / (2 * determinant), cy = (xx * by - xy * bx) / (2 * determinant);
                double radius = scale * Math.Sqrt(cx * cx + cy * cy + qMean);
                double centerX = x + scale * cx, centerY = y + scale * cy;
                if (!Finite(centerX) || !Finite(centerY) || !Finite(radius) || radius <= 0) return false;
                circle = new CaliperCircleGeometry(centerX, centerY, radius);
                residuals = points.Select(s => Math.Abs(Math.Sqrt(Math.Pow(s.EdgePoint.Value.X - centerX, 2) + Math.Pow(s.EdgePoint.Value.Y - centerY, 2)) - radius)).ToArray();
            }
            return residuals.All(Finite);
        }
        private static double AngleOf(Point2d point, CaliperCircleGeometry circle)
        {
            double angle = Math.Atan2(point.Y - circle.CenterY, point.X - circle.CenterX) * 180 / Math.PI;
            return angle < 0 ? angle + 360 : angle;
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
