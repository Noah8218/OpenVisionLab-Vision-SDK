using System;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    public enum PeriodicTextureStatus { Measured, InsufficientSupport, LowContrast, WeakRepeat, AmbiguousRepeat }

    /// <summary>Gray8 evidence for local interruptions of a taught periodic texture. Repeat vectors are in
    /// native image pixels and may be fractional or oblique. The response has no absolute lattice origin.</summary>
    public sealed class PeriodicTextureInspection
    {
        private PeriodicTextureInspection(PeriodicTextureStatus status, int count, double? contrast,
            double? firstCorrelation, double? secondCorrelation, GrayMeasurementMap residual, int? phaseSupportQuadrants = null)
        {
            Status = status;
            SupportedPixels = count;
            Contrast = contrast;
            FirstCorrelation = firstCorrelation;
            SecondCorrelation = secondCorrelation;
            Residual = residual;
            PhaseSupportQuadrants = phaseSupportQuadrants;
        }

        public PeriodicTextureStatus Status { get; }
        public int SupportedPixels { get; }
        /// <summary>Population standard deviation in gray levels over centers with all peer samples.</summary>
        public double? Contrast { get; }
        public double? FirstCorrelation { get; }
        public double? SecondCorrelation { get; }
        /// <summary>Minimum supported quadrant count across completed phase tests. The three half-lattice
        /// contrasts run first. If each supports at least three quadrants, both reciprocal-frequency fundamentals
        /// must also be observable in at least three quadrants. Null if whole-repeat correlations were not established.</summary>
        public int? PhaseSupportQuadrants { get; }
        /// <summary>Null for an unmeasured texture. NaN pixels in a measured map lack the full sampling footprint.
        /// Other pixels contain the greater of the two distances outside the interval formed by opposite peers, in gray levels.</summary>
        public GrayMeasurementMap Residual { get; }

        /// <summary>Check repeat support separately for two taught translations. An illumination ramp shared by
        /// opposite repeat samples produces zero residual wherever the center lies between the peers.
        /// Admission requires distinguishable Gray8 fundamentals of both supplied translations over the sampled
        /// tile. A measurable tile supports those image frequencies; it does not certify physical yarn identity.</summary>
        public static PeriodicTextureInspection Measure(Mat gray, Point2d firstRepeat, Point2d secondRepeat,
            double minimumContrast, double minimumCorrelation, CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(gray, nameof(gray));
            cancellationToken.ThrowIfCancellationRequested();
            var a = Direction(firstRepeat, nameof(firstRepeat));
            var b = Direction(secondRepeat, nameof(secondRepeat));
            if (Math.Abs(a.X * b.Y - a.Y * b.X) <= 1e-6)
                throw new ArgumentException("Two independent repeat directions are required.", nameof(secondRepeat));
            if (!(minimumContrast > 0 && minimumContrast <= 127.5)) throw new ArgumentOutOfRangeException(nameof(minimumContrast));
            if (!(minimumCorrelation > 0 && minimumCorrelation <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumCorrelation));
            int width = gray.Cols, height = gray.Rows;
            double dx = Math.Max(Math.Abs(firstRepeat.X), Math.Abs(secondRepeat.X));
            double dy = Math.Max(Math.Abs(firstRepeat.Y), Math.Abs(secondRepeat.Y));
            if (3 * dx > width - 1 || 3 * dy > height - 1)
                return new PeriodicTextureInspection(PeriodicTextureStatus.InsufficientSupport, 0, null, null, null, null);

            var data = AppearanceGray8.Snapshot(gray, cancellationToken);
            var residual = new float[data.Length];
            for (int i = 0; i < residual.Length; i++) residual[i] = float.NaN;
            int startX = (int)Math.Ceiling(dx), startY = (int)Math.Ceiling(dy);
            // Existing Gray8 sampling convention requires all four neighbours even at an integer coordinate.
            int endX = (int)Math.Ceiling(width - 1 - dx), endY = (int)Math.Ceiling(height - 1 - dy);
            var plusA = new RepeatSample(firstRepeat.X, firstRepeat.Y, width);
            var minusA = new RepeatSample(-firstRepeat.X, -firstRepeat.Y, width);
            var plusB = new RepeatSample(secondRepeat.X, secondRepeat.Y, width);
            var minusB = new RepeatSample(-secondRepeat.X, -secondRepeat.Y, width);
            var ac = new Correlation(); var bc = new Correlation();
            int count = 0;
            for (int y = startY; y < endY; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = startX; x < endX; x++)
                {
                    int pos = y * width + x;
                    double center = data[pos];
                    double ap = plusA.At(data, pos, width), am = minusA.At(data, pos, width);
                    double bp = plusB.At(data, pos, width), bm = minusB.At(data, pos, width);
                    ac.Add(center, ap); ac.Add(center, am);
                    bc.Add(center, bp); bc.Add(center, bm);
                    residual[pos] = (float)Math.Max(Outside(center, ap, am), Outside(center, bp, bm));
                    count++;
                }
            }
            if (count < 2) return new PeriodicTextureInspection(PeriodicTextureStatus.InsufficientSupport, count, null, null, null, null);
            double contrast = ac.Contrast;
            if (contrast < minimumContrast) return new PeriodicTextureInspection(PeriodicTextureStatus.LowContrast, count, contrast, null, null, null);
            double? ca = ac.Coefficient, cb = bc.Coefficient;
            if (!ca.HasValue || !cb.HasValue || ca < minimumCorrelation || cb < minimumCorrelation)
                return new PeriodicTextureInspection(PeriodicTextureStatus.WeakRepeat, count, contrast, ca, cb, null);
            // A single stripe pattern may repeat at both nominated offsets. At least one of a/2, b/2,
            // (a+b)/2 is also a repeat if its phase advances by two integer counts on this lattice.
            // (a-b)/2 is equivalent modulo b. Use the shorter diagonal for a larger valid image domain.
            double dot = firstRepeat.X * secondRepeat.X + firstRepeat.Y * secondRepeat.Y;
            double sign = dot > 0 ? -1 : 1;
            var diagonal = new Point2d(firstRepeat.X + sign * secondRepeat.X, firstRepeat.Y + sign * secondRepeat.Y);
            int quadrants = Math.Min(DistinctQuadrants(data, width, height, firstRepeat, cancellationToken),
                Math.Min(DistinctQuadrants(data, width, height, secondRepeat, cancellationToken),
                    DistinctQuadrants(data, width, height, diagonal, cancellationToken)));
            if (quadrants >= 3)
            {
                double det = firstRepeat.X * secondRepeat.Y - firstRepeat.Y * secondRepeat.X;
                var u = new Point2d(secondRepeat.Y / det, -secondRepeat.X / det);
                var v = new Point2d(-firstRepeat.Y / det, firstRepeat.X / det);
                int nx = (endX - startX) / 2, ny = (endY - startY) / 2;
                if (Math.Max(Math.Max(Math.Abs(u.X), Math.Abs(u.Y)), Math.Max(Math.Abs(v.X), Math.Abs(v.Y))) >= .5 ||
                    !Separated(u.X, u.Y, nx, ny) || !Separated(v.X, v.Y, nx, ny) ||
                    !Separated(u.X - v.X, u.Y - v.Y, nx, ny) || !Separated(u.X + v.X, u.Y + v.Y, nx, ny))
                    quadrants = 0;
                else
                {
                    quadrants = Math.Min(quadrants, FrequencyQuadrants(data, width, startX, startY, endX, endY, u.X, u.Y, cancellationToken));
                    quadrants = Math.Min(quadrants, FrequencyQuadrants(data, width, startX, startY, endX, endY, v.X, v.Y, cancellationToken));
                }
            }
            if (quadrants < 3)
                return new PeriodicTextureInspection(PeriodicTextureStatus.AmbiguousRepeat, count, contrast, ca, cb, null, quadrants);
            return new PeriodicTextureInspection(PeriodicTextureStatus.Measured, count, contrast, ca, cb,
                new GrayMeasurementMap(width, height, residual), quadrants);
        }

        private static double Outside(double center, double left, double right)
        {
            return Math.Max(0, Math.Max(Math.Min(left, right) - center, center - Math.Max(left, right)));
        }

        // Avoid DC and indistinguishable direct or conjugate frequencies at the half-window resolution.
        // Two bins reach the first zero of the Hann main lobe. Native sampling aliases are modulo one cycle.
        private static bool Separated(double fx, double fy, int width, int height) =>
            Math.Max(Math.Abs(fx - Math.Round(fx)) * width, Math.Abs(fy - Math.Round(fy)) * height) >= 2;

        private static int DistinctQuadrants(byte[] data, int width, int height, Point2d repeat, CancellationToken token)
        {
            int left = (int)Math.Ceiling(Math.Abs(repeat.X)), top = (int)Math.Ceiling(Math.Abs(repeat.Y));
            int right = (int)Math.Ceiling(width - 1 - Math.Abs(repeat.X));
            int bottom = (int)Math.Ceiling(height - 1 - Math.Abs(repeat.Y));
            if (right <= left || bottom <= top) return 0;
            var fp = new RepeatSample(repeat.X, repeat.Y, width);
            var fm = new RepeatSample(-repeat.X, -repeat.Y, width);
            var hp = new RepeatSample(.5 * repeat.X, .5 * repeat.Y, width);
            var hm = new RepeatSample(-.5 * repeat.X, -.5 * repeat.Y, width);
            int midX = left + (right - left) / 2, midY = top + (bottom - top) / 2;
            int[] samples = new int[4], witnesses = new int[4];
            for (int y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = left; x < right; x++)
                {
                    int pos = y * width + x, q = (y < midY ? 0 : 2) + (x < midX ? 0 : 1);
                    double center = data[pos];
                    double full = Math.Abs(center - .5 * (fp.At(data, pos, width) + fm.At(data, pos, width)));
                    double half = Math.Abs(center - .5 * (hp.At(data, pos, width) + hm.At(data, pos, width)));
                    // Symmetric peers cancel an affine illumination ramp. The difference of two absolute
                    // centered responses has up to two gray levels of 8-bit rounding uncertainty.
                    if (half > full + 2) witnesses[q]++;
                    samples[q]++;
                }
            }
            int supported = 0;
            for (int q = 0; q < samples.Length; q++)
                if (samples[q] >= 8 && 8L * witnesses[q] >= samples[q]) supported++;
            return supported;
        }

        // A single scalar pattern may still look like several gradient directions when a sharp diagonal
        // stripe is sampled. Require distributed evidence at each actual reciprocal frequency, separately.
        // A one-point spike is confined to one quadrant, and the weighted plane removes illumination ramps.
        private static int FrequencyQuadrants(byte[] data, int width, int left, int top, int right, int bottom,
            double fx, double fy, CancellationToken token)
        {
            var amplitudes = new Point2d[4];
            int midX = left + (right - left) / 2, midY = top + (bottom - top) / 2;
            for (int q = 0; q < amplitudes.Length; q++)
                amplitudes[q] = Harmonic(data, width, (q & 1) == 0 ? left : midX, q < 2 ? top : midY,
                    (q & 1) == 0 ? midX : right, q < 2 ? midY : bottom, fx, fy, token);
            int best = 0;
            foreach (Point2d anchor in amplitudes)
            {
                double strength = Math.Sqrt(anchor.X * anchor.X + anchor.Y * anchor.Y);
                if (strength <= 2) continue;
                int support = 0;
                foreach (Point2d value in amplitudes)
                {
                    double magnitude = Math.Sqrt(value.X * value.X + value.Y * value.Y);
                    double projection = (value.X * anchor.X + value.Y * anchor.Y) / strength;
                    if (projection > 2 && projection >= .5 * magnitude) support++;
                }
                best = Math.Max(best, support);
            }
            return best;
        }

        private static Point2d Harmonic(byte[] data, int width, int left, int top, int right, int bottom,
            double fx, double fy, CancellationToken token)
        {
            int nx = right - left, ny = bottom - top;
            if (nx < 3 || ny < 3) return default;
            double centerX = .5 * (left + (double)right - 1), centerY = .5 * (top + (double)bottom - 1);
            var window = new double[nx]; var cx = new double[nx]; var sx = new double[nx];
            for (int i = 0; i < nx; i++)
            {
                window[i] = .5 - .5 * Math.Cos(2 * Math.PI * (i + .5) / nx);
                cx[i] = Math.Cos(2 * Math.PI * fx * (left + i));
                sx[i] = Math.Sin(2 * Math.PI * fx * (left + i));
            }
            double ws = 0, xx = 0, yy = 0, zs = 0, xz = 0, yz = 0;
            double cr = 0, ci = 0, xr = 0, xi = 0, yr = 0, yi = 0, zr = 0, zi = 0;
            for (int y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                double dy = y - centerY, wy = .5 - .5 * Math.Cos(2 * Math.PI * (y - top + .5) / ny);
                double cy = Math.Cos(2 * Math.PI * fy * y), sy = Math.Sin(2 * Math.PI * fy * y);
                for (int i = 0; i < nx; i++)
                {
                    double dx = left + i - centerX, w = window[i] * wy, z = data[y * width + left + i];
                    double re = w * (cx[i] * cy - sx[i] * sy), im = w * (sx[i] * cy + cx[i] * sy);
                    ws += w; xx += w * dx * dx; yy += w * dy * dy;
                    zs += w * z; xz += w * dx * z; yz += w * dy * z;
                    cr += re; ci += im; xr += dx * re; xi += dx * im; yr += dy * re; yi += dy * im;
                    zr += z * re; zi += z * im;
                }
            }
            // The separable symmetric window makes constant, centered x and centered y orthogonal.
            double mean = zs / ws, ax = xz / xx, ay = yz / yy;
            return new Point2d(2 * (zr - mean * cr - ax * xr - ay * yr) / ws,
                2 * (zi - mean * ci - ax * xi - ay * yi) / ws);
        }

        private static Point2d Direction(Point2d v, string name)
        {
            if (!AffineSamplingBasis.Finite(v.X) || !AffineSamplingBasis.Finite(v.Y)) throw new ArgumentOutOfRangeException(name);
            double scale = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
            if (scale == 0) throw new ArgumentOutOfRangeException(name);
            double x = v.X / scale, y = v.Y / scale, norm = Math.Sqrt(x * x + y * y);
            if (scale < 1 / norm) throw new ArgumentOutOfRangeException(name, "A repeat must span at least one source pixel.");
            return new Point2d(x / norm, y / norm);
        }

        private readonly struct RepeatSample
        {
            private readonly int offset;
            private readonly double fx, fy;
            internal RepeatSample(double x, double y, int width)
            {
                int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
                offset = iy * width + ix; fx = x - ix; fy = y - iy;
            }
            internal double At(byte[] source, int center, int width)
            {
                int i = center + offset;
                return (1 - fy) * ((1 - fx) * source[i] + fx * source[i + 1])
                    + fy * ((1 - fx) * source[i + width] + fx * source[i + width + 1]);
            }
        }

        private struct Correlation
        {
            private long count;
            private double meanX, meanY, xx, yy, xy;
            internal void Add(double x, double y)
            {
                count++;
                double dx = x - meanX, dy = y - meanY;
                meanX += dx / count; meanY += dy / count;
                xx += dx * (x - meanX); yy += dy * (y - meanY); xy += dx * (y - meanY);
            }
            internal double Contrast => Math.Sqrt(Math.Max(0, xx / count));
            internal double? Coefficient => xx > 0 && yy > 0
                ? (double?)Math.Max(-1, Math.Min(1, xy / Math.Sqrt(xx * yy))) : null;
        }
    }
}
