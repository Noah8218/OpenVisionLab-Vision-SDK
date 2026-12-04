using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;
using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Allowed joint interval in arc-length pixels measured from the first CAD path vertex.</summary>
    public sealed class BandPathJoint
    {
        public BandPathJoint(double startPx, double endPx)
        {
            if (!(startPx >= 0 && endPx > startPx) || double.IsInfinity(endPx)) throw new ArgumentException("Expected an ordered finite joint interval.");
            StartPx = startPx; EndPx = endPx;
        }
        public double StartPx { get; }
        public double EndPx { get; }
    }

    public enum BandPathStatus { Band, ConfirmedBackground, Unmeasured }

    public sealed class BandPathStation
    {
        internal BandPathStation(Point2d point, double start, double end, bool joint, BandPathStatus status, IntensityBandStatus profile,
            double? width, double? offset)
        { Point = point; StartPx = start; EndPx = end; ExpectedJoint = joint; Status = status; ProfileStatus = profile; WidthPx = width; OffsetPx = offset; }
        public Point2d Point { get; }
        public double StartPx { get; }
        public double EndPx { get; }
        public bool ExpectedJoint { get; }
        public BandPathStatus Status { get; }
        public IntensityBandStatus ProfileStatus { get; }
        public double? WidthPx { get; }
        public double? OffsetPx { get; }
    }

    /// <summary>Scans a Gray8 frame along normals to a registered piecewise-linear band path.
    /// A flat profile is a confirmed gap only if the entire cross-section matches the independently taught background.</summary>
    public sealed class BandPathInspection
    {
        private BandPathInspection(List<BandPathStation> stations, double gap, double unknown)
        { Stations = stations.AsReadOnly(); UnexpectedGapPx = gap; UnmeasuredRequiredPx = unknown; }
        public IReadOnlyList<BandPathStation> Stations { get; }
        public double UnexpectedGapPx { get; }
        public double UnmeasuredRequiredPx { get; }

        /// <summary>Distances are in source pixels. Each station represents the interval around its midpoint;
        /// gaps and joint endpoints are localized to the selected station resolution. A closed path can repeat its first point.</summary>
        public static BandPathInspection Measure(Mat source, IReadOnlyList<Point2d> path, double stationSpacingPx, int profileRadiusPx,
            bool brightBand, double level, double minimumContrast, double minimumWidthPx, double maximumWidthPx, double maximumOffsetPx,
            byte backgroundLevel, byte backgroundTolerance, IReadOnlyList<BandPathJoint> allowedJoints = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(source, nameof(source));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (path.Count < 2) throw new ArgumentException("Expected at least one path segment.", nameof(path));
            if (!(stationSpacingPx > 0) || double.IsInfinity(stationSpacingPx)) throw new ArgumentOutOfRangeException(nameof(stationSpacingPx));
            if (profileRadiusPx < 1 || profileRadiusPx > (int.MaxValue - 1) / 2) throw new ArgumentOutOfRangeException(nameof(profileRadiusPx));
            if (!(maximumOffsetPx >= 0) || double.IsInfinity(maximumOffsetPx)) throw new ArgumentOutOfRangeException(nameof(maximumOffsetPx));
            if (!(level > 0 && level < 255)) throw new ArgumentOutOfRangeException(nameof(level));
            if (!(minimumContrast > 0 && minimumContrast <= 255)) throw new ArgumentOutOfRangeException(nameof(minimumContrast));
            if (!(minimumWidthPx > 0 && maximumWidthPx >= minimumWidthPx) || double.IsInfinity(maximumWidthPx))
                throw new ArgumentException("Expected finite ordered positive widths.");
            if (brightBand ? backgroundLevel + backgroundTolerance >= level : backgroundLevel - backgroundTolerance <= level)
                throw new ArgumentOutOfRangeException(nameof(backgroundTolerance), "The confirmed background interval must lie strictly on the background side of the edge threshold.");
            cancellationToken.ThrowIfCancellationRequested();

            var lengths = new double[path.Count - 1];
            double pathLength = 0;
            for (int i = 0; i < lengths.Length; i++)
            {
                double dx = path[i + 1].X - path[i].X, dy = path[i + 1].Y - path[i].Y;
                lengths[i] = Math.Sqrt(dx * dx + dy * dy);
                if (!(lengths[i] > 0) || double.IsInfinity(lengths[i])) throw new ArgumentException("Path contains an invalid or repeated vertex.", nameof(path));
                pathLength += lengths[i];
            }
            if (allowedJoints != null)
                foreach (var joint in allowedJoints)
                    if (joint == null || joint.EndPx > pathLength) throw new ArgumentException("Joint is outside the path.", nameof(allowedJoints));

            var sampler = new Gray8BilinearSampler(source);
            var stations = new List<BandPathStation>();
            // A segment longer than the image diagonal cannot have both bilinear endpoints supported.
            // Preserve the required station locations without allocating a potentially enormous empty profile.
            double diagonal = Math.Sqrt((double)source.Cols * source.Cols + (double)source.Rows * source.Rows);
            var profile = 2.0 * profileRadiusPx <= diagonal ? new double[2 * profileRadiusPx + 1] : null;
            double gap = 0, unknown = 0, arc = 0;
            for (int edge = 0; edge < lengths.Length; edge++)
            {
                Point2d a = path[edge], b = path[edge + 1];
                double length = lengths[edge], dx = (b.X - a.X) / length, dy = (b.Y - a.Y) / length;
                double n = Math.Max(1, Math.Ceiling(length / stationSpacingPx));
                if (n > int.MaxValue - stations.Count) throw new ArgumentOutOfRangeException(nameof(stationSpacingPx));
                double span = length / n;
                for (int i = 0; i < (int)n; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    double along = (i + .5) * span, position = arc + along;
                    var p = new Point2d(a.X + dx * along, a.Y + dy * along);
                    bool joint = false, background = true;
                    if (allowedJoints != null)
                        foreach (var j in allowedJoints) if (position >= j.StartPx && position < j.EndPx) { joint = true; break; }
                    if (profile == null)
                    {
                        stations.Add(new BandPathStation(p, arc + i * span, arc + (i + 1) * span, joint,
                            BandPathStatus.Unmeasured, IntensityBandStatus.MissingSample, null, null));
                        if (!joint) unknown += span;
                        continue;
                    }
                    for (int k = -profileRadiusPx; k <= profileRadiusPx; k++)
                    {
                        if ((k & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                        bool sampled = sampler.TrySample(p.X - dy * k, p.Y + dx * k, out double value);
                        profile[k + profileRadiusPx] = sampled ? value : double.NaN;
                        background &= sampled && Math.Abs(value - backgroundLevel) <= backgroundTolerance;
                    }
                    var found = IntensityBandLocation.Locate(profile, brightBand, level, minimumContrast, minimumWidthPx, maximumWidthPx, cancellationToken);
                    double? offset = found.Selected?.CenterPx - profileRadiusPx;
                    bool located = offset.HasValue && Math.Abs(offset.Value) <= maximumOffsetPx;
                    var status = located ? BandPathStatus.Band : background ? BandPathStatus.ConfirmedBackground : BandPathStatus.Unmeasured;
                    stations.Add(new BandPathStation(p, arc + i * span, arc + (i + 1) * span, joint, status, found.Status,
                        located ? (double?)found.Selected.WidthPx : null, offset));
                    if (!joint && status == BandPathStatus.ConfirmedBackground) gap += span;
                    if (!joint && status == BandPathStatus.Unmeasured) unknown += span;
                }
                arc += length;
            }
            GC.KeepAlive(source);
            return new BandPathInspection(stations, gap, unknown);
        }
    }
}
