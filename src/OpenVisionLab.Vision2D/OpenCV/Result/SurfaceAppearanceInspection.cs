using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>One connected, signed spot response at a particular neighborhood scale.</summary>
    public sealed class GraySpot
    {
        internal GraySpot(BinaryComponent component, bool bright, int radius)
        { Center = component.Center; Bounds = component.Bounds; AreaPx = component.Area; Bright = bright; BackgroundRadiusPx = radius; }
        public Point2d Center { get; }
        public Rect Bounds { get; }
        public int AreaPx { get; }
        public bool Bright { get; }
        public int BackgroundRadiusPx { get; }
    }

    /// <summary>Segments point and stain candidates relative to a surrounding square annulus.
    /// Run with separate inner/outer radii for each physical scale. Measurements describe the thresholded response.</summary>
    public sealed class LocalSpotInspection
    {
        private LocalSpotInspection(List<GraySpot> spots, int validPixels)
        { Spots = spots.AsReadOnly(); ValidPixels = validPixels; }
        public IReadOnlyList<GraySpot> Spots { get; }
        public int ValidPixels { get; }

        public static LocalSpotInspection Measure(Mat source, int exclusionRadiusPx, int backgroundRadiusPx,
            double minimumContrast, int minimumAreaPx = 1, CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(source, nameof(source));
            if (exclusionRadiusPx < 0) throw new ArgumentOutOfRangeException(nameof(exclusionRadiusPx));
            if (backgroundRadiusPx <= exclusionRadiusPx) throw new ArgumentOutOfRangeException(nameof(backgroundRadiusPx));
            if (!(minimumContrast > 0 && minimumContrast <= 255)) throw new ArgumentOutOfRangeException(nameof(minimumContrast));
            if (minimumAreaPx < 1) throw new ArgumentOutOfRangeException(nameof(minimumAreaPx));
            cancellationToken.ThrowIfCancellationRequested();
            int w = source.Cols, h = source.Rows, radius = backgroundRadiusPx;
            var spots = new List<GraySpot>();
            if (2L * radius >= Math.Min(w, h)) return new LocalSpotInspection(spots, 0);
            int pitch = checked(w + 1);
            byte[] raw = AppearanceGray8.Snapshot(source, cancellationToken);
            var integral = new long[checked(pitch * (h + 1))];
            for (int y = 0; y < h; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long row = 0;
                for (int x = 0; x < w; x++)
                {
                    row += raw[y * w + x];
                    integral[(y + 1) * pitch + x + 1] = integral[y * pitch + x + 1] + row;
                }
            }
            long SquareSum(int x, int y, int r)
            {
                int left = x - r, top = y - r, right = x + r + 1, bottom = y + r + 1;
                return integral[bottom * pitch + right] - integral[bottom * pitch + left] - integral[top * pitch + right] + integral[top * pitch + left];
            }
            double inner = 2.0 * exclusionRadiusPx + 1, outer = 2.0 * radius + 1;
            double area = outer * outer - inner * inner;
            using (var bright = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0)))
            using (var dark = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0)))
            {
                for (int y = radius; y < h - radius; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int x = radius; x < w - radius; x++)
                    {
                        double background = (SquareSum(x, y, radius) - SquareSum(x, y, exclusionRadiusPx)) / area;
                        double delta = raw[y * w + x] - background;
                        if (delta >= minimumContrast) bright.Set(y, x, (byte)255);
                        else if (delta <= -minimumContrast) dark.Set(y, x, (byte)255);
                    }
                }
                foreach (var component in BinaryShapeCompatibility.LabelComponents(bright))
                    if (component.Area >= minimumAreaPx) spots.Add(new GraySpot(component, true, radius));
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var component in BinaryShapeCompatibility.LabelComponents(dark))
                    if (component.Area >= minimumAreaPx) spots.Add(new GraySpot(component, false, radius));
            }
            return new LocalSpotInspection(spots, checked((w - 2 * radius) * (h - 2 * radius)));
        }
    }

    public sealed class ScratchResponse
    {
        internal ScratchResponse(Point2f center, double length, double width, double angle, bool bright)
        { Center = center; LengthPx = length; WidthPx = width; AngleDegrees = angle; Bright = bright; }
        public Point2f Center { get; }
        public double LengthPx { get; }
        public double WidthPx { get; }
        /// <summary>Axis of the connected response in [0,180), X right, Y down.</summary>
        public double AngleDegrees { get; }
        public bool Bright { get; }
    }

    /// <summary>Directional scratch responses and geometric exposure on the supplied image or ROI.</summary>
    public sealed class DirectionalScratchResult
    {
        internal DirectionalScratchResult(IReadOnlyList<ScratchResponse> responses, long validPixels)
        {
            Responses = responses;
            ValidPixels = validPixels;
        }

        public IReadOnlyList<ScratchResponse> Responses { get; }

        /// <summary>Number of distinct integer centers supporting all nine bilinear samples in at least one direction.</summary>
        public long ValidPixels { get; }
    }

    /// <summary>Finds elongated ridges or valleys, requiring contrast on both flanks and agreement along the axis.
    /// Distances and angles describe the observed connected response; filters may shorten its endpoints.</summary>
    public static class DirectionalScratchInspection
    {
        /// <summary>Measures scratch responses and counts supported pixel centers on the input image or ROI.</summary>
        /// <remarks>Flank distance, axial support and minimum length are in input pixels. Minimum contrast is an
        /// absolute Gray8 intensity difference on both flanks. Direction count is discrete and minimum aspect is a ratio.
        /// Coverage is geometric and independent of image intensities and response thresholds.</remarks>
        public static DirectionalScratchResult MeasureWithCoverage(Mat source, double flankDistancePx, double axialSupportPx,
            int directionCount, double minimumContrast, double minimumLengthPx, double minimumAspect,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            IReadOnlyList<ScratchResponse> responses = Measure(source, flankDistancePx, axialSupportPx, directionCount,
                minimumContrast, minimumLengthPx, minimumAspect, cancellationToken);
            long validPixels = CountSupportedCenters(source.Cols, source.Rows, flankDistancePx, axialSupportPx,
                directionCount, cancellationToken);
            return new DirectionalScratchResult(responses, validPixels);
        }

        public static IReadOnlyList<ScratchResponse> Measure(Mat source, double flankDistancePx, double axialSupportPx,
            int directionCount, double minimumContrast, double minimumLengthPx, double minimumAspect,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(source, nameof(source));
            if (!(flankDistancePx >= 1 && flankDistancePx <= int.MaxValue)) throw new ArgumentOutOfRangeException(nameof(flankDistancePx));
            if (!(axialSupportPx >= 1 && axialSupportPx <= int.MaxValue)) throw new ArgumentOutOfRangeException(nameof(axialSupportPx));
            if (directionCount < 2 || directionCount > 180) throw new ArgumentOutOfRangeException(nameof(directionCount));
            if (!(minimumContrast > 0 && minimumContrast <= 255)) throw new ArgumentOutOfRangeException(nameof(minimumContrast));
            if (!(minimumLengthPx > 0) || double.IsInfinity(minimumLengthPx)) throw new ArgumentOutOfRangeException(nameof(minimumLengthPx));
            if (!(minimumAspect > 1) || double.IsInfinity(minimumAspect)) throw new ArgumentOutOfRangeException(nameof(minimumAspect));
            var results = new List<ScratchResponse>();
            var sampler = new Gray8BilinearSampler(source);
            using (var bright = new Mat(source.Rows, source.Cols, MatType.CV_8UC1, Scalar.All(0)))
            using (var dark = new Mat(source.Rows, source.Cols, MatType.CV_8UC1, Scalar.All(0)))
            {
                for (int d = 0; d < directionCount; d++)
                {
                    double theta = Math.PI * d / directionCount, ux = Math.Cos(theta), uy = Math.Sin(theta);
                    double nx = -uy * flankDistancePx, ny = ux * flankDistancePx;
                    for (int y = 0; y < source.Rows; y++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        for (int x = 0; x < source.Cols; x++)
                        {
                            double light = 255, shade = 255;
                            for (int t = -1; t <= 1; t++)
                            {
                                double xx = x + t * axialSupportPx * ux, yy = y + t * axialSupportPx * uy;
                                if (!sampler.TrySample(xx, yy, out double mid) || !sampler.TrySample(xx + nx, yy + ny, out double a)
                                    || !sampler.TrySample(xx - nx, yy - ny, out double b)) { light = shade = 0; break; }
                                light = Math.Min(light, mid - Math.Max(a, b));
                                shade = Math.Min(shade, Math.Min(a, b) - mid);
                                if (light < minimumContrast && shade < minimumContrast) break;
                            }
                            if (light >= minimumContrast) bright.Set(y, x, (byte)255);
                            if (shade >= minimumContrast) dark.Set(y, x, (byte)255);
                        }
                    }
                }
                void AddComponents(Mat mask, bool polarity)
                {
                    Cv2.FindContours(mask, out Point[][] contours, out HierarchyIndex[] _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                    foreach (Point[] contour in contours)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var box = Cv2.MinAreaRect(contour);
                        bool alongWidth = box.Size.Width >= box.Size.Height;
                        double angle = box.Angle + (alongWidth ? 0 : 90);
                        angle = (angle % 180 + 180) % 180;
                        double rad = angle * Math.PI / 180;
                        double footprint = Math.Abs(Math.Cos(rad)) + Math.Abs(Math.Sin(rad));
                        double length = Math.Max(box.Size.Width, box.Size.Height) + footprint;
                        double width = Math.Min(box.Size.Width, box.Size.Height) + footprint;
                        if (length >= minimumLengthPx && length >= width * minimumAspect)
                            results.Add(new ScratchResponse(box.Center, length, width, angle, polarity));
                    }
                }
                AddComponents(bright, true); AddComponents(dark, false);
            }
            GC.KeepAlive(source);
            return results.AsReadOnly();
        }

        private static long CountSupportedCenters(int width, int height, double flankDistancePx, double axialSupportPx,
            int directionCount, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int right = width - 1, bottom = height - 1;
            if (right == 0 || bottom == 0) return 0;
            var directions = new (double Ux, double Uy, double Nx, double Ny)[directionCount];
            for (int d = 0; d < directionCount; d++)
            {
                double theta = Math.PI * d / directionCount, ux = Math.Cos(theta), uy = Math.Sin(theta);
                directions[d] = (ux, uy, -uy * flankDistancePx, ux * flankDistancePx);
            }

            // Match the detector's arithmetic and the strict four-neighbor bounds of its bilinear sampler.
            bool SupportsSample(double x, double y) => x >= 0 && y >= 0 && x < right && y < bottom;
            bool SupportsDirection(int x, int y, (double Ux, double Uy, double Nx, double Ny) direction)
            {
                for (int t = -1; t <= 1; t++)
                {
                    double xx = x + t * axialSupportPx * direction.Ux, yy = y + t * axialSupportPx * direction.Uy;
                    if (!SupportsSample(xx, yy) || !SupportsSample(xx + direction.Nx, yy + direction.Ny) ||
                        !SupportsSample(xx - direction.Nx, yy - direction.Ny)) return false;
                }
                return true;
            }

            long validPixels = 0;
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    foreach (var direction in directions)
                    {
                        if (!SupportsDirection(x, y, direction)) continue;
                        validPixels++;
                        break;
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return validPixels;
        }
    }
}
