using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Uniform local angular probes mapped into the source image, with independent angular and radial projection coverage.</summary>
    public sealed class AnnularGrayProfile
    {
        private AnnularGrayProfile(Point2d center, Point2d imageXAxis, Point2d imageYAxis, bool reflected,
            double start, double[] radii, double[] angular, double[] radial,
            int[] radiusCounts, int[] angleCounts, int valid)
        {
            Center = center;
            ImageXAxis = imageXAxis;
            ImageYAxis = imageYAxis;
            IsReflected = reflected;
            StartDegrees = start;
            RadiiPx = Array.AsReadOnly(radii);
            AngularMean = Array.AsReadOnly(angular);
            RadialMean = Array.AsReadOnly(radial);
            ObservedRadiiPerDirection = Array.AsReadOnly(radiusCounts);
            ObservedDirectionsPerRadius = Array.AsReadOnly(angleCounts);
            ObservedSampleCount = valid;
        }

        public Point2d Center { get; }
        /// <summary>Source-image displacement in pixels for one positive rectified local X pixel.</summary>
        public Point2d ImageXAxis { get; }
        /// <summary>Source-image displacement in pixels for one positive rectified local Y pixel.</summary>
        public Point2d ImageYAxis { get; }
        public bool IsReflected { get; }
        public double StartDegrees { get; }
        /// <summary>Radii in local pixels. Sample uses the source-image basis.</summary>
        public IReadOnlyList<double> RadiiPx { get; }
        /// <summary>Arithmetic mean over the declared radii, in increasing local angular order. An incomplete direction is NaN.</summary>
        public IReadOnlyList<double> AngularMean { get; }
        /// <summary>Arithmetic mean over directions, in radius order. An incomplete radius is NaN.</summary>
        public IReadOnlyList<double> RadialMean { get; }
        public IReadOnlyList<int> ObservedRadiiPerDirection { get; }
        public IReadOnlyList<int> ObservedDirectionsPerRadius { get; }
        public int ObservedSampleCount { get; }
        public bool Complete => ObservedSampleCount == AngularMean.Count * RadiiPx.Count;

        /// <summary>Reads a synchronous, caller-owned CV_8UC1 matrix. The first ray follows startDegrees,
        /// then advances clockwise in image X-right/Y-down coordinates by 360/directionCount, without a duplicate endpoint.
        /// Bilinear interpolation needs four source pixels, even for integer positions. No padding or missing-bin interpolation.</summary>
        public static AnnularGrayProfile Sample(Mat source, Point2d center, IReadOnlyList<double> radiiPx,
            int directionCount, double startDegrees = 0, CancellationToken cancellationToken = default)
            => SampleAffine(source, center, new Point2d(1, 0), new Point2d(0, 1), radiiPx, directionCount, startDegrees, cancellationToken);

        /// <summary>Samples center + radius * (cos(theta) * imageXAxis + sin(theta) * imageYAxis) directly in the caller's source image.
        /// The center already includes translation. The two columns map rectified local pixels into source pixels.
        /// A reflection reverses the apparent rotation in the image; the output indices still follow the declared local axes.</summary>
        /// <remarks>The caller establishes the mapping and its applicability. Singular and numerically degenerate bases are rejected;
        /// clipped source footprints remain missing. This operation does not estimate camera calibration.</remarks>
        public static AnnularGrayProfile SampleAffine(Mat source, Point2d center, Point2d imageXAxis, Point2d imageYAxis,
            IReadOnlyList<double> radiiPx, int directionCount, double startDegrees = 0, CancellationToken cancellationToken = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.IsDisposed || source.Empty() || source.Type() != MatType.CV_8UC1)
                throw new ArgumentException("Expected a nonempty Gray8 matrix.", nameof(source));
            if (double.IsNaN(center.X) || double.IsInfinity(center.X) || double.IsNaN(center.Y) || double.IsInfinity(center.Y))
                throw new ArgumentOutOfRangeException(nameof(center));
            if (double.IsNaN(startDegrees) || double.IsInfinity(startDegrees)) throw new ArgumentOutOfRangeException(nameof(startDegrees));
            if (directionCount < 3 || directionCount > 4096) throw new ArgumentOutOfRangeException(nameof(directionCount));
            if (radiiPx == null) throw new ArgumentNullException(nameof(radiiPx));
            if (radiiPx.Count < 1 || (long)radiiPx.Count * directionCount > 4000000)
                throw new ArgumentOutOfRangeException(nameof(radiiPx), "Expected at least one radius and at most four million probes.");
            cancellationToken.ThrowIfCancellationRequested();
            var basis = new AffineSamplingBasis(center, imageXAxis, imageYAxis);
            double[] radii = radiiPx.ToArray();
            for (int j = 0; j < radii.Length; j++)
            {
                if ((j & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!(radii[j] >= 0 && radii[j] < double.PositiveInfinity) || (j > 0 && radii[j] <= radii[j - 1]))
                    throw new ArgumentOutOfRangeException(nameof(radiiPx), "Expected finite, increasing radii.");
            }
            double start = startDegrees % 360;
            if (start < 0) start += 360;
            double[] angular = new double[directionCount], radial = new double[radii.Length];
            int[] radiusCounts = new int[directionCount], angleCounts = new int[radii.Length];
            int valid = 0;
            var sampler = new Gray8BilinearSampler(source);
            for (int i = 0; i < directionCount; i++)
            {
                double angle = (start + i * 360.0 / directionCount) % 360;
                var direction = Direction(basis, angle);
                for (int j = 0; j < radii.Length; j++)
                {
                    if ((j & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var p = basis.Along(radii[j], direction);
                    if (!sampler.TrySample(p.X, p.Y, out double value)) continue;
                    angular[i] += value;
                    radial[j] += value;
                    radiusCounts[i]++;
                    angleCounts[j]++;
                    valid++;
                }
                angular[i] = radiusCounts[i] == radii.Length ? angular[i] / radii.Length : double.NaN;
            }
            for (int j = 0; j < radii.Length; j++) radial[j] = angleCounts[j] == directionCount ? radial[j] / directionCount : double.NaN;
            cancellationToken.ThrowIfCancellationRequested();
            return new AnnularGrayProfile(center, imageXAxis, imageYAxis, basis.Reflected, start, radii, angular, radial,
                radiusCounts, angleCounts, valid);
        }

        internal static Point2d Direction(AffineSamplingBasis basis, double angle)
        {
            double theta = angle * Math.PI / 180;
            // Exact cardinal directions prevent roundoff from moving a vertical ray outside x=0.
            return basis.Direction(angle == 90 || angle == 270 ? 0 : Math.Cos(theta),
                angle == 0 || angle == 180 ? 0 : Math.Sin(theta));
        }
    }
}
