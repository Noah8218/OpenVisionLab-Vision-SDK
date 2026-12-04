using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    // All maps own row-major managed snapshots. OpenCV ROIs may have padded strides.
    internal static class AppearanceGray8
    {
        internal static void Check(Mat source, string name)
        {
            if (source == null) throw new ArgumentNullException(name);
            if (source.IsDisposed || source.Dims != 2 || source.Empty() || source.Type() != MatType.CV_8UC1)
                throw new ArgumentException("Expected a nonempty two-dimensional CV_8UC1 image.", name);
        }

        internal static byte[] Snapshot(Mat source, CancellationToken token)
        {
            byte[] values = new byte[checked(source.Rows * source.Cols)];
            for (int y = 0; y < source.Rows; y++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.Copy(source.Ptr(y), values, y * source.Cols, source.Cols);
            }
            GC.KeepAlive(source);
            return values;
        }

        internal static void SameSize(Mat image, int width, int height, string name)
        {
            Check(image, name);
            if (image.Cols != width || image.Rows != height) throw new ArgumentException("Image dimensions differ.", name);
        }
    }

    /// <summary>Signed or corrected intensity values in source-pixel row-major order. NaN denotes unmeasured.</summary>
    public sealed class GrayMeasurementMap
    {
        internal GrayMeasurementMap(int width, int height, float[] values)
        { Width = width; Height = height; Values = Array.AsReadOnly(values); }

        public int Width { get; }
        public int Height { get; }
        public IReadOnlyList<float> Values { get; }

        /// <summary>Returns a new CV_8UC1 support mask: 255 for measured, 0 for missing. Caller disposes it.</summary>
        public Mat CreateValidMask()
        {
            var mask = new Mat(Height, Width, MatType.CV_8UC1);
            try
            {
                var row = new byte[Width];
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++) row[x] = float.IsNaN(Values[y * Width + x]) ? (byte)0 : (byte)255;
                    Marshal.Copy(row, 0, mask.Ptr(y), Width);
                }
                return mask;
            }
            catch { mask.Dispose(); throw; }
        }
    }

    /// <summary>Two-point flat-field correction for a fixed exposure, gain and optical setup.</summary>
    public sealed class GrayFlatField
    {
        private readonly byte[] dark;
        private readonly byte[] uniform;
        private readonly byte minimumResponse;
        private GrayFlatField(int width, int height, byte[] dark, byte[] uniform, byte minimumResponse)
        { Width = width; Height = height; this.dark = dark; this.uniform = uniform; this.minimumResponse = minimumResponse; }

        public int Width { get; }
        public int Height { get; }

        /// <summary>Dark-reference zero is valid. Saturated bright references and low or negative response are unusable.</summary>
        public static GrayFlatField Teach(Mat darkReference, Mat uniformReference, byte minimumResponse,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(darkReference, nameof(darkReference));
            AppearanceGray8.SameSize(uniformReference, darkReference.Cols, darkReference.Rows, nameof(uniformReference));
            if (minimumResponse == 0) throw new ArgumentOutOfRangeException(nameof(minimumResponse));
            return new GrayFlatField(darkReference.Cols, darkReference.Rows, AppearanceGray8.Snapshot(darkReference, cancellationToken),
                AppearanceGray8.Snapshot(uniformReference, cancellationToken), minimumResponse);
        }

        /// <summary>Returns targetUniformLevel * (source - dark) / (uniform - dark). Unclipped floating-point
        /// values preserve overshoot; input at either ADC rail or unusable calibration pixels produce NaN.</summary>
        public GrayMeasurementMap Correct(Mat source, byte targetUniformLevel, CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.SameSize(source, Width, Height, nameof(source));
            if (targetUniformLevel == 0) throw new ArgumentOutOfRangeException(nameof(targetUniformLevel));
            byte[] raw = AppearanceGray8.Snapshot(source, cancellationToken);
            var corrected = new float[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (i % Width == 0) cancellationToken.ThrowIfCancellationRequested();
                int response = uniform[i] - dark[i];
                corrected[i] = uniform[i] == 255 || response < minimumResponse || raw[i] == 0 || raw[i] == 255
                    ? float.NaN : targetUniformLevel * (raw[i] - dark[i]) / (float)response;
            }
            return new GrayMeasurementMap(Width, Height, corrected);
        }
    }

    /// <summary>Per-pixel normal variation learned on caller-registered known-good Gray8 frames.</summary>
    public sealed class AlignedGrayVariation
    {
        private readonly double[] mean;
        private readonly double[] deviation;
        private AlignedGrayVariation(int width, int height, double[] mean, double[] deviation)
        { Width = width; Height = height; this.mean = mean; this.deviation = deviation; }
        public int Width { get; }
        public int Height { get; }

        /// <summary>Uses the sample standard deviation. Each nonzero mask pixel admits that training observation;
        /// pixels with fewer than minimumObservations are unsupported.</summary>
        public static AlignedGrayVariation Teach(IReadOnlyList<Mat> registeredGood, int minimumObservations = 2,
            IReadOnlyList<Mat> masks = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (registeredGood == null) throw new ArgumentNullException(nameof(registeredGood));
            if (minimumObservations < 2 || registeredGood.Count < minimumObservations) throw new ArgumentOutOfRangeException(nameof(minimumObservations));
            if (masks != null && masks.Count != registeredGood.Count) throw new ArgumentException("One support mask per image is required.", nameof(masks));
            AppearanceGray8.Check(registeredGood[0], nameof(registeredGood));
            int width = registeredGood[0].Cols, height = registeredGood[0].Rows, pixels = checked(width * height);
            var count = new int[pixels]; var mean = new double[pixels]; var m2 = new double[pixels];
            for (int n = 0; n < registeredGood.Count; n++)
            {
                AppearanceGray8.SameSize(registeredGood[n], width, height, nameof(registeredGood));
                byte[] frame = AppearanceGray8.Snapshot(registeredGood[n], cancellationToken);
                byte[] mask = null;
                if (masks != null)
                {
                    AppearanceGray8.SameSize(masks[n], width, height, nameof(masks));
                    mask = AppearanceGray8.Snapshot(masks[n], cancellationToken);
                }
                for (int i = 0; i < pixels; i++)
                {
                    if (i % width == 0) cancellationToken.ThrowIfCancellationRequested();
                    if (mask != null && mask[i] == 0) continue;
                    double delta = frame[i] - mean[i];
                    mean[i] += delta / ++count[i];
                    m2[i] += delta * (frame[i] - mean[i]);
                }
            }
            for (int i = 0; i < pixels; i++)
            {
                if (i % width == 0) cancellationToken.ThrowIfCancellationRequested();
                m2[i] = count[i] < minimumObservations ? double.NaN : Math.Sqrt(m2[i] / (count[i] - 1));
            }
            return new AlignedGrayVariation(width, height, mean, m2);
        }

        /// <summary>Signed excess outside mean ± (noiseFloor + standardDeviations * sample SD), in gray levels.
        /// Zero is in range, NaN is unsupported. The caller supplies the same registration and photometric settings.</summary>
        public GrayMeasurementMap Compare(Mat registeredSource, double noiseFloor, double standardDeviations,
            Mat validMask = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.SameSize(registeredSource, Width, Height, nameof(registeredSource));
            if (!(noiseFloor >= 0) || double.IsInfinity(noiseFloor)) throw new ArgumentOutOfRangeException(nameof(noiseFloor));
            if (!(standardDeviations >= 0) || double.IsInfinity(standardDeviations)) throw new ArgumentOutOfRangeException(nameof(standardDeviations));
            byte[] raw = AppearanceGray8.Snapshot(registeredSource, cancellationToken);
            byte[] mask = null;
            if (validMask != null)
            {
                AppearanceGray8.SameSize(validMask, Width, Height, nameof(validMask));
                mask = AppearanceGray8.Snapshot(validMask, cancellationToken);
            }
            var residual = new float[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (i % Width == 0) cancellationToken.ThrowIfCancellationRequested();
                double delta = raw[i] - mean[i];
                residual[i] = mask != null && mask[i] == 0 ? float.NaN :
                    (float)(Math.Sign(delta) * Math.Max(0, Math.Abs(delta) - (noiseFloor + standardDeviations * deviation[i])));
            }
            return new GrayMeasurementMap(Width, Height, residual);
        }
    }
}
