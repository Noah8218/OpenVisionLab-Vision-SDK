using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using static OpenVisionLab.Vision2D.Components.AffineSamplingBasis;

namespace OpenVisionLab.Vision2D.Result
{
    public enum PlanarCalibrationStatus
    {
        Measured, InvalidPixel, OutsideCalibratedDomain, Unrepresentable
    }

    /// <summary>Immutable mapping of distorted pixel centers to a single calibrated plane in millimeters.</summary>
    /// <remarks>The caller supplies a calibration for the input image frame and plane.
    /// Valid support is the closed convex hull of the supplied observed pixel positions.
    /// Use <see cref="PlanarCalibrationTeaching"/> to estimate a calibration from correspondences.</remarks>
    public sealed class PlanarPixelCalibration
    {
        private const double Roundoff = 64 * 2.2204460492503131e-16;
        private readonly PlanarRadialPixelFrame opticalFrame;
        private readonly double[] h;
        private readonly int denominatorSign;

        public Size ImageSize => opticalFrame.ImageSize;
        public IReadOnlyList<Point2d> ValidPixelHull { get; }

        /// <param name="imageSize">Width and height of the original sensor image, in pixels.</param>
        /// <param name="principalPointPx">Principal point in the original image.</param>
        /// <param name="focalLengthPx">Positive horizontal and vertical focal lengths in pixels, zero skew.</param>
        /// <param name="k1">First radial coefficient in normalized camera coordinates.</param>
        /// <param name="k2">Second radial coefficient. Distorted radius = r * (1 + k1*r² + k2*r⁴).</param>
        /// <param name="maximumIdealRadius">Maximum undistorted normalized radius on the calibrated, strictly increasing lens branch.</param>
        /// <param name="idealPixelToMillimeters">Nine row-major coefficients of the homography from undistorted pixel centers to physical XY in mm.</param>
        /// <param name="observedPixels">Distorted pixel centers supporting the calibration, in any order. At least three noncollinear sites.</param>
        public PlanarPixelCalibration(Size imageSize, Point2d principalPointPx, Point2d focalLengthPx, double k1, double k2,
            double maximumIdealRadius, IReadOnlyList<double> idealPixelToMillimeters, IReadOnlyList<Point2d> observedPixels)
            : this(new PlanarRadialPixelFrame(imageSize, principalPointPx, focalLengthPx, k1, k2, maximumIdealRadius),
                idealPixelToMillimeters, observedPixels)
        {
        }

        internal PlanarPixelCalibration(PlanarRadialPixelFrame opticalFrame, IReadOnlyList<double> idealPixelToMillimeters,
            IReadOnlyList<Point2d> observedPixels)
        {
            this.opticalFrame = opticalFrame;
            h = NormalizeHomography(idealPixelToMillimeters);
            if (observedPixels == null) throw new ArgumentNullException(nameof(observedPixels));
            var sites = observedPixels.ToArray();
            foreach (var p in sites)
                if (!Finite(p.X) || !Finite(p.Y) || p.X < 0 || p.Y < 0 || p.X >= ImageSize.Width || p.Y >= ImageSize.Height)
                    throw new ArgumentOutOfRangeException(nameof(observedPixels), "Each support point must lie in the source image.");
            ValidPixelHull = Array.AsReadOnly(BuildHull(sites));
            foreach (var p in sites)
            {
                if (!TryProject(p, out _, out _, out int sign) || (denominatorSign != 0 && denominatorSign != sign))
                    throw new ArgumentException("Calibration sites exceed the radial range or span an unrepresentable projective branch.", nameof(observedPixels));
                denominatorSign = sign;
            }
        }

        /// <summary>Maps a pixel inside the observed support. Every refusal returns a null physical position.</summary>
        public PlanarCalibrationStatus MapToMillimeters(Point2d distortedPixel, out Point2d? millimeters) =>
            Map(distortedPixel, out millimeters, out _);

        private PlanarCalibrationStatus Map(Point2d distortedPixel, out Point2d? millimeters, out Point2d ideal)
        {
            millimeters = null;
            ideal = default;
            if (!Finite(distortedPixel.X) || !Finite(distortedPixel.Y)) return PlanarCalibrationStatus.InvalidPixel;
            if (distortedPixel.X < 0 || distortedPixel.Y < 0 || distortedPixel.X >= ImageSize.Width || distortedPixel.Y >= ImageSize.Height)
                return PlanarCalibrationStatus.OutsideCalibratedDomain;
            for (int i = 0; i < ValidPixelHull.Count; i++)
                if (Cross(ValidPixelHull[i], ValidPixelHull[(i + 1) % ValidPixelHull.Count], distortedPixel) < 0)
                    return PlanarCalibrationStatus.OutsideCalibratedDomain;
            if (!TryProject(distortedPixel, out var position, out ideal, out int sign) || sign != denominatorSign)
                return PlanarCalibrationStatus.Unrepresentable;
            millimeters = position;
            return PlanarCalibrationStatus.Measured;
        }

        /// <summary>Measures the Euclidean separation of two accepted pixel positions in millimeters.</summary>
        public PlanarCalibrationStatus MeasureDistanceMillimeters(Point2d first, Point2d second, out double? distance)
        {
            distance = null;
            var status = Map(first, out var aMm, out var p1);
            if (status != PlanarCalibrationStatus.Measured) return status;
            status = Map(second, out _, out var p2);
            if (status != PlanarCalibrationStatus.Measured) return status;
            // Evaluate H(p2)-H(p1) using the pixel displacement. Subtracting two
            // rounded positions alone would lose small lengths at large world origins.
            double scale = Math.Max(1, Math.Max(Math.Max(Math.Abs(p1.X), Math.Abs(p1.Y)), Math.Max(Math.Abs(p2.X), Math.Abs(p2.Y))));
            double dx = ScaledDifference(p2.X, p1.X, scale), dy = ScaledDifference(p2.Y, p1.Y, scale);
            double den = h[6] * (p2.X / scale) + h[7] * (p2.Y / scale) + h[8] / scale;
            double change = h[6] * dx + h[7] * dy;
            double value = PlanarRadialPixelFrame.Norm((h[0] * dx + h[1] * dy - aMm.Value.X * change) / den,
                (h[3] * dx + h[4] * dy - aMm.Value.Y * change) / den);
            if (!Finite(value)) return PlanarCalibrationStatus.Unrepresentable;
            distance = value;
            return PlanarCalibrationStatus.Measured;
        }

        private static double ScaledDifference(double second, double first, double scale) =>
            Finite(second - first) ? (second - first) / scale : second / scale - first / scale;

        private bool TryProject(Point2d pixel, out Point2d physical, out Point2d ideal, out int sign)
        {
            physical = default;
            sign = 0;
            if (!opticalFrame.TryUndistort(pixel, out ideal)) return false;
            double coordinateScale = Math.Max(1, Math.Max(Math.Abs(ideal.X), Math.Abs(ideal.Y)));
            double x = ideal.X / coordinateScale, y = ideal.Y / coordinateScale, w = 1 / coordinateScale;
            double dx = h[6] * x, dy = h[7] * y, dw = h[8] * w;
            double denom = dx + dy + dw;
            if (Math.Abs(denom) <= Roundoff * (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dw))) return false;
            var p = new Point2d((h[0] * x + h[1] * y + h[2] * w) / denom, (h[3] * x + h[4] * y + h[5] * w) / denom);
            if (!Finite(p.X) || !Finite(p.Y)) return false;
            physical = p;
            sign = Math.Sign(denom);
            return true;
        }

        private static double[] NormalizeHomography(IReadOnlyList<double> coefficients)
        {
            if (coefficients == null) throw new ArgumentNullException(nameof(coefficients));
            if (coefficients.Count != 9) throw new ArgumentException("Expected a row-major 3 by 3 homography.", nameof(coefficients));
            double[] m = coefficients.ToArray();
            if (m.Any(value => !Finite(value))) throw new ArgumentException("Homography must be finite.", nameof(coefficients));
            double scale = m.Max(value => Math.Abs(value));
            if (scale == 0) throw new ArgumentException("Zero homography.", nameof(coefficients));
            for (int i = 0; i < m.Length; i++) m[i] /= scale;
            // Row scaling keeps the determinant test independent of physical units and overall homogeneous scale.
            double[] n = (double[])m.Clone();
            for (int i = 0; i < 9; i += 3)
            {
                double s = Math.Max(Math.Abs(n[i]), Math.Max(Math.Abs(n[i + 1]), Math.Abs(n[i + 2])));
                if (s == 0) throw new ArgumentException("Zero homography row.", nameof(coefficients));
                for (int j = i; j < i + 3; j++) n[j] /= s;
            }
            double[] terms = { n[0]*n[4]*n[8], n[1]*n[5]*n[6], n[2]*n[3]*n[7], -n[2]*n[4]*n[6], -n[1]*n[3]*n[8], -n[0]*n[5]*n[7] };
            if (Math.Abs(terms.Sum()) <= Roundoff * terms.Sum(t => Math.Abs(t)))
                throw new ArgumentException("Numerically degenerate homography.", nameof(coefficients));
            return m;
        }

        private static Point2d[] BuildHull(Point2d[] sites)
        {
            var sorted = sites.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
            if (sorted.Length < 3) throw new ArgumentException("At least three distinct support pixels are required.");
            var hull = new List<Point2d>();
            void Append(Point2d p, int start)
            {
                while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            foreach (var p in sorted) Append(p, 0);
            int last = hull.Count - 1;
            for (int i = sorted.Length - 2; i >= 0; i--) Append(sorted[i], last);
            hull.RemoveAt(hull.Count - 1);
            if (hull.Count < 3) throw new ArgumentException("Collinear calibration support.");
            return hull.ToArray();
        }

        private static double Cross(Point2d a, Point2d b, Point2d p) => (b.X-a.X)*(p.Y-a.Y) - (b.Y-a.Y)*(p.X-a.X);

    }

    internal sealed class PlanarRadialPixelFrame
    {
        private const double Roundoff = 64 * 2.2204460492503131e-16;
        private readonly AffinePixelFrame frame;
        private readonly double radius, a, b, minimumDerivative, distortedLimit;

        internal Size ImageSize => frame.LocalImageSize;

        internal PlanarRadialPixelFrame(Size imageSize, Point2d principalPointPx, Point2d focalLengthPx,
            double k1, double k2, double maximumIdealRadius)
        {
            if (!(focalLengthPx.X > 0 && focalLengthPx.Y > 0)) throw new ArgumentOutOfRangeException(nameof(focalLengthPx));
            frame = new AffinePixelFrame(imageSize, principalPointPx, new Point2d(focalLengthPx.X, 0), new Point2d(0, focalLengthPx.Y));
            if (!Finite(maximumIdealRadius) || maximumIdealRadius <= 0) throw new ArgumentOutOfRangeException(nameof(maximumIdealRadius));
            radius = maximumIdealRadius;
            a = k1 * radius * radius;
            b = k2 * radius * radius * radius * radius;
            // Derivative at r = radius * sqrt(t) is quadratic in t on [0,1].
            double derivativeA = 3 * a, derivativeB = 5 * b;
            if (!Finite(derivativeA) || !Finite(derivativeB))
                throw new ArgumentException("Radial coefficients exceed the representable range at the declared radius.");
            minimumDerivative = Math.Min(1, 1 + derivativeA + derivativeB);
            if (derivativeB > 0 && derivativeA < 0)
            {
                double vertex = -.5 * derivativeA / derivativeB;
                if (vertex < 1) minimumDerivative = Math.Min(minimumDerivative, 1 + vertex * (derivativeA + vertex * derivativeB));
            }
            distortedLimit = radius * (1 + a + b);
            if (!Finite(distortedLimit) || distortedLimit <= 0 || !Finite(minimumDerivative) || minimumDerivative <= Roundoff)
                throw new ArgumentException("The lens model must be finite and strictly increasing throughout the declared radius.");
        }

        internal bool TryUndistort(Point2d pixel, out Point2d ideal)
        {
            ideal = pixel;
            try
            {
                Point2d distorted = frame.MapToLocal(pixel);
                double rd = Norm(distorted.X, distorted.Y);
                if (!Finite(rd) || rd > distortedLimit) return false;
                if (rd == 0 || (a == 0 && b == 0)) return true;
                // The minimum derivative bounds the root above, even very close to the optical axis.
                double low = 0, high = Math.Min(radius, rd / minimumDerivative), scale = 1;
                // A strong positive coefficient can place the root many binary exponents
                // below the initial bound. Ordinary lenses converge in about 50 steps.
                while (true)
                {
                    double r = low + (high - low) * .5;
                    double t = r / radius;
                    t *= t;
                    scale = 1 + t * (a + t * b);
                    double estimate = r * scale;
                    if (r == low || r == high || estimate == rd) break;
                    if (estimate < rd) low = r;
                    else high = r;
                }
                double ru = rd / scale, u = ru / radius;
                double forward = ru * (1 + u * u * (a + u * u * b));
                if (!Finite(forward) || Math.Abs(forward - rd) > Roundoff * rd) return false;
                ideal = frame.MapToSource(new Point2d(distorted.X / scale, distorted.Y / scale));
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        internal static double Norm(double x, double y)
        {
            double scale = Math.Max(Math.Abs(x), Math.Abs(y));
            if (scale == 0 || !Finite(scale)) return scale;
            x /= scale;
            y /= scale;
            return scale * Math.Sqrt(x*x + y*y);
        }
    }
}
