using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    public enum GridAxisStatus { Located, InsufficientSupport, Ambiguous }

    /// <summary>Integer pitch/phase for an axis in a rectified binary grid. Phase names the first nonnegative grid-line center.</summary>
    public sealed class GridAxisEvidence
    {
        internal GridAxisEvidence(GridAxisStatus status, int? pitch, int? phase, int peaks)
        { Status = status; PitchPx = pitch; PhasePx = phase; ObservedLines = peaks; }
        public GridAxisStatus Status { get; }
        public int? PitchPx { get; }
        public int? PhasePx { get; }
        public int ObservedLines { get; }
    }

    public sealed class PeriodicGridCell
    {
        internal PeriodicGridCell(int column, int row, Rect bounds, double top, double bottom, double left, double right, double minimum)
        {
            Column = column; Row = row; Bounds = bounds; TopSupport = top; BottomSupport = bottom; LeftSupport = left; RightSupport = right;
            HasMissingEdge = Math.Min(Math.Min(top, bottom), Math.Min(left, right)) < minimum;
        }
        public int Column { get; }
        public int Row { get; }
        /// <summary>Left/top are line center coordinates; Width/Height are pitches to the opposite lines.</summary>
        public Rect Bounds { get; }
        public double TopSupport { get; }
        public double BottomSupport { get; }
        public double LeftSupport { get; }
        public double RightSupport { get; }
        public bool HasMissingEdge { get; }
    }

    /// <summary>Estimates axis-aligned integer lattice pitch and phase, then scores four line segments per complete cell.
    /// The caller registers the frame and supplies a binary foreground mask of line material.</summary>
    public sealed class PeriodicGridInspection
    {
        private PeriodicGridInspection(GridAxisEvidence x, GridAxisEvidence y, List<PeriodicGridCell> cells)
        { X = x; Y = y; Cells = cells.AsReadOnly(); }
        public GridAxisEvidence X { get; }
        public GridAxisEvidence Y { get; }
        public IReadOnlyList<PeriodicGridCell> Cells { get; }

        /// <summary>Fits each integer pitch in the supplied range to peaks in its projection. Independent ranges
        /// constrain the intended pitch family. Harmonics tied on observed lines and center residual give Ambiguous.
        /// A line segment's support excludes intersections and permits the configured normal offset on each side.</summary>
        public static PeriodicGridInspection Measure(Mat lineMask, int minPitchX, int maxPitchX, int minPitchY, int maxPitchY,
            double projectionFraction, int minimumObservedLines, int centerTolerancePx, int edgeHalfWidthPx,
            double minimumEdgeSupport, CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(lineMask, nameof(lineMask));
            if (minPitchX < 3 || maxPitchX < minPitchX) throw new ArgumentOutOfRangeException(nameof(minPitchX));
            if (minPitchY < 3 || maxPitchY < minPitchY) throw new ArgumentOutOfRangeException(nameof(minPitchY));
            if (!(projectionFraction > 0 && projectionFraction <= 1)) throw new ArgumentOutOfRangeException(nameof(projectionFraction));
            if (minimumObservedLines < 3) throw new ArgumentOutOfRangeException(nameof(minimumObservedLines));
            if (centerTolerancePx < 0 || 2L * centerTolerancePx + 1 >= Math.Min(minPitchX, minPitchY)) throw new ArgumentOutOfRangeException(nameof(centerTolerancePx));
            if (edgeHalfWidthPx < 0 || 2L * edgeHalfWidthPx + 2 > Math.Min(minPitchX, minPitchY)) throw new ArgumentOutOfRangeException(nameof(edgeHalfWidthPx));
            if (!(minimumEdgeSupport > 0 && minimumEdgeSupport <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumEdgeSupport));
            int w = lineMask.Cols, h = lineMask.Rows;
            byte[] mask = AppearanceGray8.Snapshot(lineMask, cancellationToken);
            var cols = new int[w]; var rows = new int[h];
            for (int y = 0; y < h; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < w; x++) if (mask[y * w + x] != 0) { cols[x]++; rows[y]++; }
            }
            GridAxisEvidence Fit(int[] projection, int extent, int minPitch, int maxPitch)
            {
                var peaks = new List<double>();
                for (int i = 0; i < projection.Length;)
                {
                    if (projection[i] < extent * projectionFraction) { i++; continue; }
                    long count = 0; double sum = 0;
                    while (i < projection.Length && projection[i] >= extent * projectionFraction)
                    { sum += i * (double)projection[i]; count += projection[i]; i++; }
                    peaks.Add(sum / count);
                }
                int best = 0, chosenPitch = 0, chosenPhase = 0;
                if (peaks.Count < minimumObservedLines) return new GridAxisEvidence(GridAxisStatus.InsufficientSupport, null, null, peaks.Count);
                double minError = double.PositiveInfinity;
                bool tied = false;
                int limit = Math.Min(maxPitch, (projection.Length - 1) / (minimumObservedLines - 1) + 1);
                for (int period = minPitch; period <= limit; period++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int phase = 0; phase < period; phase++)
                    {
                        if ((phase & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                        int hits = 0, previous = int.MinValue; double error = 0, previousError = 0;
                        foreach (double peak in peaks)
                        {
                            int site = (int)Math.Round((peak - phase) / period);
                            double d = peak - (phase + site * (double)period);
                            if (Math.Abs(d) > centerTolerancePx + .5) continue;
                            double squared = d * d;
                            if (previous == site)
                            {
                                if (squared < previousError) { error += squared - previousError; previousError = squared; }
                            }
                            else { hits++; error += squared; previous = site; previousError = squared; }
                        }
                        if (hits < minimumObservedLines) continue;
                        if (hits > best || (hits == best && error < minError))
                        { best = hits; minError = error; chosenPitch = period; chosenPhase = phase; tied = false; }
                        else if (hits == best && error == minError) tied = true;
                    }
                }
                if (best == 0) return new GridAxisEvidence(GridAxisStatus.InsufficientSupport, null, null, peaks.Count);
                if (tied) return new GridAxisEvidence(GridAxisStatus.Ambiguous, null, null, peaks.Count);
                return new GridAxisEvidence(GridAxisStatus.Located, chosenPitch, chosenPhase, peaks.Count);
            }
            GridAxisEvidence xx = Fit(cols, h, minPitchX, maxPitchX), yy = Fit(rows, w, minPitchY, maxPitchY);
            var cells = new List<PeriodicGridCell>();
            if (xx.Status == GridAxisStatus.Located && yy.Status == GridAxisStatus.Located)
            {
                int px = xx.PitchPx.Value, py = yy.PitchPx.Value;
                double Support(int x0, int y0, int span, bool horizontal)
                {
                    int supported = 0, tested = span - 2 * edgeHalfWidthPx - 1;
                    for (int s = edgeHalfWidthPx + 1; s < span - edgeHalfWidthPx; s++)
                    {
                        bool present = false;
                        for (int off = -edgeHalfWidthPx; off <= edgeHalfWidthPx && !present; off++)
                        {
                            int x = x0 + (horizontal ? s : off), y = y0 + (horizontal ? off : s);
                            if (x >= 0 && x < w && y >= 0 && y < h && mask[y * w + x] != 0) present = true;
                        }
                        if (present) supported++;
                    }
                    return supported / (double)tested;
                }
                int row = 0;
                for (int y = yy.PhasePx.Value; y < h - py; y += py, row++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int col = 0;
                    for (int x = xx.PhasePx.Value; x < w - px; x += px, col++)
                        cells.Add(new PeriodicGridCell(col, row, new Rect(x, y, px, py),
                            Support(x, y, px, true), Support(x, y + py, px, true), Support(x, y, py, false), Support(x + px, y, py, false), minimumEdgeSupport));
                }
            }
            return new PeriodicGridInspection(xx, yy, cells);
        }
    }
}
