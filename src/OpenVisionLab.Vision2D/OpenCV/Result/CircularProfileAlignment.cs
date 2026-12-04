using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Full-turn registration of two uniformly sampled Gray8 intensity profiles (fractional means allowed).</summary>
    public sealed class CircularProfileAlignment
    {
        private CircularProfileAlignment(string reason, double? angle = null, double? score = null,
            double? otherScore = null, double? otherAngle = null)
        {
            Reason = reason;
            AngleDegrees = angle;
            Correlation = score;
            AlternativeCorrelation = otherScore;
            AlternativeAngleDegrees = otherAngle;
        }

        public string Reason { get; }
        /// <summary>Reference to observation, positive towards increasing sample indices, in [-180,180). Null on rejection.</summary>
        public double? AngleDegrees { get; }
        public double? Correlation { get; }
        /// <summary>Strongest distinct circular local maximum, or null when none exists.</summary>
        public double? AlternativeCorrelation { get; }
        public double? AlternativeAngleDegrees { get; }

        /// <summary>Tests every circular shift using zero-mean normalized correlation. Supply 3..4096 samples
        /// in [0,255] per profile, with no duplicate endpoint. Angle resolution is 360/count degrees.</summary>
        /// <remarks>minimumCorrelation is in [-1,1] and minimumPeakMargin in [0,2]. A tied distinct peak is ambiguous
        /// even at zero margin. A connected equal-score plateau is one peak, with the first bin in ascending
        /// circular order representing it. Neighboring dot products within 4 * count * binary64 machine epsilon
        /// are indistinguishable. A plateau wider than two bins cannot establish a unique bin.</remarks>
        public static CircularProfileAlignment Measure(IReadOnlyList<double> reference, IReadOnlyList<double> observed,
            double minimumCorrelation, double minimumPeakMargin, CancellationToken cancellationToken = default)
        {
            int count = ValidatePair(reference, observed);
            if (!(minimumCorrelation >= -1 && minimumCorrelation <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumCorrelation));
            if (!(minimumPeakMargin >= 0 && minimumPeakMargin <= 2)) throw new ArgumentOutOfRangeException(nameof(minimumPeakMargin));
            double[] scores = ScoreShifts(reference, observed, cancellationToken, out _, out _, out _, out _);
            if (scores == null) return new CircularProfileAlignment("FlatProfile");

            // Dot products of two unit vectors have sum of absolute products at most one.
            // A cyclic permutation changes the summation order even for equal mathematical scores.
            double roundoff = 4 * count * 2.2204460492503131e-16;
            int best = -1, other = -1, width = 0;
            for (int i = 0; i < count; i++)
            {
                if (scores[i] - scores[(i + count - 1) % count] <= roundoff) continue;
                int length = 1;
                while (Math.Abs(scores[(i + length) % count] - scores[(i + length - 1) % count]) <= roundoff) length++;
                if (scores[(i + length) % count] > scores[(i + length - 1) % count]) continue;
                if (best < 0 || scores[i] > scores[best])
                {
                    other = best;
                    best = i;
                    width = length;
                }
                else if (other < 0 || scores[i] > scores[other]) other = i;
            }
            if (best < 0)
            {
                double maximum = scores[0];
                for (int i = 1; i < count; i++) maximum = Math.Max(maximum, scores[i]);
                return new CircularProfileAlignment("NoPeak", score: maximum);
            }
            double? alternate = other < 0 ? (double?)null : scores[other];
            string reason = "Matched";
            if (scores[best] < minimumCorrelation) reason = "LowCorrelation";
            else if (width > 2 || (alternate.HasValue && (scores[best] - alternate.Value <= Math.Max(1e-12, roundoff)
                || scores[best] - alternate.Value < minimumPeakMargin))) reason = "AmbiguousPeak";
            return new CircularProfileAlignment(reason, reason == "Matched" ? Degrees(best, count) : (double?)null,
                scores[best], alternate, other < 0 ? (double?)null : Degrees(other, count));
        }

        private static double Degrees(int index, int count)
        {
            return (index * 2 >= count ? index - count : index) * 360.0 / count;
        }

        internal static int ValidatePair(IReadOnlyList<double> reference, IReadOnlyList<double> observed)
        {
            if (reference == null) throw new ArgumentNullException(nameof(reference));
            if (observed == null) throw new ArgumentNullException(nameof(observed));
            int count = reference.Count;
            if (count < 3 || count > 4096 || count != observed.Count) throw new ArgumentException("Profiles must have equal lengths between 3 and 4096.");
            return count;
        }

        internal static double[] ScoreShifts(IReadOnlyList<double> reference,IReadOnlyList<double> observed,CancellationToken token,
            out double referenceSd,out double observedSd,out double referenceRange,out double observedRange)
        {
            token.ThrowIfCancellationRequested();
            double[] a=Normalize(reference,out referenceSd,out referenceRange);
            double[] b=Normalize(observed,out observedSd,out observedRange);
            if (a==null || b==null) return null;
            var scores=new double[a.Length];
            for (int shift=0; shift<scores.Length; shift++)
            {
                token.ThrowIfCancellationRequested();
                double dot=0;
                for (int i=0;i<scores.Length;i++) dot+=a[i]*b[(i+shift)%scores.Length];
                scores[shift]=Math.Max(-1,Math.Min(1,dot));
            }
            return scores;
        }

        internal static double[] Normalize(IReadOnlyList<double> profile) => Normalize(profile,out _,out _);

        private static double[] Normalize(IReadOnlyList<double> profile,out double sd,out double range)
        {
            double[] data = new double[profile.Count];
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int i = 0; i < data.Length; i++)
            {
                double v = profile[i];
                if (!(v >= 0 && v <= 255)) throw new ArgumentOutOfRangeException(nameof(profile), "Expected finite Gray8 intensities.");
                data[i] = v;
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }
            range=max-min;
            sd=0;
            if (min == max) return null;
            double mean = 0;
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (data[i] - min) / (max - min);
                mean += data[i];
            }
            mean /= data.Length;
            double squares = 0;
            for (int i = 0; i < data.Length; i++)
            {
                data[i] -= mean;
                squares += data[i] * data[i];
            }
            double norm = Math.Sqrt(squares);
            sd=range*(norm/Math.Sqrt(data.Length));
            for (int i = 0; i < data.Length; i++) data[i] /= norm;
            return data;
        }
    }
}
