using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    public enum FeatureRowSiteStatus { Missing, Present, Duplicate, Ambiguous }

    /// <summary>A named observation projected into a directed row in one input image.</summary>
    public sealed class FeatureRowObservation
    {
        internal FeatureRowObservation(string id, Point2d center, double station, double lateral, bool inside)
        {
            Id = id; Center = center; StationPx = station; LateralOffsetPx = lateral; InRow = inside;
        }

        public string Id { get; }
        public Point2d Center { get; }
        public double StationPx { get; }
        /// <summary>Signed distance along (-axis.Y, axis.X) in input pixels.</summary>
        public double LateralOffsetPx { get; }
        public bool InRow { get; }
        public string PreviousInRowId { get; internal set; }
        /// <summary>Observed pitch along the axis, including any missed positions between observations.</summary>
        public double? PitchFromPreviousPx { get; internal set; }
        /// <summary>Inclusive eligible range in the caller's nominal positions. Different endpoints denote ambiguity.</summary>
        public int? FirstEligibleSite { get; internal set; }
        public int? LastEligibleSite { get; internal set; }
    }

    public sealed class FeatureRowSite
    {
        internal FeatureRowSite(double position, int assigned, int ambiguous)
        {
            PositionPx = position; AssignedCount = assigned; AmbiguousCount = ambiguous;
            Status = ambiguous > 0 ? FeatureRowSiteStatus.Ambiguous : assigned > 1 ? FeatureRowSiteStatus.Duplicate
                : assigned == 1 ? FeatureRowSiteStatus.Present : FeatureRowSiteStatus.Missing;
        }

        public double PositionPx { get; }
        public int AssignedCount { get; }
        public int AmbiguousCount { get; }
        public FeatureRowSiteStatus Status { get; }
    }

    /// <summary>Inclusive nominal site indices. An ambiguous or occupied site ends a missing run.</summary>
    public sealed class FeatureRowMissingRun
    {
        internal FeatureRowMissingRun(int first, int last) { FirstSite = first; LastSite = last; }
        public int FirstSite { get; }
        public int LastSite { get; }
        public int Count => LastSite - FirstSite + 1;
    }

    /// <summary>Orders image features, measures pitch and checks a reference layout using one common axis.</summary>
    public sealed class FeatureRowInspection
    {
        private FeatureRowInspection(List<FeatureRowObservation> observations, FeatureRowSite[] sites, List<FeatureRowMissingRun> runs)
        {
            Observations = observations.AsReadOnly(); Sites = Array.AsReadOnly(sites); MissingRuns = runs.AsReadOnly();
        }

        public IReadOnlyList<FeatureRowObservation> Observations { get; }
        public IReadOnlyList<FeatureRowSite> Sites { get; }
        public IReadOnlyList<FeatureRowMissingRun> MissingRuns { get; }

        /// <summary>Projects uniquely named centers onto a normalized axis, sorts by station then ordinal ID,
        /// and optionally compares in-row centers with strictly increasing nominal positions in pixels.</summary>
        /// <remarks>All geometry belongs to the caller's single source-image frame. Both tolerances are inclusive.
        /// Out-of-row observations retain their deviation but do not enter pitch or site counts. Overlapping
        /// nominal windows produce ambiguity for every eligible site; no nearest-site tie-break is applied.
        /// Omit nominal positions to measure only the observed ordering, offsets and pitches.</remarks>
        public static FeatureRowInspection Measure(IEnumerable<KeyValuePair<string, Point2d>> centers,
            Point2d origin, Point2d axisDirection, double rowHalfWidthPx,
            IReadOnlyList<double> nominalPositionsPx = null, double positionTolerancePx = 0,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (centers == null) throw new ArgumentNullException(nameof(centers));
            if (!Finite(origin.X) || !Finite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(origin));
            if (!Finite(rowHalfWidthPx) || rowHalfWidthPx < 0) throw new ArgumentOutOfRangeException(nameof(rowHalfWidthPx));
            if (!Finite(positionTolerancePx) || positionTolerancePx < 0) throw new ArgumentOutOfRangeException(nameof(positionTolerancePx));
            double scale = Math.Max(Math.Abs(axisDirection.X), Math.Abs(axisDirection.Y));
            if (!Finite(scale) || scale == 0) throw new ArgumentOutOfRangeException(nameof(axisDirection));
            double dx = axisDirection.X / scale, dy = axisDirection.Y / scale;
            double norm = Math.Sqrt(dx * dx + dy * dy);
            dx /= norm; dy /= norm;

            var nominal = new double[nominalPositionsPx?.Count ?? 0];
            for (int i = 0; i < nominal.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                nominal[i] = nominalPositionsPx[i];
                if (!Finite(nominal[i]) || (i > 0 && nominal[i] <= nominal[i - 1]))
                    throw new ArgumentException("Nominal stations must be finite and strictly increasing.", nameof(nominalPositionsPx));
            }

            var observations = new List<FeatureRowObservation>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var assigned = new int[nominal.Length];
            var ambiguousChanges = new int[nominal.Length + 1];
            foreach (var center in centers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(center.Key) || !ids.Add(center.Key))
                    throw new ArgumentException("Each feature must have a unique nonempty ID.", nameof(centers));
                double x = center.Value.X - origin.X, y = center.Value.Y - origin.Y;
                double along = x * dx + y * dy, across = -x * dy + y * dx;
                if (!Finite(along) || !Finite(across)) throw new ArgumentException("Feature projection must be finite.", nameof(centers));
                var obs = new FeatureRowObservation(center.Key, center.Value, along, across, Math.Abs(across) <= rowHalfWidthPx);
                observations.Add(obs);
                if (!obs.InRow || nominal.Length == 0) continue;
                int first = WindowBound(nominal, along, positionTolerancePx, false);
                int end = WindowBound(nominal, along, positionTolerancePx, true);
                if (first == end) continue;
                obs.FirstEligibleSite = first;
                obs.LastEligibleSite = end - 1;
                if (end == first + 1) assigned[first]++;
                else { ambiguousChanges[first]++; ambiguousChanges[end]--; }
            }

            cancellationToken.ThrowIfCancellationRequested();
            observations.Sort((a, b) =>
            {
                int comparison = a.StationPx.CompareTo(b.StationPx);
                return comparison == 0 ? StringComparer.Ordinal.Compare(a.Id, b.Id) : comparison;
            });
            FeatureRowObservation previous = null;
            foreach (var obs in observations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!obs.InRow) continue;
                if (previous != null)
                {
                    double pitch = obs.StationPx - previous.StationPx;
                    if (!Finite(pitch)) throw new ArgumentException("Observed pitch exceeds the finite pixel range.", nameof(centers));
                    obs.PreviousInRowId = previous.Id; obs.PitchFromPreviousPx = pitch;
                }
                previous = obs;
            }

            var sites = new FeatureRowSite[nominal.Length];
            var runs = new List<FeatureRowMissingRun>();
            int ambiguous = 0, runStart = -1;
            for (int i = 0; i < nominal.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ambiguous += ambiguousChanges[i];
                sites[i] = new FeatureRowSite(nominal[i], assigned[i], ambiguous);
                if (sites[i].Status == FeatureRowSiteStatus.Missing)
                {
                    if (runStart < 0) runStart = i;
                }
                else if (runStart >= 0)
                {
                    runs.Add(new FeatureRowMissingRun(runStart, i - 1));
                    runStart = -1;
                }
            }
            if (runStart >= 0) runs.Add(new FeatureRowMissingRun(runStart, nominal.Length - 1));
            cancellationToken.ThrowIfCancellationRequested();
            return new FeatureRowInspection(observations, sites, runs);
        }

        // Half-open range of sites whose distance from a station is <= tolerance.
        private static int WindowBound(double[] nominal, double station, double tolerance, bool upper)
        {
            int low = 0, high = nominal.Length;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                bool before = upper ? nominal[middle] - station <= tolerance : station - nominal[middle] > tolerance;
                if (before) low = middle + 1; else high = middle;
            }
            return low;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
