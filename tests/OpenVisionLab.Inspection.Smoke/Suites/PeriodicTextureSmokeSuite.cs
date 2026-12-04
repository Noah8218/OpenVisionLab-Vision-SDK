using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class PeriodicTextureSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Periodic Gray8 fractional oblique peers localize a missing motif after translation", Fractional);
            yield return new SmokeCase("Periodic Gray8 refuses flat, short, competing and invalid support", Refusal);
            yield return new SmokeCase("Periodic Gray8 distinguishes independent half phases from sparse pollution and oblique stripes", PhaseSupport);
        }

        private static void Fractional()
        {
            // The two displacement columns are the inverse of the two spatial-frequency rows.
            var first = new Point2d(8.5, 1.5); var second = new Point2d(-1.25, 7.5);
            double determinant = first.X * second.Y - second.X * first.Y;
            foreach (int shift in new[] { 0, 3 })
            {
                using var backing = new Mat(92, 99, MatType.CV_8UC1, Scalar.All(0));
                using var gray = new Mat(backing, new Rect(2, 1, 92, 88));
                for (int y = 0; y < gray.Rows; y++)
                for (int x = 0; x < gray.Cols; x++)
                {
                    double u = (second.Y * (x + shift) - second.X * y) / determinant;
                    double v = (-first.Y * (x + shift) + first.X * y) / determinant;
                    gray.Set(y, x, (byte)Math.Round(110 + 30 * Math.Cos(2 * Math.PI * u) + 35 * Math.Sin(2 * Math.PI * v)));
                }
                var good = PeriodicTextureInspection.Measure(gray, first, second, 4, .8);
                Require(good.Status == PeriodicTextureStatus.Measured && good.FirstCorrelation > .98 && good.SecondCorrelation > .98,
                    "Both independent taught shifts must retain correlation in a translated fractional weave.");
                Require(float.IsNaN(good.Residual.Values[0]) && good.SupportedPixels > 4000, "Out-of-image peers must remain unobserved.");
                for (int i = 0; i < good.Residual.Values.Count; i++)
                    Require(float.IsNaN(good.Residual.Values[i]) || good.Residual.Values[i] < 9, "Smooth periodic interpolation error too large.");
                gray.Set(40, 41, (byte)245);
                var broken = PeriodicTextureInspection.Measure(gray, first, second, 4, .8);
                Require(broken.Status == PeriodicTextureStatus.Measured && broken.Residual.Values[40 * gray.Cols + 41] > 55,
                    "A changed pixel must be localized in the original crop frame.");
                Require(good.Residual.Values[40 * gray.Cols + 41] < 9, "Prior result must not be mutated by the next frame.");
            }
        }

        private static void Refusal()
        {
            using var gray = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(220));
            var a = new Point2d(5, 0); var b = new Point2d(0, 4);
            Require(PeriodicTextureInspection.Measure(gray, a, b, 2, .2).Status == PeriodicTextureStatus.LowContrast, "Flat input must not qualify.");
            Require(PeriodicTextureInspection.Measure(gray, new Point2d(19, 0), b, 2, .2).Status == PeriodicTextureStatus.InsufficientSupport, "Two repetitions cannot qualify.");
            for (int y = 0; y < gray.Rows; y++)
            for (int x = 0; x < gray.Cols; x++) gray.Set(y, x, (byte)((y & 7) < 4 ? 80 : 180));
            var bad = PeriodicTextureInspection.Measure(gray, a, b, 2, .2);
            Require(bad.Status == PeriodicTextureStatus.WeakRepeat && bad.SecondCorrelation < -.9 && bad.Residual == null,
                "Strong first direction must not hide a contradicted second repeat.");
            Require(PeriodicTextureInspection.Measure(gray, a, new Point2d(0, 8), 2, .2).Status == PeriodicTextureStatus.AmbiguousRepeat,
                "One-dimensional stripes cannot establish two independent pattern directions even at perfect correlations.");
            for (int y = 0; y < gray.Rows; y++)
            for (int x = 0; x < gray.Cols; x++) gray.Set(y, x, (byte)(30 + x + 2 * y));
            Require(PeriodicTextureInspection.Measure(gray, a, b, 2, .2).Status == PeriodicTextureStatus.AmbiguousRepeat,
                "An affine illumination ramp alone cannot establish 2D texture support.");
            bool invalid = false;
            try { PeriodicTextureInspection.Measure(gray, a, new Point2d(10, 0), 2, .2); }
            catch (ArgumentException) { invalid = true; }
            Require(invalid, "Collinear translations cannot establish a two-axis texture.");
            bool canceled = false;
            try { PeriodicTextureInspection.Measure(gray, a, b, 2, .2, new CancellationToken(true)); }
            catch (OperationCanceledException) { canceled = true; }
            Require(canceled, "Cancellation must be observed before publishing a map.");
        }

        private static void PhaseSupport()
        {
            using var gray = new Mat(64, 64, MatType.CV_8UC1);
            var a = new Point2d(8, 0); var b = new Point2d(0, 4);
            void Fill(Func<int, int, double> signal)
            {
                for (int y = 0; y < gray.Rows; y++)
                for (int x = 0; x < gray.Cols; x++) gray.Set(y, x, (byte)Math.Round(signal(x, y)));
            }
            void Reject(Point2d first, Point2d second)
            {
                var r = PeriodicTextureInspection.Measure(gray, first, second, 3, .2);
                Require(r.Status == PeriodicTextureStatus.AmbiguousRepeat && r.PhaseSupportQuadrants < 3 && r.Residual == null,
                    $"One scalar phase must abstain at {first}/{second}, actual {r.Status}, support {r.PhaseSupportQuadrants}.");
            }
            Fill((x,y) => 130 + 65 * Math.Cos(2 * Math.PI * (x + 2*y) / 8));
            Reject(a,b);
            Fill((x,y) => 130 + 65 * Math.Cos(2 * Math.PI * x / 8));
            gray.Set(32,32,(byte)255); Reject(a,b);
            Fill((x,y) => 20 + x + 2*y);
            gray.Set(32,32,(byte)255); Reject(a,b);
            // Rotate the scalar stripe and its two repeat vectors by the same 3-4-5 rotation.
            Fill((x,y) => 130 + 65 * Math.Cos(2 * Math.PI * (-x + 2*y) / 8));
            Reject(new Point2d(4.8,6.4),new Point2d(-3.2,2.4));
            foreach (int degrees in new[] { 10, 40, 70, 120, 160 })
            {
                double phase = degrees * Math.PI / 180, cs = Math.Cos(phase), sn = Math.Sin(phase);
                Fill((x,y) => 130 + (Math.Cos(2 * Math.PI * ((x*cs+y*sn)/8 + (-x*sn+y*cs)/4) + .44) > 0 ? 65 : -65));
                gray.Set(32,32,(byte)255);
                var stripe = PeriodicTextureInspection.Measure(gray, new Point2d(8*cs,8*sn), new Point2d(-4*sn,4*cs), 3, .2);
                Require(stripe.Status != PeriodicTextureStatus.Measured && stripe.Residual == null,
                    "Rotating a single sharp stripe pattern must not create a second lattice component.");
            }
            Fill((x,y) => 130 + 65 * Math.Cos(2 * Math.PI * x / 8) + 4 * Math.Cos(2 * Math.PI * y / 4));
            var measured = PeriodicTextureInspection.Measure(gray, a, b, 3, .2);
            Require(measured.Status == PeriodicTextureStatus.Measured && measured.PhaseSupportQuadrants == 4,
                "A weak but spatially distributed second phase must remain measurable.");
        }
    }
}
