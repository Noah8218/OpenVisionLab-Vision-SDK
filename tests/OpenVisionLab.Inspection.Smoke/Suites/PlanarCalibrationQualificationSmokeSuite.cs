using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class PlanarCalibrationQualificationSmokeSuite
    {
        private static readonly Size TeachingImage = new Size(1280, 960);
        private static readonly BoardPose WorkPose = new BoardPose(.24, -.29, .39, 18, -12, 280);
        private static readonly BoardPose[] TiltedPoses =
        {
            new BoardPose(-.35, .21, .02, -26, 12, 269), new BoardPose(.28, .37, .21, 27, -15, 253),
            new BoardPose(.34, -.31, -.2, 12, 27, 279), new BoardPose(-.44, -.28, .31, -18, -23, 254)
        };

        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("PlanarCalibration signed projective rotation, support snapshot and endpoint distance", Projective);
            yield return new SmokeCase("PlanarCalibration known forward lens and rectangular-pixel inversion", Radial);
            yield return new SmokeCase("PlanarCalibration finite input, hull, singular, horizon and folded lens refusals", Refusals);
            yield return new SmokeCase("PlanarCalibration scaled homography and overflow-safe distance", Extremes);
            yield return new SmokeCase("PlanarCalibration teaching recovers held-out perspective and length", TeachPerspective);
            yield return new SmokeCase("PlanarCalibration four-mark views require sufficient total observations", TeachFourMarks);
            yield return new SmokeCase("PlanarCalibration teaching refuses repeated, parallel and weak intrinsic views", TeachDegenerateViews);
            yield return new SmokeCase("PlanarCalibration teaching rejects malformed inputs and supports retry", TeachRefusals);
        }

        private static double[] Identity() => new double[] {1,0,0,0,1,0,0,0,1};
        private static Point2d[] Support() => new[] { new Point2d(10,10), new Point2d(90,10), new Point2d(10,90), new Point2d(90,90) };
        private static PlanarPixelCalibration Create(double[] h, Point2d[] sites) =>
            new PlanarPixelCalibration(new Size(100,100), new Point2d(50,50), new Point2d(100,100), 0, 0, 1, h, sites);

        private static void Projective()
        {
            var sites = Support().Concat(new[] {new Point2d(50,50),new Point2d(10,10)}).ToArray();
            double[] h = {2,-1,7,1,3,-11,.01,0,1};
            var map = Create(h, sites);
            sites[0] = new Point2d(-10,-10);
            h[0] = 0;
            var first = new Point2d(10,10);
            var last = new Point2d(90,50);
            Require(map.ValidPixelHull.Count == 4, "Support must snapshot the four unambiguous hull vertices.");
            Require(map.MapToMillimeters(first, out var mm) == PlanarCalibrationStatus.Measured, "Hull vertex refused.");
            RequireApproximately(mm.Value.X,17/1.1,1e-12,"Projective X at vertex.");
            RequireApproximately(mm.Value.Y,29/1.1,1e-12,"Projective Y at vertex.");
            Require(map.MeasureDistanceMillimeters(first,last,out var distance) == PlanarCalibrationStatus.Measured, "Hull edge refused.");
            double expected = Math.Sqrt(Math.Pow(137/1.9-17/1.1,2) + Math.Pow(229/1.9-29/1.1,2));
            RequireApproximately(distance.Value,expected,1e-12,"Physical chord across rotating/projective axes.");
            Require(map.MeasureDistanceMillimeters(last,last,out distance) == PlanarCalibrationStatus.Measured && distance == 0, "Valid zero distance.");
        }

        private static void Radial()
        {
            var principal = new Point2d(100,100);
            var f = new Point2d(100,110);
            double[] h = {.1,0,-10,0,-.2,20,0,0,1};
            var map = new PlanarPixelCalibration(new Size(201,201),principal,f,.15,.02,2,h,
                new[] {new Point2d(0,0),new Point2d(200,0),new Point2d(200,200),new Point2d(0,200)});
            // Independent forward model from the known ideal pixel (140,122).
            double scale = 1 + .15*.2 + .02*.2*.2;
            var pixel = new Point2d(100+40*scale,100+22*scale);
            Require(map.MapToMillimeters(pixel,out var mm) == PlanarCalibrationStatus.Measured, "Known observation refused.");
            RequireApproximately(mm.Value.X,4,1e-11,"Horizontal focal length / radial correction.");
            RequireApproximately(mm.Value.Y,-4.4,1e-11,"Vertical focal length / reflected world axis.");
            Require(map.MapToMillimeters(principal,out mm) == PlanarCalibrationStatus.Measured, "Optical center must map.");
            RequireApproximately(mm.Value.X,0,1e-12,"Optical center X.");
            var strong = new PlanarPixelCalibration(new Size(2,2),new Point2d(0,0),new Point2d(1,1),1e90,0,1,
                Identity(),new[]{new Point2d(0,0),new Point2d(1,0),new Point2d(0,1)});
            Require(strong.MapToMillimeters(new Point2d(1,0),out mm) == PlanarCalibrationStatus.Measured,
                "Strong monotone lens remains invertible.");
            RequireApproximately(mm.Value.X,1e-30,1e-42,"Root many binary exponents below the initial bound.");
        }

        private static void Refusals()
        {
            var triangle = new[] {new Point2d(10,10),new Point2d(90,10),new Point2d(10,90)};
            var map = Create(Identity(),triangle);
            Require(map.MapToMillimeters(new Point2d(51,50),out var mm) == PlanarCalibrationStatus.OutsideCalibratedDomain && !mm.HasValue,
                "A point inside the hull's bounding box can still lie outside measured support.");
            Require(map.MapToMillimeters(new Point2d(50,50),out mm) == PlanarCalibrationStatus.Measured, "Hypotenuse must be included.");
            Require(map.MapToMillimeters(new Point2d(double.NaN,20),out mm) == PlanarCalibrationStatus.InvalidPixel && !mm.HasValue, "Nonfinite pixel.");
            Require(map.MeasureDistanceMillimeters(new Point2d(20,20),new Point2d(100,20),out var length) == PlanarCalibrationStatus.OutsideCalibratedDomain && !length.HasValue,
                "Missing second endpoint must suppress the distance.");
            RequireThrows<ArgumentException>(()=>Create(Identity(),new[]{new Point2d(2,2),new Point2d(4,4),new Point2d(7,7)}));
            RequireThrows<ArgumentException>(()=>Create(new double[]{1,2,3,2,4,6,0,0,1},triangle));
            RequireThrows<ArgumentException>(()=>Create(new double[]{1,0,0,0,1,0,.02,0,-1},triangle));
            RequireThrows<ArgumentException>(()=>Create(new double[]{1,0,0,0,double.PositiveInfinity,0,0,0,1},triangle));
            RequireThrows<ArgumentException>(() => _ = new PlanarPixelCalibration(new Size(100,100),new Point2d(50,50),new Point2d(100,100),-1.9,1.1,1,Identity(),triangle));
            RequireThrows<ArgumentException>(() => _ = new PlanarPixelCalibration(new Size(100,100),new Point2d(50,50),new Point2d(100,100),0,0,.1,Identity(),triangle));
        }

        private static void Extremes()
        {
            var scaled = Create(Identity().Select(v=>v*1e-300).ToArray(), Support());
            Require(scaled.MapToMillimeters(new Point2d(45,65),out var mm) == PlanarCalibrationStatus.Measured, "Homogeneous scale must cancel.");
            RequireApproximately(mm.Value.Y,65,1e-12,"Small matrix scale.");
            var sites = new[]{new Point2d(0,0),new Point2d(1.3,0),new Point2d(0,1.3)};
            var translated = Create(new double[]{1,0,1e20,0,1,-1e20,0,0,1},sites);
            Require(translated.MeasureDistanceMillimeters(sites[0],sites[1],out var shortChord) == PlanarCalibrationStatus.Measured, "Large world origin.");
            RequireApproximately(shortChord.Value,1.3,1e-12,"World translation must not erase a short physical distance.");
            var map = Create(new double[]{1e308,0,0,0,1e308,0,0,0,1},sites);
            Require(map.MeasureDistanceMillimeters(sites[0],sites[1],out var finite) == PlanarCalibrationStatus.Measured && finite > 1e308,
                "Representable long chord must survive squared overflow.");
            Require(map.MeasureDistanceMillimeters(sites[1],sites[2],out finite) == PlanarCalibrationStatus.Unrepresentable && !finite.HasValue,
                "True distance overflow must suppress the measurement.");
        }

        private static void TeachPerspective()
        {
            var locations = new[] { new Point2d(2952.5, -2378.75), new Point2d(3042.5, -2426.25), new Point2d(3060.25, -2360.5) };
            foreach (double noisePx in new[] { 0.0, .05 })
            {
                var training = TiltedPoses.Select((pose, i) => ObserveBoard(pose, noisePx, i)).ToArray();
                var work = ObserveBoard(WorkPose, noisePx, 21);
                var result = PlanarCalibrationTeaching.Teach(TeachingImage, training, work);
                var model = result.Calibration;
                Require(result.IntrinsicViewCount == 4 && result.IntrinsicPointCount == 4 * 63 && result.WorkingPlanePointCount == 63,
                    "Teaching evidence must count the correct correspondences.");
                RequireApproximately(result.ReprojectionRmsPx, 0, noisePx == 0 ? .0001 : .08, "Intrinsic resubstitution.");
                RequireApproximately(result.WorkingPlaneFitRmsMm, 0, noisePx == 0 ? .0001 : .025, "Working-plane resubstitution.");
                RequireApproximately(result.FocalLengthPx.X, 900, noisePx == 0 ? .01 : 3, "Horizontal focal length.");
                RequireApproximately(result.FocalLengthPx.Y, 1100, noisePx == 0 ? .01 : 3, "Vertical focal length.");
                RequireApproximately(result.K1, -.13, noisePx == 0 ? .0001 : .01, "First radial coefficient.");
                RequireApproximately(result.K2, .05, noisePx == 0 ? .0002 : .025, "Second radial coefficient.");

                var rebuilt = new PlanarPixelCalibration(model.ImageSize, result.PrincipalPointPx, result.FocalLengthPx,
                    result.K1, result.K2, result.MaximumIdealRadius, result.IdealPixelToMillimeters, model.ValidPixelHull);
                var pixels = locations.Select(p => Project(p, WorkPose)).ToArray();
                double tolerance = noisePx == 0 ? .0002 : .05;
                for (int i = 0; i < pixels.Length; i++)
                {
                    Require(!work.Any(p => p.BoardPointMm == locations[i]), "The location must be independent of the fit sites.");
                    Require(model.MapToMillimeters(pixels[i], out var mm) == PlanarCalibrationStatus.Measured, "An independent location was refused.");
                    RequireApproximately(mm.Value.X, locations[i].X, tolerance, "Held-out signed X (mm).");
                    RequireApproximately(mm.Value.Y, locations[i].Y, tolerance, "Held-out signed Y (mm).");
                    Require(rebuilt.MapToMillimeters(pixels[i], out var restored) == PlanarCalibrationStatus.Measured && restored == mm,
                        "Parameters must reconstruct the original model without changing coordinates.");
                    int j = (i + 1) % pixels.Length;
                    Require(model.MeasureDistanceMillimeters(pixels[i], pixels[j], out var length) == PlanarCalibrationStatus.Measured,
                        "An independent length was refused.");
                    double dx = locations[j].X - locations[i].X, dy = locations[j].Y - locations[i].Y;
                    RequireApproximately(length.Value, Math.Sqrt(dx * dx + dy * dy), tolerance, "Held-out length (mm).");
                }
                work[0] = default;
                RequireThrows<NotSupportedException>(() => ((IList<double>)result.IdealPixelToMillimeters)[0] = 0);
                Require(model.MeasureDistanceMillimeters(pixels[0], new Point2d(40, 40), out var rejected) ==
                    PlanarCalibrationStatus.OutsideCalibratedDomain && !rejected.HasValue, "An in-frame pixel outside the observed working footprint returned a length.");
                Require(model.MapToMillimeters(pixels[0], out _) == PlanarCalibrationStatus.Measured, "Mutating input observations changed the returned model.");
            }
        }

        private static void TeachDegenerateViews()
        {
            var work = ObserveBoard(WorkPose);
            var repeated = Enumerable.Range(0, 4).Select(_ => ObserveBoard(TiltedPoses[0])).ToArray();
            const double tiltX = .18, tiltY = -.22;
            var parallel = TiltedPoses.Select((pose, i) => ObserveBoard(new BoardPose(tiltX, tiltY, pose.Yaw,
                Math.Cos(tiltY) * pose.X + Math.Sin(tiltY) * Math.Sin(tiltX) * pose.Y, Math.Cos(tiltX) * pose.Y,
                280 - Math.Sin(tiltY) * pose.X + Math.Cos(tiltY) * Math.Sin(tiltX) * pose.Y), .03, i)).ToArray();
            var weak = Enumerable.Range(0, 3).Select(i => ObserveBoard(new BoardPose(.06 * (i - 1), 0, .1 * i, 7 * i, -4 * i, 250), .03, i)).ToArray();
            foreach (var bad in new[] { repeated, parallel, weak })
                Require(RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, bad, work)).ParamName == "intrinsicViews",
                    "Intrinsic degeneracy must be reported against the captured intrinsic views.");

            // The native fit can report a small residual even when the weakest intrinsic constraint is unusable.
            double[,] camera = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            double weakRms = Cv2.CalibrateCamera(weak.Select(view => view.Select(p => new Point3f(
                    (float)((p.BoardPointMm.X - 3000) / 160), (float)((p.BoardPointMm.Y + 2400) / 160), 0))),
                weak.Select(view => view.Select(p => new Point2f((float)p.DistortedPixel.X, (float)p.DistortedPixel.Y))),
                TeachingImage, camera, new double[5], out Vec3d[] _, out Vec3d[] _, CalibrationFlags.ZeroTangentDist | CalibrationFlags.FixK3,
                new TermCriteria(CriteriaType.Count | CriteriaType.Eps, 100, 1e-12));
            Require(double.IsFinite(weakRms) && weakRms < .1 && camera[0, 0] > 0 && camera[1, 1] > 0,
                "The weak fixture must exercise rejection after a numerically successful native solve.");
            var weakError = RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, weak, work));
            Require(weakError.Message.Contains("orientations"), "The weak tilted fixture must fail the intrinsic orientation rank check.");
            Console.WriteLine(FormattableString.Invariant($"Weak tilted views | native RMS {weakRms:F6} px | SDK orientation rank refusal"));
            var good = TiltedPoses.Select(p => ObserveBoard(p)).ToArray();
            var duplicated = good.Concat(new[] { good[0].Reverse().ToArray() }).ToArray();
            Require(RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, duplicated, work)).ParamName == "intrinsicViews",
                "An exact repeated capture must be refused even with enough other tilts and reordered marks.");
            Require(PlanarCalibrationTeaching.Teach(TeachingImage, good, good[1]).Calibration != null,
                "Retry with distinct tilts and an existing view as the working plane must succeed.");
        }

        private static void TeachFourMarks()
        {
            PlanarCalibrationCorrespondence[] Four(BoardPose pose)
            {
                var board = ObserveBoard(pose);
                return new[] { board[0], board[8], board[54], board[62] };
            }

            var views = TiltedPoses.Select(Four).ToArray();
            var work = Four(WorkPose);
            var underdetermined = RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views.Take(3).ToArray(), work));
            Require(underdetermined.ParamName == "intrinsicViews" && underdetermined.Message.Contains("degrees of freedom"),
                "Three four-mark intrinsic views have no residual degrees of freedom.");
            var teaching = PlanarCalibrationTeaching.Teach(TeachingImage, views, work);
            Require(teaching.IntrinsicPointCount == 16 && teaching.WorkingPlanePointCount == 4, "Four four-mark views must retain all 16 points.");
            var a = Project(new Point2d(2960.25, -2425.5), WorkPose);
            var b = Project(new Point2d(3020.25, -2393.5), WorkPose);
            Require(teaching.Calibration.MeasureDistanceMillimeters(a, b, out var length) == PlanarCalibrationStatus.Measured,
                "Four-mark fixture refused an independent length.");
            RequireApproximately(length.Value, 68, .002, "Independent length from 60-32-68 triangle.");
        }

        private static void TeachRefusals()
        {
            var views = TiltedPoses.Select(p => ObserveBoard(p)).ToArray();
            var work = ObserveBoard(WorkPose);
            RequireThrows<ArgumentOutOfRangeException>(() => PlanarCalibrationTeaching.Teach(default, views, work));
            RequireThrows<ArgumentNullException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, null, work));
            RequireThrows<ArgumentNullException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views, null));
            RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views.Take(2).ToArray(), work));
            RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views, work.Take(3).ToArray()));

            var first = views[0];
            foreach (var invalid in new[]
            {
                new PlanarCalibrationCorrespondence(new Point2d(double.NaN, 0), first[0].DistortedPixel),
                new PlanarCalibrationCorrespondence(first[0].BoardPointMm, new Point2d(-.01, 20)),
                new PlanarCalibrationCorrespondence(first[0].BoardPointMm, new Point2d(TeachingImage.Width, 20)),
                new PlanarCalibrationCorrespondence(first[0].BoardPointMm, new Point2d(10, double.PositiveInfinity)),
                new PlanarCalibrationCorrespondence(first[0].BoardPointMm, new Point2d(500000.011, 20)), first[1]
            })
            {
                views[0] = first.ToArray();
                views[0][0] = invalid;
                var size = invalid.DistortedPixel.X == 500000.011 ? new Size(1048576, 1048576) : TeachingImage;
                RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(size, views, work));
            }
            views[0] = first.Take(9).ToArray(); // One straight board row projects to a curved row with distortion.
            RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views, work));
            views[0] = first;
            var degeneratePlane = new[] { work[0], work[1], work[2], work[16] }; // Three of four board sites are collinear.
            Require(RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views, degeneratePlane)).ParamName == "workingPlane",
                "A working plane with fewer than four projectively independent sites must be refused.");

            var barrel = TiltedPoses.Select(p => ObserveBoard(p, k1: -.6, k2: .01)).ToArray();
            var beyondFold = new[]
            {
                new PlanarCalibrationCorrespondence(work[0].BoardPointMm, new Point2d(1125, 380)),
                new PlanarCalibrationCorrespondence(work[8].BoardPointMm, new Point2d(1230, 380)),
                new PlanarCalibrationCorrespondence(work[54].BoardPointMm, new Point2d(1125, 530)),
                new PlanarCalibrationCorrespondence(work[62].BoardPointMm, new Point2d(1230, 530))
            };
            var foldError = RequireThrows<ArgumentException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, barrel, beyondFold));
            Require(foldError.ParamName == "workingPlane" && foldError.Message.Contains("increasing branch"),
                "The working plane must be refused if its observed radius is beyond the invertible part of the fitted lens.");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Require(RequireThrows<OperationCanceledException>(() => PlanarCalibrationTeaching.Teach(TeachingImage, views, work, cancelled.Token)).CancellationToken == cancelled.Token,
                "Teaching must propagate the caller's cancellation token.");
            var recovered = PlanarCalibrationTeaching.Teach(TeachingImage, views, work);
            Require(recovered.Calibration.MapToMillimeters(work[40].DistortedPixel, out _) == PlanarCalibrationStatus.Measured,
                "Teaching must recover after rejected and cancelled attempts.");
        }

        private static PlanarCalibrationCorrespondence[] ObserveBoard(BoardPose pose, double noisePx = 0, int seed = 0, double k1 = -.13, double k2 = .05)
        {
            var random = new Random(seed);
            return (from y in Enumerable.Range(0, 7)
                    from x in Enumerable.Range(0, 9)
                    let mm = new Point2d(2920 + 20 * x, -2460 + 20 * y)
                    let pixel = Project(mm, pose, k1, k2)
                    select new PlanarCalibrationCorrespondence(mm, new Point2d(pixel.X + (2 * random.NextDouble() - 1) * noisePx,
                        pixel.Y + (2 * random.NextDouble() - 1) * noisePx))).ToArray();
        }

        private static Point2d Project(Point2d boardPointMm, BoardPose pose, double k1 = -.13, double k2 = .05)
        {
            // Independent pinhole projection with R = Ry * Rx * Rz, f = (900, 1100), c = (632, 468).
            double x = boardPointMm.X - 3000, y = boardPointMm.Y + 2400;
            double a = Math.Cos(pose.Yaw) * x - Math.Sin(pose.Yaw) * y;
            double b = Math.Sin(pose.Yaw) * x + Math.Cos(pose.Yaw) * y;
            double z = Math.Sin(pose.TiltX) * b;
            double depth = pose.Z - Math.Sin(pose.TiltY) * a + Math.Cos(pose.TiltY) * z;
            double u = (pose.X + Math.Cos(pose.TiltY) * a + Math.Sin(pose.TiltY) * z) / depth;
            double v = (pose.Y + Math.Cos(pose.TiltX) * b) / depth;
            double r2 = u * u + v * v, radial = 1 + k1 * r2 + k2 * r2 * r2;
            return new Point2d(632 + 900 * u * radial, 468 + 1100 * v * radial);
        }

        private readonly record struct BoardPose(double TiltX, double TiltY, double Yaw, double X, double Y, double Z);
    }
}
