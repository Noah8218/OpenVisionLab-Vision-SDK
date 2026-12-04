using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    public enum ApertureStatus { Measured, InsufficientWitnessContrast }

    /// <summary>Illumination-relative open/blocked classification inside a registered nominal aperture.
    /// Independent open and solid witness regions in the same exposure establish the photometric endpoints.</summary>
    public sealed class ApertureInspection
    {
        private ApertureInspection(ApertureStatus status, int nominal, int open, int blocked, double openGray, double solidGray,
            IReadOnlyList<IReadOnlyList<Point>> boundaries)
        { Status = status; NominalPixels = nominal; OpenPixels = open; BlockedPixels = blocked; OpenWitnessMean = openGray; SolidWitnessMean = solidGray; BlockedBoundaries = boundaries; }
        public ApertureStatus Status { get; }
        public int NominalPixels { get; }
        public int OpenPixels { get; }
        public int BlockedPixels { get; }
        public int UnknownPixels => NominalPixels - OpenPixels - BlockedPixels;
        public double OpenWitnessMean { get; }
        public double SolidWitnessMean { get; }
        public IReadOnlyList<IReadOnlyList<Point>> BlockedBoundaries { get; }

        /// <summary>Masks use nonzero as foreground. Witness masks must be nonempty and disjoint from each other.
        /// Fraction (pixel-solid)/(open-solid) greater than 0.5+margin denotes opening; below 0.5-margin denotes obstruction.
        /// Ambiguous pixels stay unknown. Nominal mask and both witnesses are supplied in the current fixture frame.</summary>
        public static ApertureInspection Measure(Mat gray, Mat nominalMask, Mat openWitness, Mat solidWitness,
            double minimumWitnessContrast, double ambiguityMargin, CancellationToken cancellationToken = default(CancellationToken))
        {
            AppearanceGray8.Check(gray, nameof(gray));
            int w = gray.Cols, h = gray.Rows;
            AppearanceGray8.SameSize(nominalMask, w, h, nameof(nominalMask));
            AppearanceGray8.SameSize(openWitness, w, h, nameof(openWitness));
            AppearanceGray8.SameSize(solidWitness, w, h, nameof(solidWitness));
            if (!(minimumWitnessContrast > 0 && minimumWitnessContrast <= 255)) throw new ArgumentOutOfRangeException(nameof(minimumWitnessContrast));
            if (!(ambiguityMargin >= 0 && ambiguityMargin < .5)) throw new ArgumentOutOfRangeException(nameof(ambiguityMargin));
            byte[] image = AppearanceGray8.Snapshot(gray, cancellationToken), nominal = AppearanceGray8.Snapshot(nominalMask, cancellationToken);
            byte[] holes = AppearanceGray8.Snapshot(openWitness, cancellationToken), solids = AppearanceGray8.Snapshot(solidWitness, cancellationToken);
            int count = 0, openCount = 0, solidCount = 0;
            long openSum = 0, solidSum = 0;
            for (int i = 0; i < image.Length; i++)
            {
                if (i % w == 0) cancellationToken.ThrowIfCancellationRequested();
                if (nominal[i] != 0) count++;
                if (holes[i] != 0 && solids[i] != 0) throw new ArgumentException("Open and solid witness masks overlap.", nameof(solidWitness));
                if (holes[i] != 0) { openCount++; openSum += image[i]; }
                if (solids[i] != 0) { solidCount++; solidSum += image[i]; }
            }
            if (count == 0) throw new ArgumentException("Nominal aperture is empty.", nameof(nominalMask));
            if (openCount == 0) throw new ArgumentException("Open witness is empty.", nameof(openWitness));
            if (solidCount == 0) throw new ArgumentException("Solid witness is empty.", nameof(solidWitness));
            double openGray = openSum / (double)openCount, solidGray = solidSum / (double)solidCount;
            var bounds = new List<IReadOnlyList<Point>>();
            if (Math.Abs(openGray - solidGray) < minimumWitnessContrast)
                return new ApertureInspection(ApertureStatus.InsufficientWitnessContrast, count, 0, 0, openGray, solidGray, bounds.AsReadOnly());
            int open = 0, blocked = 0;
            using (var mask = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0)))
            {
                for (int y = 0; y < h; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (nominal[i] == 0) continue;
                        double fraction = (image[i] - solidGray) / (openGray - solidGray);
                        if (fraction > .5 + ambiguityMargin) open++;
                        else if (fraction < .5 - ambiguityMargin) { mask.Set(y, x, (byte)255); blocked++; }
                    }
                }
                Point[][] outlines = BinaryShapeCompatibility.FindContours(mask, RetrievalModes.CComp, ContourApproximationModes.ApproxNone);
                foreach (Point[] outline in outlines) bounds.Add(Array.AsReadOnly(outline));
            }
            return new ApertureInspection(ApertureStatus.Measured, count, open, blocked, openGray, solidGray, bounds.AsReadOnly());
        }
    }
}
