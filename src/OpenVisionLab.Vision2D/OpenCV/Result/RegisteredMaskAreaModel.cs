using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Largest nonnegative foreground-area excess over a measured, registered window.</summary>
    public sealed class RegisteredMaskAreaResult
    {
        private readonly int width, height, size;
        private readonly int[] startsX, startsY;
        private readonly bool[] eligible;

        internal RegisteredMaskAreaResult(int width, int height, int size, int[] startsX, int[] startsY,
            bool[] eligible, int eligibleWindows, Rect? window, int? area, int? normalArea)
        {
            this.width = width;
            this.height = height;
            this.size = size;
            this.startsX = startsX;
            this.startsY = startsY;
            this.eligible = eligible;
            EligibleWindows = eligibleWindows;
            Window = window;
            Area = area;
            NormalArea = normalArea;
            Score = area.HasValue ? Math.Max(0, area.Value - normalArea.Value) : (int?)null;
        }

        public bool Measured => Window.HasValue;
        /// <summary>Winning square in source-image pixel coordinates. Ties select the first row-major window.</summary>
        public Rect? Window { get; }
        public int? Score { get; }
        /// <summary>Foreground pixel count in the winning window.</summary>
        public int? Area { get; }
        /// <summary>Nearest-rank normal foreground count taught for the winning window.</summary>
        public int? NormalArea { get; }
        public int EligibleWindows { get; }

        /// <summary>Returns a caller-owned Gray8 image, 255 on the union of all eligible windows and zero elsewhere.</summary>
        public Mat CreateSupportMask()
        {
            var output = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
            if (EligibleWindows == 0) return output;
            try
            {
                // Active rectangles contribute intervals to each scanline. Count overlaps so that
                // retiring one window cannot erase pixels still covered by another.
                var boundaries = new int[width + 1];
                var row = new byte[width];
                int open = 0, close = 0;
                for (int y = 0; y < height; y++)
                {
                    if (close < startsY.Length && startsY[close] + size == y)
                        UpdateIntervals(boundaries, close++, -1);
                    if (open < startsY.Length && startsY[open] == y)
                        UpdateIntervals(boundaries, open++, 1);
                    int coverage = 0;
                    for (int x = 0; x < width; x++)
                    {
                        coverage += boundaries[x];
                        row[x] = coverage > 0 ? (byte)255 : (byte)0;
                    }
                    Marshal.Copy(row, 0, output.Ptr(y), width);
                }
                return output;
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }

        private void UpdateIntervals(int[] boundaries, int windowRow, int change)
        {
            for (int x = 0; x < startsX.Length; x++)
            {
                if (!eligible[windowRow * startsX.Length + x]) continue;
                boundaries[startsX[x]] += change;
                boundaries[startsX[x] + size] -= change;
            }
        }
    }

    /// <summary>Teaches normal foreground area at fixed positions in caller-registered Gray8 masks.
    /// A window contributes only if every pixel in its validity mask is nonzero.</summary>
    public sealed class RegisteredMaskAreaModel
    {
        private readonly int[] startsX, startsY, normal;

        private RegisteredMaskAreaModel(int width, int height, int size, int step,
            int[] startsX, int[] startsY, int[] normal)
        {
            Width = width;
            Height = height;
            WindowSize = size;
            Step = step;
            this.startsX = startsX;
            this.startsY = startsY;
            this.normal = normal;
        }

        public int Width { get; }
        public int Height { get; }
        public int WindowSize { get; }
        public int Step { get; }

        /// <summary>Uses the nearest rank, ceil(quantile * valid observations), at each position.
        /// Starts follow the given step and include the final fitting start on each axis.</summary>
        public static RegisteredMaskAreaModel Teach(IReadOnlyList<Mat> registeredNormalMasks, IReadOnlyList<Mat> validMasks,
            int windowSize, int step, int minimumObservations, double quantile, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (registeredNormalMasks == null) throw new ArgumentNullException(nameof(registeredNormalMasks));
            if (validMasks == null) throw new ArgumentNullException(nameof(validMasks));
            if (minimumObservations < 1 || minimumObservations > registeredNormalMasks.Count)
                throw new ArgumentOutOfRangeException(nameof(minimumObservations));
            if (validMasks.Count != registeredNormalMasks.Count)
                throw new ArgumentException("Expected one validity mask per registered normal mask.", nameof(validMasks));
            if (!(quantile > 0 && quantile <= 1)) throw new ArgumentOutOfRangeException(nameof(quantile));
            AppearanceGray8.Check(registeredNormalMasks[0], nameof(registeredNormalMasks));
            int width = registeredNormalMasks[0].Cols, height = registeredNormalMasks[0].Rows;
            if (windowSize < 1 || windowSize > width || windowSize > height) throw new ArgumentOutOfRangeException(nameof(windowSize));
            if (step < 1 || step > windowSize) throw new ArgumentOutOfRangeException(nameof(step));

            // Both prefix counts are bounded by the checked size of the integral image.
            int pitch = checked(width + 1);
            int length = checked(pitch * (height + 1));
            int[] xs = Starts(width, windowSize, step), ys = Starts(height, windowSize, step);
            var samples = new List<int>[checked(xs.Length * ys.Length)];
            var foreground = new int[length];
            var absent = new int[length];
            for (int f = 0; f < registeredNormalMasks.Count; f++)
            {
                AppearanceGray8.SameSize(registeredNormalMasks[f], width, height, nameof(registeredNormalMasks));
                AppearanceGray8.SameSize(validMasks[f], width, height, nameof(validMasks));
                FillTables(registeredNormalMasks[f], validMasks[f], foreground, absent, cancellationToken);
                int index = 0;
                foreach (int y in ys)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (int x in xs)
                    {
                        if (Sum(absent, pitch, x, y, windowSize) == 0)
                        {
                            if (samples[index] == null) samples[index] = new List<int>();
                            samples[index].Add(Sum(foreground, pitch, x, y, windowSize));
                        }
                        index++;
                    }
                }
            }
            var normal = new int[samples.Length];
            for (int i = 0; i < normal.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var observed = samples[i];
                if (observed == null || observed.Count < minimumObservations) { normal[i] = -1; continue; }
                observed.Sort();
                normal[i] = observed[(int)Math.Ceiling(quantile * observed.Count) - 1];
            }
            return new RegisteredMaskAreaModel(width, height, windowSize, step, xs, ys, normal);
        }

        /// <summary>Measures nonzero foreground pixels in complete windows and subtracts the corresponding normal count.
        /// Returns no window or score when no position has both teaching and input support.</summary>
        public RegisteredMaskAreaResult Measure(Mat positiveMask, Mat validMask, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppearanceGray8.SameSize(positiveMask, Width, Height, nameof(positiveMask));
            AppearanceGray8.SameSize(validMask, Width, Height, nameof(validMask));
            int pitch = Width + 1;
            int length = checked(pitch * (Height + 1));
            var foreground = new int[length];
            var absent = new int[length];
            FillTables(positiveMask, validMask, foreground, absent, cancellationToken);

            var eligible = new bool[normal.Length];
            int index = 0, bestScore = -1, validCount = 0;
            int? bestArea = null, bestNormal = null;
            Rect? best = null;
            foreach (int y in startsY)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (int x in startsX)
                {
                    int i = index++;
                    if (normal[i] < 0 || Sum(absent, pitch, x, y, WindowSize) != 0) continue;
                    eligible[i] = true;
                    validCount++;
                    int area = Sum(foreground, pitch, x, y, WindowSize);
                    int score = Math.Max(0, area - normal[i]);
                    if (score <= bestScore) continue;
                    bestScore = score;
                    best = new Rect(x, y, WindowSize, WindowSize);
                    bestArea = area;
                    bestNormal = normal[i];
                }
            }
            return new RegisteredMaskAreaResult(Width, Height, WindowSize, startsX, startsY, eligible, validCount, best, bestArea, bestNormal);
        }

        private static int[] Starts(int length, int size, int step)
        {
            int last = length - size;
            int intervals = last / step;
            var starts = new int[intervals + 1 + (last % step == 0 ? 0 : 1)];
            for (int i = 0; i < starts.Length - 1; i++) starts[i] = i * step;
            starts[starts.Length - 1] = last;
            return starts;
        }

        private static int Sum(int[] table, int pitch, int x, int y, int side)
        {
            int top = y * pitch + x, bottom = (y + side) * pitch + x;
            return (table[bottom + side] - table[bottom]) - (table[top + side] - table[top]);
        }

        private static void FillTables(Mat mask, Mat valid, int[] foreground, int[] absent, CancellationToken token)
        {
            int width = mask.Cols, height = mask.Rows, pitch = width + 1;
            var row = new byte[width];
            var support = new byte[width];
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.Copy(mask.Ptr(y), row, 0, width);
                Marshal.Copy(valid.Ptr(y), support, 0, width);
                int fg = 0, missing = 0;
                for (int x = 0; x < width; x++)
                {
                    if (support[x] == 0) missing++;
                    else if (row[x] != 0) fg++;
                    int i = (y + 1) * pitch + x + 1;
                    foreground[i] = foreground[i - pitch] + fg;
                    absent[i] = absent[i - pitch] + missing;
                }
            }
            GC.KeepAlive(mask);
            GC.KeepAlive(valid);
        }
    }
}
