using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Local shape disagreement at a supplied circular shift. Each possible window start is evaluated, including the wraparound.</summary>
    public sealed class CircularProfileResidual
    {
        private CircularProfileResidual(int joint, int windows, double? overall, double? maximum, int? start, double?[] rms)
        {
            JointSampleCount = joint;
            FullyObservedWindowCount = windows;
            OverallRms = overall;
            MaximumWindowRms = maximum;
            MaximumWindowStart = start;
            WindowRms = Array.AsReadOnly(rms);
        }

        public int JointSampleCount { get; }
        public int FullyObservedWindowCount { get; }
        public double? OverallRms { get; }
        public double? MaximumWindowRms { get; }
        public int? MaximumWindowStart { get; }
        /// <summary>One RMS per reference bin. Missing pairs never bridge a window. Flat or absent profiles have no RMS.</summary>
        public IReadOnlyList<double?> WindowRms { get; }

        /// <summary>Pairs reference[i] with observed[(i+shiftBins) mod count]. Normalize each profile over
        /// jointly observed samples to zero mean and unit population standard deviation. NaN marks a missing
        /// sample; finite intensities must be in [0,255]. The returned values do not establish an angle or an acceptance threshold.</summary>
        public static CircularProfileResidual Evaluate(IReadOnlyList<double> reference, IReadOnlyList<double> observed,
            int shiftBins, int windowSamples, CancellationToken cancellationToken = default)
        {
            if (reference == null) throw new ArgumentNullException(nameof(reference));
            if (observed == null) throw new ArgumentNullException(nameof(observed));
            int n = reference.Count;
            if (n < 3 || n > 4096 || observed.Count != n) throw new ArgumentException("Expected 3..4096 equally spaced samples per profile.");
            if (windowSamples < 1 || windowSamples > n) throw new ArgumentOutOfRangeException(nameof(windowSamples));
            cancellationToken.ThrowIfCancellationRequested();
            int shift = shiftBins % n;
            if (shift < 0) shift += n;
            var a = new List<double>(n);
            var b = new List<double>(n);
            var indices = new List<int>(n);
            var valid = new bool[n];
            for (int i = 0; i < n; i++)
            {
                double x = reference[i], y = observed[(i + shift) % n];
                if (x < 0 || x > 255) throw new ArgumentOutOfRangeException(nameof(reference), "Expected Gray8 intensities or NaN.");
                if (y < 0 || y > 255) throw new ArgumentOutOfRangeException(nameof(observed), "Expected Gray8 intensities or NaN.");
                if (double.IsNaN(x) || double.IsNaN(y)) continue;
                valid[i] = true;
                a.Add(x); b.Add(y); indices.Add(i);
            }
            int joint = a.Count;
            var rms = new double?[n];
            if (joint == 0) return new CircularProfileResidual(0, 0, null, null, null, rms);
            var normalizedA = CircularProfileAlignment.Normalize(a);
            var normalizedB = CircularProfileAlignment.Normalize(b);
            bool defined = normalizedA != null && normalizedB != null;
            double[] errors = new double[n];
            double total = 0;
            if (defined)
                for (int j = 0; j < joint; j++)
                {
                    double diff = normalizedA[j] - normalizedB[j];
                    errors[indices[j]] = joint * diff * diff;
                    total += errors[indices[j]];
                }

            double sum = 0;
            int observedCount = 0, complete = 0;
            for (int i = 0; i < windowSamples; i++)
            {
                sum += errors[i];
                if (valid[i]) observedCount++;
            }
            int? start = null;
            double? maximum = null;
            for (int i = 0; i < n; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (observedCount == windowSamples)
                {
                    complete++;
                    if (defined)
                    {
                        double value = Math.Sqrt(Math.Max(0, sum) / windowSamples);
                        rms[i] = value;
                        if (maximum == null || value > maximum) { maximum = value; start = i; }
                    }
                }
                int entering = (i + windowSamples) % n;
                sum += errors[entering] - errors[i];
                if (valid[entering]) observedCount++;
                if (valid[i]) observedCount--;
            }
            return new CircularProfileResidual(joint, complete, defined ? Math.Sqrt(total / joint) : (double?)null, maximum, start, rms);
        }
    }
}
