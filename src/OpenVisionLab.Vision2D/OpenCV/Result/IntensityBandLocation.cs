using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    public enum IntensityBandStatus
    {
        Located, NoBand, InsufficientContrast, WidthOutOfRange, BoundaryClipped, Ambiguous, MissingSample
    }

    /// <summary>Two interpolated level crossings in the directed profile's pixel coordinates.</summary>
    public sealed class IntensityBandCandidate
    {
        internal IntensityBandCandidate(double first, double second, double contrast)
        {
            FirstPx = first;
            SecondPx = second;
            MinimumSideContrast = contrast;
        }

        public double FirstPx { get; }
        public double SecondPx { get; }
        public double CenterPx => (FirstPx + SecondPx) * 0.5;
        public double WidthPx => SecondPx - FirstPx;
        public double MinimumSideContrast { get; }
    }

    /// <summary>Locates a complete bright or dark interval on a uniformly sampled Gray8 intensity profile.
    /// Coordinates start at the center of sample zero, with one pixel between successive samples.
    /// This is a one-dimensional locator. It supplies no material pose along the band.</summary>
    public sealed class IntensityBandLocation
    {
        private IntensityBandLocation(IntensityBandStatus status, List<IntensityBandCandidate> candidates, int clipped)
        {
            Status = status;
            Candidates = candidates.AsReadOnly();
            ClippedCount = clipped;
        }

        public IntensityBandStatus Status { get; }
        public IReadOnlyList<IntensityBandCandidate> Candidates { get; }
        public int ClippedCount { get; }
        public IntensityBandCandidate Selected => Status == IntensityBandStatus.Located ? Candidates[0] : null;

        /// <summary>Evaluates consecutive samples strictly on the selected side of level.
        /// Contrast is the weaker difference between the interior extremum and the extremum of each
        /// immediately adjacent background interval. Both crossings and both bounds are inclusive
        /// for the width test. A potentially admissible clipped interval prevents unique selection.
        /// NaN indicates unknown support anywhere in the search corridor.</summary>
        public static IntensityBandLocation Locate(IReadOnlyList<double> profile, bool brightBand, double level,
            double minimumContrast, double minimumWidthPx, double maximumWidthPx, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (profile.Count < 3) throw new ArgumentException("At least three samples are required.", nameof(profile));
            if (!(level > 0 && level < 255)) throw new ArgumentOutOfRangeException(nameof(level));
            if (!(minimumContrast > 0 && minimumContrast <= 255)) throw new ArgumentOutOfRangeException(nameof(minimumContrast));
            if (!(minimumWidthPx > 0 && minimumWidthPx <= maximumWidthPx) || double.IsInfinity(maximumWidthPx))
                throw new ArgumentException("Expected finite ordered positive width limits.");
            var candidates = new List<IntensityBandCandidate>();
            int clipped = 0;
            IntensityBandLocation Result(IntensityBandStatus status) => new IntensityBandLocation(status, candidates, clipped);
            double min = 255, max = 0;
            double Signed(int i) => brightBand ? profile[i] - level : level - profile[i];
            void Check(int i) { if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested(); }
            for (int i = 0; i < profile.Count; i++)
            {
                Check(i);
                double value = profile[i];
                if (double.IsNaN(value)) return Result(IntensityBandStatus.MissingSample);
                if (value < 0 || value > 255) throw new ArgumentException("Intensity must be in [0,255] or NaN.", nameof(profile));
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
            if (max - min < minimumContrast) return Result(IntensityBandStatus.InsufficientContrast);
            bool lowContrast = false, wrongWidth = false;
            int index = 0;
            double previousBackground = 0;
            while (index < profile.Count)
            {
                Check(index);
                if (Signed(index) <= 0)
                {
                    previousBackground = Math.Min(previousBackground, Signed(index++));
                    continue;
                }
                int start = index;
                double peak = 0;
                while (index < profile.Count && Signed(index) > 0)
                {
                    Check(index);
                    peak = Math.Max(peak, Signed(index++));
                }
                int end = index - 1;
                double nextBackground = 0;
                while (index < profile.Count && Signed(index) <= 0)
                {
                    Check(index);
                    nextBackground = Math.Min(nextBackground, Signed(index++));
                }
                if (start == 0 || end == profile.Count - 1)
                {
                    if (end - start < maximumWidthPx) clipped++;
                }
                else
                {
                    double first = start - Signed(start) / (Signed(start) - Signed(start - 1));
                    double second = end + Signed(end) / (Signed(end) - Signed(end + 1));
                    double contrast = peak - Math.Max(previousBackground, nextBackground);
                    if (contrast < minimumContrast) lowContrast = true;
                    else if (second - first < minimumWidthPx || second - first > maximumWidthPx) wrongWidth = true;
                    else candidates.Add(new IntensityBandCandidate(first, second, contrast));
                }
                previousBackground = nextBackground;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (candidates.Count > 1) return Result(IntensityBandStatus.Ambiguous);
            if (clipped > 0) return Result(IntensityBandStatus.BoundaryClipped);
            if (candidates.Count == 1) return Result(IntensityBandStatus.Located);
            if (wrongWidth) return Result(IntensityBandStatus.WidthOutOfRange);
            return Result(lowContrast ? IntensityBandStatus.InsufficientContrast : IntensityBandStatus.NoBand);
        }
    }
}
