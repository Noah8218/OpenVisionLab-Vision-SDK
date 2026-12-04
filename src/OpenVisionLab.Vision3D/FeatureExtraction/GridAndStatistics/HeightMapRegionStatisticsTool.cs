using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public sealed class HeightGridRegion
    {
        public HeightGridRegion(
            int row,
            int column,
            int rowCount,
            int columnCount)
        {
            Row = row;
            Column = column;
            RowCount = rowCount;
            ColumnCount = columnCount;
        }

        public int Row { get; }
        public int Column { get; }
        public int RowCount { get; }
        public int ColumnCount { get; }
    }

    public sealed class HeightMapRegionStatisticsResult
    {
        internal HeightMapRegionStatisticsResult(
            bool success,
            string message,
            int totalCellCount,
            int finiteCellCount,
            double sum,
            double minimum,
            double maximum,
            double mean)
        {
            Success = success;
            Message = message ?? string.Empty;
            TotalCellCount = totalCellCount;
            FiniteCellCount = finiteCellCount;
            Sum = sum;
            Minimum = minimum;
            Maximum = maximum;
            Mean = mean;
        }

        public bool Success { get; }
        public string Message { get; }
        public int TotalCellCount { get; }
        public int FiniteCellCount { get; }
        public int MissingCellCount => TotalCellCount - FiniteCellCount;
        public bool HasFiniteSamples => FiniteCellCount > 0;
        public double Sum { get; }
        /// <summary>Mean of the finite cells. ExecuteForMean can return a finite mean when the sum overflows.</summary>
        public double Mean { get; }
        public double Minimum { get; }
        public double Maximum { get; }
        public double FiniteCoverageRatio => TotalCellCount == 0
            ? double.NaN
            : FiniteCellCount / (double)TotalCellCount;
    }

    /// <summary>
    /// Computes deterministic finite-value statistics for one row-major
    /// height-map region. Identity, unit, and acceptance remain caller policy.
    /// </summary>
    public sealed class HeightMapRegionStatisticsTool
    {
        public HeightMapRegionStatisticsResult Execute(
            int rowCount,
            int columnCount,
            IReadOnlyList<double> values,
            HeightGridRegion region,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return ExecuteCore(
                rowCount,
                columnCount,
                values,
                region,
                null,
                false,
                true,
                cancellationToken);
        }

        /// <summary>Computes region statistics for callers that require a finite mean even when the exact sum
        /// exceeds the range of a double. In that case Sum is signed infinity.</summary>
        public HeightMapRegionStatisticsResult ExecuteForMean(
            int rowCount, int columnCount, IReadOnlyList<double> values, HeightGridRegion region,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return ExecuteCore(rowCount, columnCount, values, region, null, false, false, cancellationToken);
        }

        /// <summary>
        /// Computes deterministic finite-value statistics for the foreground
        /// cells of an exact source-grid mask within one rectangular region.
        /// The mask must match the source-grid dimensions.
        /// </summary>
        public HeightMapRegionStatisticsResult ExecuteMasked(
            int rowCount,
            int columnCount,
            IReadOnlyList<double> values,
            HeightGridRegion region,
            HeightGridMask mask,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return ExecuteCore(
                rowCount,
                columnCount,
                values,
                region,
                mask,
                true,
                true,
                cancellationToken);
        }

        private static HeightMapRegionStatisticsResult ExecuteCore(
            int rowCount,
            int columnCount,
            IReadOnlyList<double> values,
            HeightGridRegion region,
            HeightGridMask mask,
            bool requireMask,
            bool requireFiniteSum,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Validate(rowCount, columnCount, values, region);
                if (requireMask && mask == null)
                {
                    throw new ArgumentNullException(nameof(mask));
                }

                if (mask != null)
                {
                    ValidateMask(rowCount, columnCount, mask);
                }

                int finiteCount = 0;
                int totalCellCount = 0;
                double sum = 0.0;
                double minimum = double.PositiveInfinity;
                double maximum = double.NegativeInfinity;
                for (int row = region.Row;
                     row < region.Row + region.RowCount;
                     row++)
                {
                    for (int column = region.Column;
                         column < region.Column + region.ColumnCount;
                         column++)
                    {
                        int index = checked(row * columnCount + column);
                        // Masked/missing cells and offset ROIs still need checkpoints.
                        cancellationToken.ThrowIfCancellationRequested();

                        if (mask != null && !mask.Foreground[index])
                        {
                            continue;
                        }

                        totalCellCount++;

                        double value = values[index];
                        if (!IsFinite(value))
                        {
                            continue;
                        }

                        finiteCount++;
                        sum += value;
                        if (value < minimum)
                        {
                            minimum = value;
                        }

                        if (value > maximum)
                        {
                            maximum = value;
                        }
                    }
                }

                double mean = finiteCount == 0 ? double.NaN : sum / finiteCount;
                if (!IsFinite(sum))
                {
                    // Only an overflowing region needs a second pass. Every finite binary64 sample is
                    // an integer multiple of 2^-1074, including subnormals and both signs.
                    BigInteger exact = SumInSubnormalUnits(columnCount, values, region, mask, cancellationToken);
                    sum = RoundToDouble(exact, 1);
                    if (requireFiniteSum && !IsFinite(sum))
                    {
                        throw new InvalidDataException(
                            "Height-map region statistics overflowed the finite numeric range.");
                    }
                    mean = RoundToDouble(exact, finiteCount);
                }
                cancellationToken.ThrowIfCancellationRequested();
                return new HeightMapRegionStatisticsResult(
                    true,
                    "Completed deterministic height-map region statistics.",
                    totalCellCount,
                    finiteCount,
                    sum,
                    finiteCount == 0 ? double.NaN : minimum,
                    finiteCount == 0 ? double.NaN : maximum,
                    mean);
            }
            catch (Exception exception) when (
                exception is ArgumentException
                || exception is InvalidDataException
                || exception is OverflowException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new HeightMapRegionStatisticsResult(
                    false,
                    exception.Message,
                    0,
                    0,
                    0.0,
                    double.NaN,
                    double.NaN,
                    double.NaN);
            }
        }

        private static BigInteger SumInSubnormalUnits(int columns, IReadOnlyList<double> values, HeightGridRegion region,
            HeightGridMask mask, CancellationToken token)
        {
            BigInteger total = BigInteger.Zero;
            for (int row = region.Row; row < region.Row + region.RowCount; row++)
            for (int column = region.Column; column < region.Column + region.ColumnCount; column++)
            {
                token.ThrowIfCancellationRequested();
                int index = row * columns + column;
                if (mask != null && !mask.Foreground[index]) continue;
                double value = values[index];
                if (!IsFinite(value) || value == 0) continue;
                long bits = BitConverter.DoubleToInt64Bits(value);
                int exponent = (int)((bits >> 52) & 0x7ff);
                long significand = bits & 0xfffffffffffffL;
                if (exponent != 0) significand |= 1L << 52;
                total += new BigInteger(bits < 0 ? -significand : significand) << Math.Max(0, exponent - 1);
            }
            return total;
        }

        private static double RoundToDouble(BigInteger subnormalUnits, int count)
        {
            if (subnormalUnits.IsZero) return 0;
            BigInteger magnitude = BigInteger.Abs(subnormalUnits);
            byte[] bytes = (magnitude / count).ToByteArray();
            int last = bytes.Length - 1;
            if (last > 0 && bytes[last] == 0) last--;
            int bitCount = last * 8;
            for (int top = bytes[last]; top != 0; top >>= 1) bitCount++;
            // Preserve 53 significand bits for normals, or one subnormal unit at the low end.
            int shift = Math.Max(0, bitCount - 53);
            BigInteger divisor = new BigInteger(count) << shift;
            BigInteger significant = BigInteger.DivRem(magnitude, divisor, out BigInteger remainder);
            int midpoint = (remainder << 1).CompareTo(divisor);
            if (midpoint > 0 || (midpoint == 0 && !significant.IsEven)) significant++;
            double rounded = (double)significant * Math.Pow(2, shift - 1074);
            return subnormalUnits.Sign < 0 ? -rounded : rounded;
        }

        internal static void ValidateMask(
            int rowCount,
            int columnCount,
            HeightGridMask mask)
        {
            if (mask == null)
            {
                throw new ArgumentNullException(nameof(mask));
            }

            if (mask.RowCount != rowCount
                || mask.ColumnCount != columnCount)
            {
                throw new InvalidDataException(
                    "Height-map mask dimensions must match the source grid.");
            }

            int expectedCount = checked(rowCount * columnCount);
            if (mask.Foreground == null
                || mask.Foreground.Count != expectedCount)
            {
                throw new InvalidDataException(
                    "Height-map mask values must match the source-grid dimensions.");
            }
        }

        internal static void Validate(
            int rowCount,
            int columnCount,
            IReadOnlyList<double> values,
            HeightGridRegion region)
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            if (region == null)
            {
                throw new ArgumentNullException(nameof(region));
            }

            if (rowCount < 1
                || columnCount < 1
                || values.Count != checked(rowCount * columnCount))
            {
                throw new InvalidDataException(
                    "Height-map dimensions and row-major value count must agree.");
            }

            if (region.Row < 0
                || region.Column < 0
                || region.RowCount < 1
                || region.ColumnCount < 1
                || region.Row > rowCount - region.RowCount
                || region.Column > columnCount - region.ColumnCount)
            {
                throw new InvalidDataException(
                    "Height-map region is outside the source grid.");
            }
        }

        internal static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
