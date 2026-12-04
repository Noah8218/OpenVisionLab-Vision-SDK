using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    public enum CaliperEdgePairStatus
    {
        NoSupportedPair,
        Ambiguous,
        Measured
    }

    /// <summary>One explained pair of observed line boundaries, or an explicit absence or ambiguity.</summary>
    public sealed class CaliperEdgePairSelection
    {
        private CaliperEdgePairSelection(CaliperEdgePairStatus status, CaliperSectionWidth measurement = null,
            int? firstCandidateIndex = null, int? secondCandidateIndex = null)
        {
            Status = status;
            Measurement = measurement;
            FirstCandidateIndex = firstCandidateIndex;
            SecondCandidateIndex = secondCandidateIndex;
        }

        public CaliperEdgePairStatus Status { get; }
        /// <summary>The selected width and intersections, or null when the section is unmeasured.</summary>
        public CaliperSectionWidth Measurement { get; }
        /// <summary>Index of the selected first boundary in the supplied first collection.</summary>
        public int? FirstCandidateIndex { get; }
        /// <summary>Index of the selected second boundary in the supplied second collection.</summary>
        public int? SecondCandidateIndex { get; }

        /// <summary>Selects a measured pair that directly explains every other supported pair in the same pixel frame.</summary>
        /// <remarks>Each explanation preserves all smaller-fit retained station IDs and source points on both edges.
        /// The shared points bracket the directed section locally and the corresponding endpoints agree within the inclusive limit.
        /// The caller owns frame identity beyond checked dimensions. Width magnitude does not affect selection.</remarks>
        public static CaliperEdgePairSelection Select(IReadOnlyList<CaliperMeasurementEvidence> first,
            IReadOnlyList<CaliperMeasurementEvidence> second, Point2d sectionCenter, Point2d sectionDirection,
            double maximumParallelAngleDegrees, double maximumSupportDistancePx, double equivalentIntersectionPx,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));
            if (!Finite(sectionCenter.X) || !Finite(sectionCenter.Y)) throw new ArgumentOutOfRangeException(nameof(sectionCenter));
            if (!Finite(sectionDirection.X) || !Finite(sectionDirection.Y) || sectionDirection.X == 0 && sectionDirection.Y == 0)
                throw new ArgumentOutOfRangeException(nameof(sectionDirection));
            if (!Finite(maximumParallelAngleDegrees) || maximumParallelAngleDegrees < 0 || maximumParallelAngleDegrees > 90)
                throw new ArgumentOutOfRangeException(nameof(maximumParallelAngleDegrees));
            if (!Finite(maximumSupportDistancePx) || maximumSupportDistancePx < 0)
                throw new ArgumentOutOfRangeException(nameof(maximumSupportDistancePx));
            if (!Finite(equivalentIntersectionPx) || equivalentIntersectionPx < 0)
                throw new ArgumentOutOfRangeException(nameof(equivalentIntersectionPx));

            Size? frame = null;
            foreach (var candidate in first.Concat(second))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (candidate == null || frame.HasValue && !frame.Value.Equals(candidate.InputImageSize))
                    throw new ArgumentException("Supply non-null candidates in one input-image frame.");
                frame = candidate.InputImageSize;
            }

            var pairs = new List<(int First, int Second, CaliperSectionWidth Width)>();
            for (int a = 0; a < first.Count; a++)
            for (int b = 0; b < second.Count; b++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var width = CaliperSectionWidth.Measure(first[a], second[b], sectionCenter, sectionDirection,
                    maximumParallelAngleDegrees, maximumSupportDistancePx);
                if (width.IsMeasured && !pairs.Any(other => SameObservations(first[other.First], first[a]) &&
                        SameObservations(second[other.Second], second[b])))
                    pairs.Add((a, b, width));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (pairs.Count == 0) return new CaliperEdgePairSelection(CaliperEdgePairStatus.NoSupportedPair);

            double scale = Math.Max(Math.Abs(sectionDirection.X), Math.Abs(sectionDirection.Y));
            double dx = sectionDirection.X / scale, dy = sectionDirection.Y / scale;
            double norm = Math.Sqrt(dx * dx + dy * dy);
            var normal = new Point2d(-dy / norm, dx / norm);
            foreach (var candidate in pairs)
            {
                bool explainsEveryPair = true;
                foreach (var other in pairs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (candidate.First == other.First && candidate.Second == other.Second) continue;
                    if (candidate.Width.FirstIntersection.Value.DistanceTo(other.Width.FirstIntersection.Value) > equivalentIntersectionPx ||
                        candidate.Width.SecondIntersection.Value.DistanceTo(other.Width.SecondIntersection.Value) > equivalentIntersectionPx ||
                        !ContainsAndBrackets(first[candidate.First], first[other.First], sectionCenter, normal, maximumSupportDistancePx) ||
                        !ContainsAndBrackets(second[candidate.Second], second[other.Second], sectionCenter, normal, maximumSupportDistancePx))
                    {
                        explainsEveryPair = false;
                        break;
                    }
                }
                // Two distinct pairs cannot both contain all of each other's exact observations.
                cancellationToken.ThrowIfCancellationRequested();
                if (explainsEveryPair)
                    return new CaliperEdgePairSelection(CaliperEdgePairStatus.Measured, candidate.Width, candidate.First, candidate.Second);
            }
            return new CaliperEdgePairSelection(CaliperEdgePairStatus.Ambiguous);
        }

        private static bool SameObservations(CaliperMeasurementEvidence a, CaliperMeasurementEvidence b) =>
            ReferenceEquals(a, b) || (a.UsedPointIds.SequenceEqual(b.UsedPointIds) && a.UsedPointIds.All(id => SameObservation(a, b, id)));

        private static bool ContainsAndBrackets(CaliperMeasurementEvidence large, CaliperMeasurementEvidence small,
            Point2d center, Point2d normal, double limit)
        {
            if (large.UsedPointIds.Count < small.UsedPointIds.Count) return false;
            var retained = new HashSet<int>(large.UsedPointIds);
            bool before = false, after = false;
            foreach (int id in small.UsedPointIds)
            {
                if (!retained.Contains(id) || !SameObservation(large, small, id)) return false;
                var sample = small.Stations[id].EdgePoint.Value;
                double distance = (sample.X - center.X) * normal.X + (sample.Y - center.Y) * normal.Y;
                before |= distance < 0 && distance >= -limit;
                after |= distance > 0 && distance <= limit;
            }
            return before && after;
        }

        private static bool SameObservation(CaliperMeasurementEvidence a, CaliperMeasurementEvidence b, int id) =>
            a.Stations[id].EdgePoint is Point2d first && b.Stations[id].EdgePoint is Point2d second &&
            first.X == second.X && first.Y == second.Y;

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
