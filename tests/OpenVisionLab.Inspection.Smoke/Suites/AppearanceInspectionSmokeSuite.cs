using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static partial class AppearanceInspectionSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Appearance flat-field independent gain, offset, masked rails and padded ROI", FlatField);
            yield return new SmokeCase("Appearance good cohort signed residual, sample variance and missing support", Variation);
            yield return new SmokeCase("Appearance spot polarity, size, local background and valid test area", Spots);
            yield return new SmokeCase("Appearance scratch axes, polarity and step-edge control", Scratches);
            yield return new SmokeCase("Appearance scratch coverage uses unique bilinear centers and preserves responses", DirectionalScratchCoverageSmokeSuite.Check);
            yield return new SmokeCase("Appearance signed closed contour burr dent length and winding", Deviations);
            yield return new SmokeCase("Appearance aperture blocked region, dim intact and low-contrast control", Apertures);
            yield return new SmokeCase("Appearance path width, joint, absent band and censored contrast", Bands);
            yield return new SmokeCase("Appearance pin row numbering, tip bending, displaced bodies and fixture motion", Pins);
            yield return new SmokeCase("Appearance periodic grid phase, torn segment, sparse support and harmonic tie", Grid);
            yield return new SmokeCase("Appearance drawing layout global correspondence, missing, duplicate and symmetric poses", Layout);
            yield return new SmokeCase("Appearance 2D layout assignment agrees with independent all-matchings oracle", LayoutOracle);
            yield return new SmokeCase("Appearance off-axis scratches, bent path metrology and unsupported footprints", OffAxis);
        }

        private static void FlatField()
        {
            using var backing = new Mat(4, 9, MatType.CV_8UC1, Scalar.All(210));
            using var uniform = new Mat(backing, new Rect(1, 1, 5, 2));
            using var dark = new Mat(2, 5, MatType.CV_8UC1, Scalar.All(10));
            using var raw = new Mat(2, 5, MatType.CV_8UC1, Scalar.All(60));
            foreach (int y in new[] { 0, 1 })
            {
                uniform.Set(y, 0, (byte)110); uniform.Set(y, 1, (byte)210);
                uniform.Set(y, 2, (byte)15); uniform.Set(y, 3, (byte)255);
                raw.Set(y, 1, (byte)110); raw.Set(y, 4, (byte)255);
            }
            var model = GrayFlatField.Teach(dark, uniform, 10);
            uniform.SetTo(Scalar.All(0)); dark.SetTo(Scalar.All(0));
            var result = model.Correct(raw, 200);
            using var mask = result.CreateValidMask();
            Require(result.Values[0] == 100 && result.Values[6] == 100 && raw.At<byte>(1, 1) == 110, "Independent 2:1 gains must correct to the same intensity without changing input.");
            Require(float.IsNaN(result.Values[2]) && float.IsNaN(result.Values[3]) && float.IsNaN(result.Values[4])
                && Cv2.CountNonZero(mask) == 4, "Invalid reference response or saturated acquisition must be masked.");
        }

        private static void Variation()
        {
            using var a = new Mat(1, 4, MatType.CV_8UC1, Scalar.All(98));
            using var b = new Mat(1, 4, MatType.CV_8UC1, Scalar.All(100));
            using var c = new Mat(1, 4, MatType.CV_8UC1, Scalar.All(102));
            using var all = new Mat(1, 4, MatType.CV_8UC1, Scalar.All(255));
            using var some = all.Clone(); some.Set(0, 3, (byte)0);
            var model = AlignedGrayVariation.Teach(new[] { a, b, c }, 3, new[] { all, all, some });
            using var good = new Mat(1, 4, MatType.CV_8UC1, Scalar.All(103));
            Require(model.Compare(good, 1, 1).Values.Take(3).All(v => v == 0), "Held observation inside inclusive band must have zero residual.");
            good.Set(0, 0, (byte)110); good.Set(0, 1, (byte)90);
            var r = model.Compare(good, 1, 1);
            Require(r.Values[0] == 7 && r.Values[1] == -7 && r.Values[2] == 0 && float.IsNaN(r.Values[3]), "Known signed excesses and censored training pixel were not recovered.");
        }

        private static void Spots()
        {
            using var image = new Mat(37, 51, MatType.CV_8UC1);
            for (int y = 0; y < image.Rows; y++) for (int x = 0; x < image.Cols; x++) image.Set(y, x, (byte)(85 + x));
            var good = LocalSpotInspection.Measure(image, 2, 5, 30);
            Require(good.ValidPixels == 41 * 27 && good.Spots.Count == 0, "Linear illumination must produce no bright/dark blobs.");
            image.Set(15, 12, (byte)180);
            Cv2.Rectangle(image, new Rect(28, 19, 3, 3), Scalar.All(40), -1);
            var r = LocalSpotInspection.Measure(image, 3, 6, 30);
            Require(r.Spots.Count == 2 && r.Spots.Any(v => v.Bright && v.AreaPx == 1 && v.Center.X == 12)
                && r.Spots.Any(v => !v.Bright && v.AreaPx == 9 && v.Center.Y == 20), "Spot polarity, area or center changed.");
        }

        private static void Scratches()
        {
            using var image = new Mat(41, 51, MatType.CV_8UC1, Scalar.All(120));
            Cv2.Rectangle(image, new Rect(7, 12, 24, 1), Scalar.All(20), -1);
            Cv2.Rectangle(image, new Rect(38, 15, 1, 17), Scalar.All(220), -1);
            var r = DirectionalScratchInspection.Measure(image, 3, 1, 4, 45, 9, 4);
            Require(r.Count == 2 && r.Any(p => !p.Bright && p.AngleDegrees == 0 && p.LengthPx >= 20 && p.WidthPx == 1)
                && r.Any(p => p.Bright && p.AngleDegrees == 90 && p.LengthPx >= 13 && p.WidthPx == 1), "Horizontal dark and vertical bright response geometry failed.");
            image.SetTo(Scalar.All(20));
            Cv2.Rectangle(image, new Rect(25, 0, 26, 41), Scalar.All(200), -1);
            Require(DirectionalScratchInspection.Measure(image, 3, 1, 4, 45, 9, 4).Count == 0, "Single illumination step is not a two-flank scratch.");
        }
    }
}
