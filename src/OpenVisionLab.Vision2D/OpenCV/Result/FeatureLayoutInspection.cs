using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>One drawing site with all observation IDs that can occupy it in an optimal one-to-one assignment.</summary>
    public sealed class FeatureLayoutSite
    {
        internal FeatureLayoutSite(string id, Point2d drawing, Point2d? expected, FeatureRowSiteStatus status, string[] candidates,
            bool canBeMissing, Point2d? observed)
        {
            Id = id; DrawingPoint = drawing; ExpectedImagePoint = expected; Status = status;
            CandidateIds = Array.AsReadOnly(candidates); CanBeMissing = canBeMissing; ObservedPoint = observed;
            if (observed.HasValue && expected.HasValue)
                ImageErrorPx = new Point2d(observed.Value.X - expected.Value.X, observed.Value.Y - expected.Value.Y);
        }

        public string Id { get; }
        public Point2d DrawingPoint { get; }
        public Point2d? ExpectedImagePoint { get; }
        public FeatureRowSiteStatus Status { get; }
        public IReadOnlyList<string> CandidateIds { get; }
        public bool CanBeMissing { get; }
        public string ObservationId => Status == FeatureRowSiteStatus.Present ? CandidateIds[0] : null;
        public Point2d? ObservedPoint { get; }
        /// <summary>Measured minus predicted in current-image X/Y pixels. Missing or ambiguous identifiers produce no value.</summary>
        public Point2d? ImageErrorPx { get; }
    }

    public sealed class FeatureLayoutPitch
    {
        internal FeatureLayoutPitch(double? expected, double? measured)
        { NominalImagePx = expected; MeasuredPx = measured; }
        public double? NominalImagePx { get; }
        public double? MeasuredPx { get; }
        public double? ErrorPx => MeasuredPx - NominalImagePx;
    }

    /// <summary>Assigns named observations to a 2D drawing in an established fixture frame, or across supplied competing
    /// fixture hypotheses. All maximum-cardinality assignments inside the inclusive gates are considered.
    /// Distance inside a gate is not used as an identity tie-breaker.</summary>
    public sealed class FeatureLayoutInspection
    {
        private FeatureLayoutInspection(Dictionary<string, FeatureLayoutSite> sites, List<int> poses, List<string> unmatched, int count)
        {
            Sites = new System.Collections.ObjectModel.ReadOnlyDictionary<string, FeatureLayoutSite>(sites);
            BestPoseIndices = poses.AsReadOnly(); UnmatchedObservationIds = unmatched.AsReadOnly(); MatchedCount = count;
        }

        public IReadOnlyDictionary<string, FeatureLayoutSite> Sites { get; }
        public IReadOnlyList<int> BestPoseIndices { get; }
        public int MatchedCount { get; }
        /// <summary>Observations that have no feasible site in any retained maximum assignment.</summary>
        public IReadOnlyList<string> UnmatchedObservationIds { get; }

        public FeatureLayoutPitch MeasurePitch(string firstId, string secondId)
        {
            if (firstId == secondId) throw new ArgumentException("Specify distinct drawing IDs.", nameof(secondId));
            var a = Sites[firstId]; var b = Sites[secondId];
            double? Distance(Point2d? p, Point2d? q)
            {
                if (!p.HasValue || !q.HasValue) return null;
                double length = Norm(p.Value.X - q.Value.X, p.Value.Y - q.Value.Y);
                return Finite(length) ? (double?)length : null;
            }
            return new FeatureLayoutPitch(Distance(a.ExpectedImagePoint, b.ExpectedImagePoint), Distance(a.ObservedPoint, b.ObservedPoint));
        }

        /// <param name="drawing">Nominal IDs and points in drawing/reference pixels.</param>
        /// <param name="observed">Unique detection IDs and measured points in the current image.</param>
        /// <param name="gateRadiusPx">Maximum Euclidean position deviation in current-image pixels.</param>
        /// <param name="poseCandidates">Reference-to-image mappings; null uses the identity. Equal support retains every pose.
        /// Supply competing orientations if registration admits symmetry. This method does not infer missing pose hypotheses.</param>
        /// <param name="cancellationToken">Cancels gate construction and correspondence searches.</param>
        public static FeatureLayoutInspection Measure(IReadOnlyDictionary<string, Point2d> drawing,
            IReadOnlyDictionary<string, Point2d> observed, double gateRadiusPx,
            IReadOnlyList<MatchingCoordinateTransform> poseCandidates = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (drawing == null) throw new ArgumentNullException(nameof(drawing));
            if (observed == null) throw new ArgumentNullException(nameof(observed));
            if (drawing.Count == 0) throw new ArgumentException("At least one drawing site is required.", nameof(drawing));
            if (!(gateRadiusPx >= 0) || double.IsInfinity(gateRadiusPx)) throw new ArgumentOutOfRangeException(nameof(gateRadiusPx));
            if (poseCandidates != null && poseCandidates.Count == 0) throw new ArgumentException("Provide an explicit pose or use identity.", nameof(poseCandidates));
            cancellationToken.ThrowIfCancellationRequested();
            var sites = Sorted(drawing, nameof(drawing));
            var points = Sorted(observed, nameof(observed));
            int best = -1;
            var poses = new List<int>();
            var graphs = new List<Assignment>();
            int poseCount = poseCandidates?.Count ?? 1;
            for (int h = 0; h < poseCount; h++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MatchingCoordinateTransform pose = null;
                if (poseCandidates != null) pose = poseCandidates[h] ?? throw new ArgumentException("Null pose.", nameof(poseCandidates));
                var graph = new Assignment(sites, points, pose, gateRadiusPx, cancellationToken);
                if (graph.Count < best) continue;
                if (graph.Count > best) { best = graph.Count; poses.Clear(); graphs.Clear(); }
                poses.Add(h); graphs.Add(graph);
            }

            var result = new Dictionary<string, FeatureLayoutSite>(StringComparer.Ordinal);
            var retained = new bool[points.Length];
            for (int i = 0; i < sites.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidateIndices = new SortedSet<int>();
                bool missing = false;
                foreach (var graph in graphs)
                {
                    missing |= graph.CanSkip(i);
                    foreach (int j in graph.Edges[i])
                    {
                        if (!graph.CanPair(i, j)) continue;
                        candidateIndices.Add(j);
                        retained[j] = true;
                    }
                }
                FeatureRowSiteStatus status;
                if (candidateIndices.Count == 0) status = FeatureRowSiteStatus.Missing;
                else if (graphs.Count != 1 || missing) status = FeatureRowSiteStatus.Ambiguous;
                else if (candidateIndices.Count == 1) status = FeatureRowSiteStatus.Present;
                else status = candidateIndices.All(j => graphs[0].Degree[j] == 1) ? FeatureRowSiteStatus.Duplicate : FeatureRowSiteStatus.Ambiguous;
                Point2d? expected = graphs.Count == 1 ? (Point2d?)graphs[0].Expected[i] : null;
                Point2d? measured = status == FeatureRowSiteStatus.Present ? (Point2d?)points[candidateIndices.Min].Value : null;
                string[] ids = candidateIndices.Select(j => points[j].Key).ToArray();
                result.Add(sites[i].Key, new FeatureLayoutSite(sites[i].Key, sites[i].Value, expected, status, ids, missing, measured));
            }
            var unmatched = new List<string>();
            for (int j = 0; j < points.Length; j++) if (!retained[j]) unmatched.Add(points[j].Key);
            return new FeatureLayoutInspection(result, poses, unmatched, best);
        }

        private static KeyValuePair<string, Point2d>[] Sorted(IReadOnlyDictionary<string, Point2d> values, string name)
        {
            foreach (var pair in values)
                if (string.IsNullOrWhiteSpace(pair.Key) || !Finite(pair.Value.X) || !Finite(pair.Value.Y))
                    throw new ArgumentException("Layout points need nonempty IDs and finite coordinates.", name);
            return values.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        }

        private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);

        private static double Norm(double x, double y)
        {
            double s = Math.Max(Math.Abs(x), Math.Abs(y));
            if (s == 0 || double.IsInfinity(s)) return s;
            return s * Math.Sqrt((x / s) * (x / s) + (y / s) * (y / s));
        }

        private sealed class Assignment
        {
            internal readonly List<int>[] Edges;
            internal readonly int[] Degree;
            internal readonly Point2d[] Expected;
            internal readonly int Count;
            private readonly int[] assigned;
            private readonly int[] owner;
            private readonly CancellationToken token;

            internal Assignment(KeyValuePair<string, Point2d>[] sites, KeyValuePair<string, Point2d>[] points,
                MatchingCoordinateTransform pose, double gate, CancellationToken token)
            {
                this.token = token;
                Edges = new List<int>[sites.Length]; Expected = new Point2d[sites.Length]; Degree = new int[points.Length];
                assigned = Enumerable.Repeat(-1, sites.Length).ToArray(); owner = Enumerable.Repeat(-1, points.Length).ToArray();
                for (int i = 0; i < sites.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var expected = pose == null ? sites[i].Value : pose.TransformPoint(sites[i].Value);
                    if (!Finite(expected.X) || !Finite(expected.Y)) throw new ArgumentException("Mapped drawing point is nonfinite.", nameof(pose));
                    Expected[i] = expected; Edges[i] = new List<int>();
                    for (int j = 0; j < points.Length; j++)
                    {
                        if ((j & 1023) == 0) token.ThrowIfCancellationRequested();
                        double d = Norm(points[j].Value.X - expected.X, points[j].Value.Y - expected.Y);
                        if (d <= gate) { Edges[i].Add(j); Degree[j]++; }
                    }
                }
                for (int i = 0; i < assigned.Length; i++)
                {
                    if (Edges[i].Count == 0) continue;
                    // The common nonoverlapping fixture gate is assigned without constructing a search workspace.
                    int direct = Edges[i].FindIndex(j => owner[j] < 0);
                    if (direct >= 0) { int j = Edges[i][direct]; assigned[i] = j; owner[j] = i; Count++; }
                    else if (Augment(assigned, owner, i, -1, -1)) Count++;
                }
            }

            internal bool CanSkip(int i)
            {
                if (assigned[i] < 0) return true;
                if (Count == assigned.Length || Degree[assigned[i]] == 1) return false;
                var a = (int[])assigned.Clone(); var o = (int[])owner.Clone();
                o[a[i]] = -1; a[i] = -1;
                return Recover(a, o, i, -1);
            }

            internal bool CanPair(int i, int j)
            {
                if (assigned[i] == j || assigned[i] < 0 || owner[j] < 0) return true;
                var a = (int[])assigned.Clone(); var o = (int[])owner.Clone();
                o[a[i]] = -1; a[o[j]] = -1; a[i] = j; o[j] = i;
                return Recover(a, o, i, j);
            }

            // Forcing a site or edge can remove at most one match. Berge's criterion tests whether one
            // alternating path can recover the original cardinality, with the pinned vertices excluded.
            private bool Recover(int[] a, int[] o, int blockedSite, int blockedPoint)
            {
                for (int i = 0; i < a.Length; i++)
                    if (i != blockedSite && a[i] < 0 && Edges[i].Count > 0 && Augment(a, o, i, blockedSite, blockedPoint)) return true;
                return false;
            }

            private bool Augment(int[] a, int[] o, int start, int blockedSite, int blockedPoint)
            {
                var previous = Enumerable.Repeat(-1, o.Length).ToArray();
                var queue = new Queue<int>(); queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int u = queue.Dequeue();
                    foreach (int v in Edges[u])
                    {
                        if (v == blockedPoint || previous[v] >= 0 || a[u] == v) continue;
                        previous[v] = u;
                        if (o[v] >= 0) { if (o[v] != blockedSite) queue.Enqueue(o[v]); continue; }
                        int current = v;
                        while (current >= 0)
                        {
                            int site = previous[current], old = a[site];
                            a[site] = current; o[current] = site; current = old;
                        }
                        return true;
                    }
                }
                return false;
            }
        }
    }
}
