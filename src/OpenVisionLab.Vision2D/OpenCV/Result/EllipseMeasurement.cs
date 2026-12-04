using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    public enum EllipseMeasurementStatus
    {
        Measured, OrientationAmbiguous, InsufficientPoints, DegenerateGeometry, InsufficientArcCoverage, ResidualRejected, CurvatureUnresolved
    }

    /// <summary>Ellipse fitted to visible boundary samples in one source-pixel frame.</summary>
    public sealed class EllipseMeasurement
    {
        private EllipseMeasurement(EllipseMeasurementStatus status, int count, double? coverage = null, double? rms = null,
            Point2d? center = null, double? major = null, double? minor = null, double? angle = null)
        {
            Status = status;
            DistinctPointCount = count;
            CoverageDegrees = coverage;
            RadialRmsPx = rms;
            Center = center;
            MajorDiameterPx = major;
            MinorDiameterPx = minor;
            MajorAxisAngleDegrees = angle;
        }

        public EllipseMeasurementStatus Status { get; }
        public int DistinctPointCount { get; }
        /// <summary>360 minus the largest gap between observed eccentric anomalies on the fitted ellipse.</summary>
        public double? CoverageDegrees { get; }
        /// <summary>RMS distance in pixels to the ellipse along each sample's ray from the fitted center.</summary>
        public double? RadialRmsPx { get; }
        public Point2d? Center { get; }
        public double? MajorDiameterPx { get; }
        public double? MinorDiameterPx { get; }
        /// <summary>Major-axis orientation modulo 180 degrees, clockwise in x-right/y-down image coordinates.</summary>
        public double? MajorAxisAngleDegrees { get; }

        /// <summary>Fits the returned contour vertices. A clipped or approximated contour should contain only the
        /// relevant ellipse boundary; omit artificial chords and occluder edges before calling Measure.</summary>
        public static EllipseMeasurement FromContour(ContourResult contour, double minimumCoverageDegrees,
            double maximumRadialRmsPx, double minimumRelativeAxisGap)
        {
            if (contour == null) throw new ArgumentNullException(nameof(contour));
            return Measure(contour.Contours.Select(p => new Point2d(p.X, p.Y)), minimumCoverageDegrees,
                maximumRadialRmsPx, minimumRelativeAxisGap);
        }

        /// <summary>Fits observed station edges. Line/circle fit acceptance and trimming describe a different model;
        /// missing stations contribute no observation. Caller selects scans of the same physical boundary.</summary>
        public static EllipseMeasurement FromCaliper(CaliperMeasurementEvidence evidence, double minimumCoverageDegrees,
            double maximumRadialRmsPx, double minimumRelativeAxisGap)
        {
            if (evidence == null) throw new ArgumentNullException(nameof(evidence));
            var observed = evidence.Stations.Where(s => s.Status == CaliperStationStatus.EdgeFound && s.EdgePoint.HasValue);
            return Measure(observed.Select(s => s.EdgePoint.Value), minimumCoverageDegrees, maximumRadialRmsPx, minimumRelativeAxisGap);
        }

        /// <summary>Fits distinct observed points with OpenCV after centering and scaling. Supply a minimum observed
        /// arc in (0,360], maximum radial RMS in pixels and minimum (major-minor)/major in [0,1). At or below
        /// the axis-gap limit the center and diameters remain measured, while the angle is absent. If a straight
        /// line also fits the observations within the supplied RMS tolerance, their curvature is unresolved.</summary>
        public static EllipseMeasurement Measure(IEnumerable<Point2d> observations, double minimumCoverageDegrees,
            double maximumRadialRmsPx, double minimumRelativeAxisGap)
        {
            if (observations == null) throw new ArgumentNullException(nameof(observations));
            if (!(minimumCoverageDegrees > 0 && minimumCoverageDegrees <= 360))
                throw new ArgumentOutOfRangeException(nameof(minimumCoverageDegrees));
            if (!Finite(maximumRadialRmsPx) || maximumRadialRmsPx < 0)
                throw new ArgumentOutOfRangeException(nameof(maximumRadialRmsPx));
            if (!(minimumRelativeAxisGap >= 0 && minimumRelativeAxisGap < 1))
                throw new ArgumentOutOfRangeException(nameof(minimumRelativeAxisGap));

            var points = observations.Distinct().ToArray();
            int count = points.Length;
            if (points.Any(p => !Finite(p.X) || !Finite(p.Y))) throw new ArgumentException("Non-finite boundary point.", nameof(observations));
            if (count < 5) return new EllipseMeasurement(EllipseMeasurementStatus.InsufficientPoints, count);

            double xmin = points.Min(p => p.X), ymin = points.Min(p => p.Y);
            double width = points.Max(p => p.X) - xmin, height = points.Max(p => p.Y) - ymin;
            double scale = Math.Max(width, height);
            var degenerate = new EllipseMeasurement(EllipseMeasurementStatus.DegenerateGeometry, count);
            if (!(scale > 0) || !Finite(scale)) return degenerate;
            var origin = new Point2d(xmin + width * 0.5, ymin + height * 0.5);
            var local = points.Select(p => new Point2f((float)((p.X - origin.X) / scale), (float)((p.Y - origin.Y) / scale))).ToArray();

            // A line (including an oblique line) does not determine an ellipse. Check rank at fitting precision.
            double xMean = local.Average(p => (double)p.X), yMean = local.Average(p => (double)p.Y);
            double xx = 0, xy = 0, yy = 0;
            foreach (var p in local)
            {
                double x = p.X - xMean, y = p.Y - yMean;
                xx += x * x;
                yy += y * y;
                xy += x * y;
            }
            double trace = xx + yy, determinant = xx * yy - xy * xy;
            if (determinant <= 1e-12 * trace * trace || local.Distinct().Take(5).Count() < 5) return degenerate;
            // Orthogonal RMS of the best straight line. A short noisy arc can fit a small, spurious
            // ellipse with wide apparent angular coverage while having no resolvable curvature.
            double eigenGap = Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy);
            double lineRms = scale * Math.Sqrt(2 * determinant / ((trace + eigenGap) * count));
            RotatedRect fit;
            try { fit = Cv2.FitEllipse(local); }
            catch (OpenCVException) { return degenerate; }

            double major = scale * Math.Max(fit.Size.Width, fit.Size.Height);
            double minor = scale * Math.Min(fit.Size.Width, fit.Size.Height);
            double angle = (fit.Angle + (fit.Size.Width < fit.Size.Height ? 90d : 0d) + 180d) % 180d;
            var center = new Point2d(origin.X + fit.Center.X * scale, origin.Y + fit.Center.Y * scale);
            if (!(minor > 0) || !Finite(major) || !Finite(angle) || !Finite(center.X) || !Finite(center.Y)) return degenerate;

            double radians = angle * Math.PI / 180, c = Math.Cos(radians), s = Math.Sin(radians);
            double sumSquared = 0;
            var phases = new double[count];
            for (int i = 0; i < count; i++)
            {
                double dx = points[i].X - center.X, dy = points[i].Y - center.Y;
                double u = (dx * c + dy * s) / (major * 0.5), v = (dy * c - dx * s) / (minor * 0.5);
                double radius = Math.Sqrt(u * u + v * v);
                if (!(radius > 0) || !Finite(radius)) return degenerate;
                phases[i] = Math.Atan2(v, u) * 180 / Math.PI;
                double residual = Math.Sqrt(dx * dx + dy * dy) * (1 - 1 / radius);
                sumSquared += residual * residual;
            }
            Array.Sort(phases);
            double gap = 360 + phases[0] - phases[count - 1];
            for (int i = 1; i < count; i++) gap = Math.Max(gap, phases[i] - phases[i - 1]);
            double coverage = 360 - gap, rms = Math.Sqrt(sumSquared / count);
            if (!Finite(rms)) return degenerate;
            if (coverage < minimumCoverageDegrees)
                return new EllipseMeasurement(EllipseMeasurementStatus.InsufficientArcCoverage, count, coverage, rms);
            if (rms > maximumRadialRmsPx)
                return new EllipseMeasurement(EllipseMeasurementStatus.ResidualRejected, count, coverage, rms);
            if (lineRms <= maximumRadialRmsPx)
                return new EllipseMeasurement(EllipseMeasurementStatus.CurvatureUnresolved, count, coverage, rms);
            if ((major - minor) / major <= minimumRelativeAxisGap)
                return new EllipseMeasurement(EllipseMeasurementStatus.OrientationAmbiguous, count, coverage, rms, center, major, minor);
            return new EllipseMeasurement(EllipseMeasurementStatus.Measured, count, coverage, rms, center, major, minor, angle);
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
