using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>A paired scan on one outward ray. Negative separation indicates reversed observed edges.</summary>
    public sealed class CaliperRadialWallStation
    {
        internal CaliperRadialWallStation(CaliperStationEvidence outer, CaliperStationEvidence inner, double direction,
            double? signed, double? fitted, bool outerRetained, bool innerRetained)
        {
            Outer = outer; Inner = inner; DirectionDegrees = direction; SignedSeparationPx = signed;
            FittedSeparationPx = fitted; OuterRetained = outerRetained; InnerRetained = innerRetained;
        }
        public int StationId => Outer.StationId;
        public CaliperStationEvidence Outer { get; }
        public CaliperStationEvidence Inner { get; }
        public double DirectionDegrees { get; }
        public double? SignedSeparationPx { get; }
        /// <summary>Separation of the outward-facing intersections on this directed scan line.
        /// Null unless the two accepted, contained circle models intersect this line.</summary>
        public double? FittedSeparationPx { get; }
        /// <summary>Signed observation minus the fitted separation on the same direction. Null for an unpaired station or absent prediction.</summary>
        public double? ObservedMinusFitPx => SignedSeparationPx - FittedSeparationPx;
        public bool OuterRetained { get; }
        public bool InnerRetained { get; }
    }

    /// <summary>Raw outward separations of the selected outer and inner edge on the same scheduled rays, alongside the fitted-circle model.</summary>
    /// <remarks>The caller supplies two measurements from the same frame and datum in the same station order.
    /// Geometry checks compare image sizes, scan directions and radial lines. Image size alone cannot prove frame identity.
    /// A sampled minimum can occur at a station discarded by the global fit. No thickness is interpolated between rays.</remarks>
    public sealed class CaliperRadialWallProfile
    {
        private CaliperRadialWallProfile(CaliperPairGeometry fit, CaliperRadialWallStation[] stations, int missing, int reversed,
            int ordered, int retained, CaliperRadialWallStation minimum, CaliperRadialWallStation retainedMinimum)
        {
            FittedWall = fit;
            Stations = Array.AsReadOnly(stations);
            MissingPairCount = missing;
            ReversedPairCount = reversed;
            OrderedPairCount = ordered;
            RetainedOrderedPairCount = retained;
            MinimumObserved = minimum;
            MinimumRetained = retainedMinimum;
        }

        public CaliperPairGeometry FittedWall { get; }
        public IReadOnlyList<CaliperRadialWallStation> Stations { get; }
        public int MissingPairCount { get; }
        public int ReversedPairCount { get; }
        public int OrderedPairCount { get; }
        public int RetainedOrderedPairCount { get; }
        /// <summary>Smallest nonnegative selected outer-minus-inner separation, first station on an exact tie.</summary>
        public CaliperRadialWallStation MinimumObserved { get; }
        /// <summary>Smallest nonnegative separation from two retained observations. Independent of fit acceptance.</summary>
        public CaliperRadialWallStation MinimumRetained { get; }

        public static CaliperRadialWallProfile Measure(CaliperMeasurementEvidence outer, CaliperMeasurementEvidence inner,
            CancellationToken cancellationToken = default)
        {
            if (outer == null) throw new ArgumentNullException(nameof(outer));
            if (inner == null) throw new ArgumentNullException(nameof(inner));
            if (outer.Shape != CaliperShape.Circle || inner.Shape != CaliperShape.Circle || outer.InputImageSize != inner.InputImageSize
                || outer.Stations.Count != inner.Stations.Count) throw new ArgumentException("Expected paired circle scans of the same image size and station count.");
            cancellationToken.ThrowIfCancellationRequested();
            var first = new HashSet<int>(outer.UsedPointIds);
            var second = new HashSet<int>(inner.UsedPointIds);
            var fit = CaliperPairGeometry.MeasureMinimumWallThickness(outer, inner);
            var stations = new CaliperRadialWallStation[outer.Stations.Count];
            CaliperRadialWallStation minimum = null, retainedMinimum = null;
            int missing = 0, reversed = 0, ordered = 0, retained = 0;
            for (int i = 0; i < stations.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var a = outer.Stations[i];
                var b = inner.Stations[i];
                double nx = a.ScanNormal.X, ny = a.ScanNormal.Y;
                double dx = a.StationCenter.X - b.StationCenter.X, dy = a.StationCenter.Y - b.StationCenter.Y;
                const double epsilon = 64 * 2.2204460492503131e-16;
                double scale = Math.Max(1, Math.Max(Math.Abs(a.StationCenter.X) + Math.Abs(b.StationCenter.X),
                    Math.Abs(a.StationCenter.Y) + Math.Abs(b.StationCenter.Y)));
                if (a.StationId != b.StationId || Math.Abs(nx - b.ScanNormal.X) > epsilon || Math.Abs(ny - b.ScanNormal.Y) > epsilon
                    || Math.Abs(dx * ny - dy * nx) > epsilon * scale)
                    throw new ArgumentException("Corresponding stations must scan the same directed radial line.");
                double? signed = null;
                if (a.EdgePoint is Point2d p && b.EdgePoint is Point2d q) signed = (p.X - q.X) * nx + (p.Y - q.Y) * ny;
                double angle = Math.Atan2(ny, nx) * 180 / Math.PI;
                double? fitted = fit.IsMeasured ? ProjectWall(a.StationCenter, a.ScanNormal, outer.Circle, inner.Circle) : null;
                var station = new CaliperRadialWallStation(a, b, angle < 0 ? angle + 360 : angle, signed, fitted,
                    first.Contains(a.StationId), second.Contains(b.StationId));
                stations[i] = station;
                if (!signed.HasValue) { missing++; continue; }
                if (signed.Value < 0) { reversed++; continue; }
                ordered++;
                if (minimum == null || signed < minimum.SignedSeparationPx) minimum = station;
                if (!station.OuterRetained || !station.InnerRetained) continue;
                retained++;
                if (retainedMinimum == null || signed < retainedMinimum.SignedSeparationPx) retainedMinimum = station;
            }
            return new CaliperRadialWallProfile(fit, stations,
                missing, reversed, ordered, retained, minimum, retainedMinimum);
        }

        private static double? ProjectWall(Point2d origin, Point2d normal, CaliperCircleGeometry outer, CaliperCircleGeometry inner)
        {
            // On a directed line the outward intersection lies one positive half-chord beyond
            // the circle center's projection. The line origin cancels in the center difference.
            double? HalfChord(CaliperCircleGeometry circle)
            {
                double cross = (circle.CenterX - origin.X) * normal.Y - (circle.CenterY - origin.Y) * normal.X;
                double ratio = Math.Abs(cross) / circle.Radius;
                if (!(ratio <= 1)) return null;
                return circle.Radius * Math.Sqrt((1 - ratio) * (1 + ratio));
            }
            double? a = HalfChord(outer), b = HalfChord(inner);
            if (!a.HasValue || !b.HasValue) return null;
            double delta = (outer.CenterX - inner.CenterX) * normal.X + (outer.CenterY - inner.CenterY) * normal.Y
                + (a.Value - b.Value);
            return double.IsNaN(delta) || double.IsInfinity(delta) ? (double?)null : delta;
        }
    }
}
