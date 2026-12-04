using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Association of one station's selected edge with calibrated or taught, disjoint radial bands.</summary>
    public sealed class CaliperRingStation
    {
        internal CaliperRingStation(int id, bool retained, int? band, double? radius, double? bearing)
        { StationId = id; Retained = retained; BandIndex = band; DatumRadiusPx = radius; DatumBearingDegrees = bearing; }
        public int StationId { get; }
        public bool Retained { get; }
        public int? BandIndex { get; }
        public double? DatumRadiusPx { get; }
        public double? DatumBearingDegrees { get; }
    }

    /// <summary>Observed and retained station counts and the largest directed empty interval between retained bearings.</summary>
    public sealed class CaliperRingBand
    {
        internal CaliperRingBand(double radius, int observed, int retained, double? gap)
        { NominalRadiusPx = radius; ObservedCount = observed; RetainedCount = retained; MaximumGapDegrees = gap; }
        public double NominalRadiusPx { get; }
        public int ObservedCount { get; }
        public int RetainedCount { get; }
        /// <summary>Null for no retained station, 360 for one.</summary>
        public double? MaximumGapDegrees { get; }
    }

    /// <summary>Checks a circle fit's selected station edges against radial bands about an independently supplied image datum.</summary>
    /// <remarks>The caller establishes datum identity and the meaning of the bands. Suppressed peaks without an
    /// observed point cannot establish support. The original caliper observations, fit and quality result are preserved.</remarks>
    public sealed class CaliperRingAssociation
    {
        private CaliperRingAssociation(CaliperRingStation[] stations, CaliperRingBand[] bands, int target,
            int unassigned, int competing, CaliperAcceptance inputAcceptance, string reason)
        {
            Stations = Array.AsReadOnly(stations);
            Bands = Array.AsReadOnly(bands);
            TargetBandIndex = target;
            UnassignedRetainedCount = unassigned;
            OtherBandRetainedCount = competing;
            InputAcceptance = inputAcceptance;
            Reason = reason;
        }

        public IReadOnlyList<CaliperRingStation> Stations { get; }
        public IReadOnlyList<CaliperRingBand> Bands { get; }
        public int TargetBandIndex { get; }
        public int UnassignedRetainedCount { get; }
        public int OtherBandRetainedCount { get; }
        public CaliperAcceptance InputAcceptance { get; }
        public string Reason { get; }
        public bool Supported => Reason == "Supported";

        /// <summary>Requires a quality-accepted circle, every retained observation on the target band, the specified
        /// count and maximum gap. The tolerance is inclusive. Nominal radii must be ascending with non-touching bands.</summary>
        public static CaliperRingAssociation Evaluate(CaliperMeasurementEvidence measurement, Point2d datum,
            IReadOnlyList<double> nominalRadiiPx, double tolerancePx, int targetBandIndex, int minimumTargetCount,
            double maximumTargetGapDegrees, CancellationToken cancellationToken = default)
        {
            if (measurement == null) throw new ArgumentNullException(nameof(measurement));
            if (measurement.Shape != CaliperShape.Circle) throw new ArgumentException("Expected circle station evidence.", nameof(measurement));
            if (!(datum.X >= 0 && datum.Y >= 0 && datum.X <= measurement.InputImageSize.Width - 1 && datum.Y <= measurement.InputImageSize.Height - 1))
                throw new ArgumentOutOfRangeException(nameof(datum), "Datum must lie in the observed image.");
            if (nominalRadiiPx == null) throw new ArgumentNullException(nameof(nominalRadiiPx));
            if (nominalRadiiPx.Count == 0 || targetBandIndex < 0 || targetBandIndex >= nominalRadiiPx.Count)
                throw new ArgumentOutOfRangeException(nameof(targetBandIndex));
            if (!(tolerancePx > 0 && tolerancePx < double.PositiveInfinity)) throw new ArgumentOutOfRangeException(nameof(tolerancePx));
            if (minimumTargetCount <= 0) throw new ArgumentOutOfRangeException(nameof(minimumTargetCount));
            if (!(maximumTargetGapDegrees > 0 && maximumTargetGapDegrees <= 360)) throw new ArgumentOutOfRangeException(nameof(maximumTargetGapDegrees));
            cancellationToken.ThrowIfCancellationRequested();
            double[] radii = nominalRadiiPx.ToArray();
            var bearings = new List<double>[radii.Length];
            int[] observed = new int[radii.Length];
            for (int i = 0; i < radii.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!(radii[i] > tolerancePx && radii[i] < double.PositiveInfinity) ||
                    (i > 0 && radii[i] - radii[i - 1] <= 2 * tolerancePx))
                    throw new ArgumentException("Expected positive, disjoint, ascending radial bands.", nameof(nominalRadiiPx));
                bearings[i] = new List<double>();
            }

            var stations = new CaliperRingStation[measurement.Stations.Count];
            var retained = new HashSet<int>(measurement.UsedPointIds);
            int other = 0, unassigned = 0;
            for (int i = 0; i < stations.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var station = measurement.Stations[i];
                bool used = retained.Contains(station.StationId);
                int? band = null;
                double? radius = null, bearing = null;
                if (station.EdgePoint is Point2d p)
                {
                    double dx = p.X - datum.X, dy = p.Y - datum.Y;
                    radius = Math.Sqrt(dx * dx + dy * dy);
                    if (radius > 0)
                    {
                        double a = Math.Atan2(dy, dx) * 180 / Math.PI;
                        bearing = a < 0 ? a + 360 : a;
                    }
                    int index = Array.BinarySearch(radii, radius.Value);
                    if (index < 0)
                    {
                        index = ~index;
                        if (index > 0 && (index == radii.Length || radius - radii[index - 1] <= radii[index] - radius)) index--;
                    }
                    if (index < radii.Length && Math.Abs(radius.Value - radii[index]) <= tolerancePx)
                    {
                        band = index;
                        observed[index]++;
                        if (used) bearings[index].Add(bearing.Value);
                    }
                    if (used && !band.HasValue) unassigned++;
                    else if (used && band != targetBandIndex) other++;
                }
                stations[i] = new CaliperRingStation(station.StationId, used, band, radius, bearing);
            }

            var bands = new CaliperRingBand[radii.Length];
            for (int i = 0; i < bands.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var angles = bearings[i];
                double? gap = null;
                if (angles.Count > 0)
                {
                    angles.Sort();
                    double largest = 360 - (angles[angles.Count - 1] - angles[0]);
                    for (int j = 1; j < angles.Count; j++) largest = Math.Max(largest, angles[j] - angles[j - 1]);
                    gap = largest;
                }
                bands[i] = new CaliperRingBand(radii[i], observed[i], angles.Count, gap);
            }
            var target = bands[targetBandIndex];
            string reason;
            if (measurement.Circle == null) reason = "NoCircleFit";
            else if (other > 0) reason = "OtherBandRetained";
            else if (unassigned > 0) reason = "UnassignedRetained";
            else if (target.RetainedCount < minimumTargetCount) reason = "InsufficientTargetCount";
            else if (target.MaximumGapDegrees > maximumTargetGapDegrees) reason = "TargetGap";
            else if (measurement.Acceptance != CaliperAcceptance.Accepted) reason = "InputQualityNotAccepted";
            else reason = "Supported";
            return new CaliperRingAssociation(stations, bands, targetBandIndex, unassigned, other, measurement.Acceptance, reason);
        }
    }
}
