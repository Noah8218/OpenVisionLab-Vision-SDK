using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    public enum ContourNormalStatus { Measured, NoIntersection, Ambiguous }

    public sealed class ContourDeviationStation
    {
        internal ContourDeviationStation(Point2d point, Point2d normal, double start, double end, ContourNormalStatus status, double? signed)
        { Point = point; OutwardNormal = normal; StartArcPx = start; EndArcPx = end; Status = status; SignedDistancePx = signed; }
        public Point2d Point { get; }
        public Point2d OutwardNormal { get; }
        public double StartArcPx { get; }
        public double EndArcPx { get; }
        public ContourNormalStatus Status { get; }
        public double? SignedDistancePx { get; }
    }

    /// <summary>Normal intersections of two registered closed outlines, both in one pixel frame.
    /// The reference must be a simple ring (omit any repeated terminal vertex). Positive is outward for either winding.</summary>
    public sealed class ContourDeviationInspection
    {
        private ContourDeviationInspection(List<ContourDeviationStation> stations, double raised, double recessed, double unknown)
        { Stations = stations.AsReadOnly(); RaisedArcPx = raised; RecessedArcPx = recessed; UnmeasuredArcPx = unknown; }
        public IReadOnlyList<ContourDeviationStation> Stations { get; }
        public double RaisedArcPx { get; }
        public double RecessedArcPx { get; }
        public double UnmeasuredArcPx { get; }

        /// <summary>Samples each reference edge at interval midpoints, with interval length at most stationSpacingPx.
        /// Lengths sum these intervals; a second distinct intersection or an overlapping segment makes the station ambiguous.</summary>
        public static ContourDeviationInspection Measure(IReadOnlyList<Point2d> reference, IReadOnlyList<Point2d> observed,
            double stationSpacingPx, double searchReachPx, double defectDepthPx, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (!(stationSpacingPx > 0) || double.IsInfinity(stationSpacingPx)) throw new ArgumentOutOfRangeException(nameof(stationSpacingPx));
            if (!(searchReachPx > 0) || double.IsInfinity(searchReachPx)) throw new ArgumentOutOfRangeException(nameof(searchReachPx));
            if (!(defectDepthPx > 0 && defectDepthPx <= searchReachPx)) throw new ArgumentOutOfRangeException(nameof(defectDepthPx));
            cancellationToken.ThrowIfCancellationRequested();
            double winding = ValidateRing(reference, nameof(reference));
            ValidateRing(observed, nameof(observed));
            double arc = 0, raised = 0, recessed = 0, unknown = 0;
            var stations = new List<ContourDeviationStation>();
            for (int edge = 0; edge < reference.Count; edge++)
            {
                Point2d a = reference[edge], b = reference[(edge + 1) % reference.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
                double count = Math.Max(1, Math.Ceiling(length / stationSpacingPx));
                if (count > int.MaxValue - stations.Count) throw new ArgumentOutOfRangeException(nameof(stationSpacingPx), "Requested station count exceeds the addressable range.");
                int n = (int)count;
                var normal = new Point2d(winding * dy / length, -winding * dx / length);
                double span = length / n;
                for (int k = 0; k < n; k++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    double f = (k + .5) / n;
                    var p = new Point2d(a.X + dx * f, a.Y + dy * f);
                    var status = Intersect(p, normal, observed, searchReachPx, cancellationToken, out double? distance);
                    stations.Add(new ContourDeviationStation(p, normal, arc + k * span, arc + (k + 1) * span, status, distance));
                    if (!distance.HasValue) unknown += span;
                    else if (distance.Value >= defectDepthPx) raised += span;
                    else if (distance.Value <= -defectDepthPx) recessed += span;
                }
                arc += length;
            }
            return new ContourDeviationInspection(stations, raised, recessed, unknown);
        }

        private static double ValidateRing(IReadOnlyList<Point2d> ring, string name)
        {
            if (ring == null) throw new ArgumentNullException(name);
            if (ring.Count < 3) throw new ArgumentException("Expected a simple closed polygon with at least three vertices.", name);
            Point2d origin = ring[0];
            double area = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                Point2d a = ring[i], b = ring[(i + 1) % ring.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
                if (!(l > 0) || double.IsInfinity(l)) throw new ArgumentException("Ring contains a repeated or nonfinite edge.", name);
                area += (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);
            }
            if (!(area < 0 || area > 0) || double.IsInfinity(area)) throw new ArgumentException("Ring must have finite nonzero signed area.", name);
            return Math.Sign(area);
        }

        private static ContourNormalStatus Intersect(Point2d p, Point2d n, IReadOnlyList<Point2d> ring, double reach,
            CancellationToken token, out double? distance)
        {
            distance = null;
            double? first = null;
            for (int i = 0; i < ring.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                Point2d a = ring[i], b = ring[(i + 1) % ring.Count];
                double ax = a.X - p.X, ay = a.Y - p.Y, bx = b.X - p.X, by = b.Y - p.Y;
                double ta = ax * n.Y - ay * n.X, tb = bx * n.Y - by * n.X;
                double da = ax * n.X + ay * n.Y, db = bx * n.X + by * n.Y;
                if (ta == tb)
                {
                    if (ta == 0 && Math.Min(da, db) <= reach && Math.Max(da, db) >= -reach) return ContourNormalStatus.Ambiguous;
                    continue;
                }
                if ((ta > 0 && tb > 0) || (ta < 0 && tb < 0)) continue;
                double d = ta == 0 ? da : tb == 0 ? db : da + (db - da) * (ta / (ta - tb));
                if (Math.Abs(d) > reach) continue;
                if (first.HasValue && first.Value != d) return ContourNormalStatus.Ambiguous;
                first = d;
            }
            distance = first;
            return first.HasValue ? ContourNormalStatus.Measured : ContourNormalStatus.NoIntersection;
        }
    }
}
