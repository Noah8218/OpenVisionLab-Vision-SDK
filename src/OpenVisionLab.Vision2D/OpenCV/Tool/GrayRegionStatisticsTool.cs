using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;

namespace OpenVisionLab.Vision2D.Tool
{
    /// <summary>Reports clipping fractions, nearest-rank intensity spread and per-axis differences in an 8-bit grayscale region.</summary>
    /// <remarks>Returns an unchanged full-frame image snapshot. The consuming application defines any acceptance limits.
    /// Serialize configuration, execution and disposal of one instance.</remarks>
    public sealed class GrayRegionStatisticsTool : OpenCvAlgorithmBase, ICancellableVisionTool
    {
        private const string InvalidImageMessage = "Gray region statistics require a nonempty two-dimensional CV_8UC1 image.";
        public GrayRegionStatisticsToolProperty property { get; private set; } = new GrayRegionStatisticsToolProperty();
        /// <summary>Most recently completed observation; null after failure or cancellation. Retained observations own no native memory.</summary>
        public GrayRegionStatisticsEvidence LatestStatistics { get; private set; }

        public void SetProperty(GrayRegionStatisticsToolProperty value)
        {
            property = value == null ? throw new ArgumentNullException(nameof(value)) : value.Copy();
        }

        public override VisionToolResult Execute(Mat source) => Execute(source, CancellationToken.None);

        public VisionToolResult Execute(Mat source, CancellationToken cancellationToken)
        {
            LatestStatistics = null;
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsGrayFrame(source)) return VisionToolResult.Failed(VisionToolErrorCode.InputImageInvalid, InvalidImageMessage, TimeSpan.Zero);
            try
            {
                VisionToolResult result = ExecuteWithCancellation(source, cancellationToken);
                if (!result.Success) LatestStatistics = null;
                return result;
            }
            catch { LatestStatistics = null; throw; }
        }

        protected override bool TryValidateBeforeRun(out VisionToolErrorCode errorCode, out string message)
        {
            if (!IsGrayFrame(imageSource))
            {
                errorCode = VisionToolErrorCode.InputImageInvalid;
                message = InvalidImageMessage;
                return false;
            }
            if (!property.TryValidate(out errorCode, out message)) return false;
            Rect roi = property.Roi;
            if (property.UseRoi && ((long)roi.X + roi.Width > imageSource.Width || (long)roi.Y + roi.Height > imageSource.Height))
            {
                errorCode = VisionToolErrorCode.InvalidRoi;
                message = "The gray statistics ROI extends beyond the source image.";
                return false;
            }
            return true;
        }

        private static bool IsGrayFrame(Mat image) => image != null && !image.IsDisposed && image.Dims == 2 && !image.Empty() && image.Type() == MatType.CV_8UC1;

        public override unsafe void Run()
        {
            LatestStatistics = null;
            ReplaceResultImage(null); // The base returns its own full-frame snapshot of the input.
            CancellationToken token = ExecutionCancellationToken;
            token.ThrowIfCancellationRequested();
            if (!TryValidateBeforeRun(out _, out string message)) throw new InvalidOperationException(message);
            Mat image = imageSource;
            Rect roi = property.UseRoi ? property.Roi : new Rect(0, 0, image.Width, image.Height);
            long[] histogram = new long[256];
            double sumDx = 0, sumDy = 0;
            byte* previous = null;
            for (int y = 0; y < roi.Height; y++)
            {
                byte* row = (byte*)image.Ptr(roi.Y + y) + roi.X;
                long rowDx = 0, rowDy = 0;
                for (int x = 0; x < roi.Width; x++)
                {
                    if ((x & 4095) == 0) token.ThrowIfCancellationRequested();
                    int value = row[x];
                    histogram[value]++;
                    if (x > 0) rowDx += Math.Abs(value - row[x - 1]);
                    if (previous != null) rowDy += Math.Abs(value - previous[x]);
                }
                sumDx += rowDx;
                sumDy += rowDy;
                previous = row;
            }
            GC.KeepAlive(image);

            long count = (long)roi.Width * roi.Height;
            long rank05 = (count + 19) / 20, rank95 = count - count / 20;
            long cumulative = 0, lowCount = 0, highCount = 0;
            int p05 = -1, p95 = -1;
            for (int gray = 0; gray < histogram.Length; gray++)
            {
                cumulative += histogram[gray];
                if (gray <= property.LowClipThreshold) lowCount += histogram[gray];
                if (gray >= property.HighClipThreshold) highCount += histogram[gray];
                if (p05 < 0 && cumulative >= rank05) p05 = gray;
                if (p95 < 0 && cumulative >= rank95) p95 = gray;
            }
            token.ThrowIfCancellationRequested();
            LatestStatistics = new GrayRegionStatisticsEvidence(roi, property.LowClipThreshold, property.HighClipThreshold,
                lowCount, highCount, p05, p95, sumDx, sumDy);
        }

        protected override IDictionary<string, double> CollectMetrics()
        {
            var metrics = base.CollectMetrics();
            GrayRegionStatisticsEvidence e = LatestStatistics;
            metrics["GrayRegion.PixelCount"] = e.PixelCount;
            metrics["GrayRegion.RoiX"] = e.AppliedRoi.X;
            metrics["GrayRegion.RoiY"] = e.AppliedRoi.Y;
            metrics["GrayRegion.RoiWidth"] = e.AppliedRoi.Width;
            metrics["GrayRegion.RoiHeight"] = e.AppliedRoi.Height;
            metrics["GrayRegion.LowClipThreshold"] = e.LowClipThreshold;
            metrics["GrayRegion.HighClipThreshold"] = e.HighClipThreshold;
            metrics["GrayRegion.LowClippedCount"] = e.LowClippedCount;
            metrics["GrayRegion.HighClippedCount"] = e.HighClippedCount;
            metrics["GrayRegion.LowClippedRatio"] = e.LowClippedRatio;
            metrics["GrayRegion.HighClippedRatio"] = e.HighClippedRatio;
            metrics["GrayRegion.P05"] = e.P05;
            metrics["GrayRegion.P95"] = e.P95;
            metrics["GrayRegion.RobustContrast"] = e.RobustContrast;
            metrics["GrayRegion.HorizontalPairCount"] = e.HorizontalPairCount;
            metrics["GrayRegion.VerticalPairCount"] = e.VerticalPairCount;
            if (e.MeanAbsDx.HasValue) metrics["GrayRegion.MeanAbsDx"] = e.MeanAbsDx.Value;
            if (e.MeanAbsDy.HasValue) metrics["GrayRegion.MeanAbsDy"] = e.MeanAbsDy.Value;
            return metrics;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) LatestStatistics = null;
            base.Dispose(disposing);
        }
    }
}
