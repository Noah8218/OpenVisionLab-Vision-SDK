using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using static OpenVisionLab.Vision2D.Components.AffineSamplingBasis;
using static OpenVisionLab.Vision2D.Result.PlanarRadialPixelFrame;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>A known XY site on a plane in millimeters and its observed original pixel center.</summary>
    public readonly struct PlanarCalibrationCorrespondence
    {
        public PlanarCalibrationCorrespondence(Point2d boardPointMm, Point2d distortedPixel)
        {
            BoardPointMm = boardPointMm;
            DistortedPixel = distortedPixel;
        }

        public Point2d BoardPointMm { get; }
        public Point2d DistortedPixel { get; }
    }

    /// <summary>A taught plane, its reconstruction parameters, and residuals on the fitted observations.</summary>
    public sealed class PlanarCalibrationTeachingResult
    {
        internal PlanarCalibrationTeachingResult(PlanarPixelCalibration calibration, Point2d principalPointPx,
            Point2d focalLengthPx, double k1, double k2, double maximumIdealRadius, double[] idealPixelToMillimeters,
            double reprojectionRmsPx, double workingPlaneFitRmsMm, int intrinsicViewCount, long intrinsicPointCount,
            int workingPlanePointCount)
        {
            Calibration = calibration;
            PrincipalPointPx = principalPointPx;
            FocalLengthPx = focalLengthPx;
            K1 = k1;
            K2 = k2;
            MaximumIdealRadius = maximumIdealRadius;
            IdealPixelToMillimeters = Array.AsReadOnly(idealPixelToMillimeters);
            ReprojectionRmsPx = reprojectionRmsPx;
            WorkingPlaneFitRmsMm = workingPlaneFitRmsMm;
            IntrinsicViewCount = intrinsicViewCount;
            IntrinsicPointCount = intrinsicPointCount;
            WorkingPlanePointCount = workingPlanePointCount;
        }

        /// <summary>Use its image size and original distorted pixel hull when reconstructing the calibration.</summary>
        public PlanarPixelCalibration Calibration { get; }
        public Point2d PrincipalPointPx { get; }
        public Point2d FocalLengthPx { get; }
        public double K1 { get; }
        public double K2 { get; }
        public double MaximumIdealRadius { get; }
        /// <summary>Nine row-major coefficients from ideal pixel centers to the working plane in millimeters.</summary>
        public IReadOnlyList<double> IdealPixelToMillimeters { get; }
        /// <summary>RMS Euclidean reprojection error in original pixels on the intrinsic fit sites (resubstitution).</summary>
        public double ReprojectionRmsPx { get; }
        /// <summary>RMS Euclidean position error in millimeters on the working-plane fit sites (resubstitution).</summary>
        public double WorkingPlaneFitRmsMm { get; }
        public int IntrinsicViewCount { get; }
        public long IntrinsicPointCount { get; }
        public int WorkingPlanePointCount { get; }
    }

    /// <summary>Estimates camera intrinsics and teaches a single working plane from supplied point correspondences.</summary>
    public static class PlanarCalibrationTeaching
    {
        private const double MinimumPlanarSpreadRatioSquared = 1e-6;
        private const double MinimumProjectiveRankRatio = 1e-4;
        private const double MinimumIntrinsicRankRatio = .002;
        private const double MinimumIntrinsicSensitivity = 1e-4;
        private const double DistinctTiltCosine = .9986295347545738; // cos(3 degrees)
        private const double MaximumPixelQuantization = 1.0 / 256;

        /// <param name="imageSize">Common native width and height of every image. Coordinates use the original pixel centers.</param>
        /// <param name="intrinsicViews">At least three distinct tilts with four or more well-spread correspondences each and enough total points to constrain the fit.</param>
        /// <param name="workingPlane">Four or more correspondences on the measurement plane. This may be a separate view.</param>
        /// <param name="cancellationToken">Checked during managed work and immediately around native fitting. A native call runs to completion.</param>
        /// <returns>An immutable calibration for the working view and residuals on the fitted observations.</returns>
        /// <exception cref="ArgumentException">A supplied view, the common image size, or the resulting fit is unusable.</exception>
        /// <exception cref="OperationCanceledException">Cancellation was observed before returning the result.</exception>
        /// <remarks>Keep the camera, lens settings, and frame geometry fixed. Tilt the board relative to the camera.
        /// Use independent points and lengths to qualify the resulting measurement for the application.</remarks>
        public static PlanarCalibrationTeachingResult Teach(Size imageSize,
            IReadOnlyList<IReadOnlyList<PlanarCalibrationCorrespondence>> intrinsicViews,
            IReadOnlyList<PlanarCalibrationCorrespondence> workingPlane, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (imageSize.Width <= 0 || imageSize.Height <= 0) throw new ArgumentOutOfRangeException(nameof(imageSize));
            if (intrinsicViews == null) throw new ArgumentNullException(nameof(intrinsicViews));
            if (workingPlane == null) throw new ArgumentNullException(nameof(workingPlane));
            if (intrinsicViews.Count < 3) throw new ArgumentException("Supply at least three intrinsic views.", nameof(intrinsicViews));

            var views = new View[intrinsicViews.Count];
            var board = new Point3f[views.Length][];
            var pixels = new Point2f[views.Length][];
            var captured = new List<HashSet<Point2d>>(views.Length);
            for (int i = 0; i < views.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var view = views[i] = new View(intrinsicViews[i], imageSize, 4, nameof(intrinsicViews), cancellationToken);
                if (captured.Any(capture => capture.SetEquals(view.Pixels)))
                    throw new ArgumentException("A repeated intrinsic capture has the same pixel sites as another view.", nameof(intrinsicViews));
                captured.Add(new HashSet<Point2d>(view.Pixels));
                board[i] = view.Board.Points.Select(p => new Point3f((float)p.X, (float)p.Y, 0)).ToArray();
                pixels[i] = view.Pixels.Select(p => new Point2f((float)p.X, (float)p.Y)).ToArray();
                if (pixels[i].Distinct().Count() != pixels[i].Length || view.Pixels.Where((p, j) =>
                    Math.Abs(p.X - pixels[i][j].X) > MaximumPixelQuantization || Math.Abs(p.Y - pixels[i][j].Y) > MaximumPixelQuantization ||
                    (double)pixels[i][j].X >= imageSize.Width || (double)pixels[i][j].Y >= imageSize.Height).Any())
                    throw new ArgumentException("Native pixel observations exceed the single-precision camera solver's resolution.", nameof(intrinsicViews));
            }
            long pointCount = views.Sum(view => (long)view.Pixels.Length);
            // Each pair gives two scalar observations. The fit has six intrinsic parameters and six pose parameters per view.
            if (2 * pointCount <= 6L * views.Length + 6)
                throw new ArgumentException("Intrinsic observations need residual degrees of freedom. Add points or a tilted view.", nameof(intrinsicViews));
            if (pointCount > int.MaxValue / 2)
                throw new ArgumentException("Too many points for the native calibration matrices.", nameof(intrinsicViews));
            var reference = new View(workingPlane, imageSize, 4, nameof(workingPlane), cancellationToken);
            double[,] camera = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            var distortion = new double[5];
            string fitting = nameof(intrinsicViews);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                double nativeRms = Cv2.CalibrateCamera(board, pixels, imageSize, camera, distortion,
                    out Vec3d[] rotations, out Vec3d[] translations, CalibrationFlags.ZeroTangentDist | CalibrationFlags.FixK3,
                    new TermCriteria(CriteriaType.Count | CriteriaType.Eps, 100, 1e-12));
                cancellationToken.ThrowIfCancellationRequested();
                var principal = new Point2d(camera[0, 2], camera[1, 2]);
                var focal = new Point2d(camera[0, 0], camera[1, 1]);
                if (!Finite(nativeRms) || !Finite(principal.X) || !Finite(principal.Y) || !Finite(focal.X) || !Finite(focal.Y) ||
                    focal.X <= 0 || focal.Y <= 0 || camera[0, 1] != 0 || distortion.Any(d => !Finite(d)) ||
                    distortion.Skip(2).Any(d => d != 0) || rotations.Length != views.Length || translations.Length != views.Length)
                    throw new ArgumentException("The observations did not yield a finite two-coefficient camera model.", fitting);

                double k1 = distortion[0], k2 = distortion[1];
                (double reprojectionRms, double projectedRadius) = Reproject(views, rotations, translations, principal, focal,
                    k1, k2, pointCount, fitting, cancellationToken);
                double DistortedRadius(Point2d p) => Norm((p.X - principal.X) / focal.X, (p.Y - principal.Y) / focal.Y);
                double trainingRadius = views.Max(view => view.Pixels.Max(DistortedRadius));
                double radius = MaximumIdealRadius(trainingRadius, projectedRadius, k1, k2, fitting);
                PlanarRadialPixelFrame CreateLens(double maxRadius)
                {
                    try { return new PlanarRadialPixelFrame(imageSize, principal, focal, k1, k2, maxRadius); }
                    catch (ArgumentException error) { throw new ArgumentException("The fitted lens is unusable over the observed radius.", fitting, error); }
                }
                var lens = CreateLens(radius);

                CheckOrientations(views, lens, principal, focal, fitting, cancellationToken);
                CheckIntrinsicSensitivity(board, camera, distortion, rotations, translations, (int)pointCount, fitting, cancellationToken);
                fitting = nameof(workingPlane);
                double workingRadius = reference.Pixels.Max(DistortedRadius);
                if (workingRadius > trainingRadius)
                {
                    radius = MaximumIdealRadius(workingRadius, projectedRadius, k1, k2, fitting);
                    lens = CreateLens(radius);
                }
                var ideal = IdealPoints(reference, lens, fitting, cancellationToken);
                double[,] inverse = FitHomography(reference.Board, ideal, fitting, invert: true, cancellationToken);
                var homography = RestoreUnits(inverse, reference.Board, ideal);
                PlanarPixelCalibration calibration;
                try { calibration = new PlanarPixelCalibration(lens, homography, reference.Pixels); }
                catch (ArgumentException error) { throw new ArgumentException("The working plane has no usable projective mapping.", fitting, error); }
                double planeError = 0;
                for (int i = 0; i < reference.Pixels.Length; i++)
                {
                    if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    if (calibration.MapToMillimeters(reference.Pixels[i], out var mapped) != PlanarCalibrationStatus.Measured)
                        throw new ArgumentException("A working-plane fit site cannot be mapped by the calibration.", fitting);
                    double dx = mapped.Value.X - reference.Physical[i].X, dy = mapped.Value.Y - reference.Physical[i].Y;
                    planeError += dx * dx + dy * dy;
                }
                if (!Finite(planeError)) throw new ArgumentException("The working-plane residual cannot be represented in millimeters.", fitting);
                cancellationToken.ThrowIfCancellationRequested();
                return new PlanarCalibrationTeachingResult(calibration, principal, focal, k1, k2, radius, homography,
                    reprojectionRms, Math.Sqrt(planeError / reference.Pixels.Length), views.Length, pointCount, reference.Pixels.Length);
            }
            catch (OpenCVException error)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new ArgumentException("OpenCV could not fit a calibration from these correspondences.", fitting, error);
            }
        }

        private static (double Rms, double MaximumIdealRadius) Reproject(View[] views, Vec3d[] rotations,
            Vec3d[] translations, Point2d principal, Point2d focal, double k1, double k2, long count,
            string parameter, CancellationToken token)
        {
            double squaredError = 0, maximumR2 = 0;
            for (int v = 0; v < views.Length; v++)
            {
                token.ThrowIfCancellationRequested();
                Vec3d r = rotations[v], t = translations[v];
                Cv2.Rodrigues(new[] { r.Item0, r.Item1, r.Item2 }, out double[,] rotation, out _);
                View view = views[v];
                for (int i = 0; i < view.Pixels.Length; i++)
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    Point2d p = view.Board.Points[i];
                    double z = rotation[2, 0] * p.X + rotation[2, 1] * p.Y + t.Item2;
                    if (!(z > 0 && Finite(z))) throw new ArgumentException("The fitted camera puts a board site at or behind the camera.", parameter);
                    double x = (rotation[0, 0] * p.X + rotation[0, 1] * p.Y + t.Item0) / z;
                    double y = (rotation[1, 0] * p.X + rotation[1, 1] * p.Y + t.Item1) / z;
                    double r2 = x * x + y * y;
                    double scale = 1 + r2 * (k1 + r2 * k2);
                    double dx = focal.X * (x * scale) + principal.X - view.Pixels[i].X;
                    double dy = focal.Y * (y * scale) + principal.Y - view.Pixels[i].Y;
                    squaredError += dx * dx + dy * dy;
                    maximumR2 = Math.Max(maximumR2, r2);
                }
            }
            if (!Finite(squaredError)) throw new ArgumentException("Reprojection in the original image is unrepresentable.", parameter);
            return (Math.Sqrt(squaredError / count), Math.Sqrt(maximumR2));
        }

        private static void CheckIntrinsicSensitivity(Point3f[][] board, double[,] camera, double[] distortion,
            Vec3d[] rotations, Vec3d[] translations, int count, string parameter, CancellationToken token)
        {
            const int dimensions = 6;
            var sensitivity = new double[2 * count, dimensions];
            var columnSquares = new double[dimensions];
            int offset = 0;
            for (int v = 0; v < board.Length; v++)
            {
                token.ThrowIfCancellationRequested();
                Vec3d rotation = rotations[v], translation = translations[v];
                Cv2.ProjectPoints(board[v], new[] { rotation.Item0, rotation.Item1, rotation.Item2 },
                    new[] { translation.Item0, translation.Item1, translation.Item2 }, camera, distortion, out _, out double[,] jacobian);
                token.ThrowIfCancellationRequested();
                int rows = 2 * board[v].Length;
                if (jacobian.GetLength(0) != rows || jacobian.GetLength(1) < 2 * dimensions)
                    throw new ArgumentException("The native projection did not provide the required calibration derivatives.", parameter);

                // OpenCV orders the derivative columns as pose, fx/fy, cx/cy, k1/k2, then fixed distortion terms.
                var pose = new double[rows, dimensions];
                var intrinsics = new double[rows, dimensions];
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < dimensions; c++)
                    {
                        pose[r, c] = jacobian[r, c];
                        intrinsics[r, c] = jacobian[r, c + dimensions];
                        if (!Finite(pose[r, c]) || !Finite(intrinsics[r, c]))
                            throw new ArgumentException("The fit produced unrepresentable calibration derivatives.", parameter);
                    }

                // Remove the portion of each intrinsic derivative that a change in this view's pose can explain.
                using (var poseMatrix = Mat.FromArray(pose))
                using (var intrinsicMatrix = Mat.FromArray(intrinsics))
                using (var coefficients = new Mat())
                {
                    if (!Cv2.Solve(poseMatrix, intrinsicMatrix, coefficients, DecompTypes.SVD))
                        throw new ArgumentException("The observations do not determine a usable pose adjustment.", parameter);
                    var projection = new double[dimensions, dimensions];
                    for (int k = 0; k < dimensions; k++)
                        for (int c = 0; c < dimensions; c++) projection[k, c] = coefficients.At<double>(k, c);
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < dimensions; c++)
                        {
                            double observation = intrinsics[r, c], unexplained = observation;
                            columnSquares[c] += observation * observation;
                            for (int k = 0; k < dimensions; k++) unexplained -= pose[r, k] * projection[k, c];
                            sensitivity[offset + r, c] = unexplained;
                        }
                }
                offset += rows;
            }
            for (int c = 0; c < dimensions; c++)
            {
                double originalNorm = Math.Sqrt(columnSquares[c]);
                if (!(Finite(originalNorm) && originalNorm > 0))
                    throw new ArgumentException("The observations do not constrain all six camera parameters.", parameter);
                for (int r = 0; r < offset; r++) sensitivity[r, c] /= originalNorm;
            }
            double[] singular = SingularValues(sensitivity, token);
            if (!(singular[dimensions - 1] >= MinimumIntrinsicSensitivity))
                throw new ArgumentException("The views do not independently constrain all six camera parameters. Vary the tilt and radial coverage.", parameter);
        }

        private static double MaximumIdealRadius(double distortedRadius, double projectedRadius, double k1, double k2, string parameter)
        {
            // Find the first stationary point of the radial curve, if any. Its derivative is 1 + a*r² + b*r⁴.
            double a = 3 * k1, b = 5 * k2, discriminant = a * a - 4 * b;
            if (!Finite(discriminant)) throw new ArgumentException("The fitted radial range is unrepresentable.", parameter);
            double limit = double.PositiveInfinity;
            if (discriminant >= 0 && (a < 0 || b < 0))
            {
                double root = Math.Sqrt(discriminant);
                double squaredLimit = a < 0 ? 2 / (root - a) : -(a + root) / (2 * b);
                limit = Math.Sqrt(squaredLimit) * (1 - 1e-5);
            }
            double target = distortedRadius * (1 + 1e-12);
            if (!(target > 0 && Finite(target)) || projectedRadius >= limit)
                throw new ArgumentException("The fitted radial curve does not cover the observed radius on an increasing branch.", parameter);
            double radius = Math.Min(limit, Math.Max(projectedRadius, target));
            while (Finite(radius))
            {
                double r2 = radius * radius;
                double forward = radius * (1 + r2 * (k1 + r2 * k2));
                if (Finite(forward) && forward >= target) return radius;
                if (radius == limit || !Finite(forward)) break;
                radius = Math.Min(limit, 2 * radius);
            }
            throw new ArgumentException("The fitted radial curve does not cover the observed radius on an increasing branch.", parameter);
        }

        private static void CheckOrientations(View[] views, PlanarRadialPixelFrame lens, Point2d principal, Point2d focal,
            string parameter, CancellationToken token)
        {
            var normals = new (double X, double Y, double Z)[views.Length];
            var constraints = new double[2 * views.Length, 5];
            for (int v = 0; v < views.Length; v++)
            {
                var ideal = IdealPoints(views[v], lens, parameter, token);
                double[,] h = FitHomography(views[v].Board, ideal, parameter, invert: false, token);
                (double X, double Y, double Z) Column(int j) => (
                    (ideal.Scale * h[0, j] + (ideal.Center.X - principal.X) * h[2, j]) / focal.X,
                    (ideal.Scale * h[1, j] + (ideal.Center.Y - principal.Y) * h[2, j]) / focal.Y, h[2, j]);
                var first = Column(0);
                var second = Column(1);
                double scale = Math.Sqrt((Dot(first, first) + Dot(second, second)) / 2);
                if (!(Finite(scale) && scale > 0)) throw new ArgumentException("Unrepresentable plane orientation.", parameter);
                first = (first.X / scale, first.Y / scale, first.Z / scale);
                second = (second.X / scale, second.Y / scale, second.Z / scale);
                var cross = Cross(first, second);
                double length = Math.Sqrt(Dot(cross, cross));
                if (!(length > MinimumProjectiveRankRatio)) throw new ArgumentException("Unrepresentable plane orientation.", parameter);
                normals[v] = (cross.X / length, cross.Y / length, cross.Z / length);

                // The first two homography columns must be orthogonal and of equal length under the image of the absolute conic.
                // With zero skew its off-diagonal XY entry is zero. Four independent constraints determine the other five entries up to scale.
                double[] orthogonal = ConicTerms(first, second), a = ConicTerms(first, first), b = ConicTerms(second, second);
                for (int j = 0; j < 5; j++)
                {
                    constraints[2 * v, j] = orthogonal[j];
                    constraints[2 * v + 1, j] = .5 * (a[j] - b[j]);
                }
            }
            double[] singular = SingularValues(constraints, token);
            if (!(singular[3] >= MinimumIntrinsicRankRatio * singular[0] && singular[3] > 4 * singular[4]))
                throw new ArgumentException("Intrinsic view orientations do not sufficiently constrain one camera model. Capture different board tilts.", parameter);
            if (!HasThreeDistinctTilts(normals, token))
                throw new ArgumentException("Capture at least three distinguishable board tilts for the intrinsic fit.", parameter);
        }

        private static bool HasThreeDistinctTilts((double X, double Y, double Z)[] normals, CancellationToken token)
        {
            bool Apart(int a, int b) => Math.Abs(Dot(normals[a], normals[b])) < DistinctTiltCosine;
            for (int i = 0; i < normals.Length - 2; i++)
            {
                token.ThrowIfCancellationRequested();
                for (int j = i + 1; j < normals.Length - 1; j++)
                    if (Apart(i, j))
                        for (int k = j + 1; k < normals.Length; k++)
                            if (Apart(i, k) && Apart(j, k)) return true;
            }
            return false;
        }

        private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        private static double[] ConicTerms((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            new[] { a.X * b.X, a.Y * b.Y, a.X * b.Z + a.Z * b.X, a.Y * b.Z + a.Z * b.Y, a.Z * b.Z };

        private static PlanePoints IdealPoints(View view, PlanarRadialPixelFrame lens, string parameter, CancellationToken token)
        {
            var ideal = new Point2d[view.Pixels.Length];
            for (int i = 0; i < ideal.Length; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                if (!lens.TryUndistort(view.Pixels[i], out ideal[i]))
                    throw new ArgumentException("An observation cannot be inverted on the fitted radial branch.", parameter);
            }
            return new PlanePoints(ideal, parameter);
        }

        private static double[,] FitHomography(PlanePoints board, PlanePoints image, string parameter,
            bool invert, CancellationToken token)
        {
            var design = new double[2 * board.Points.Length, 9];
            for (int i = 0; i < board.Points.Length; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                Point2d p = board.Points[i], q = image.Points[i];
                int row = 2 * i;
                design[row, 0] = design[row + 1, 3] = p.X;
                design[row, 1] = design[row + 1, 4] = p.Y;
                design[row, 2] = design[row + 1, 5] = 1;
                design[row, 6] = -q.X * p.X;
                design[row, 7] = -q.X * p.Y;
                design[row, 8] = -q.X;
                design[row + 1, 6] = -q.Y * p.X;
                design[row + 1, 7] = -q.Y * p.Y;
                design[row + 1, 8] = -q.Y;
            }
            double[] singular = SingularValues(design, token);
            if (!(singular[7] > MinimumProjectiveRankRatio * singular[0]) ||
                (singular.Length == 9 && singular[7] <= 4 * singular[8]))
                throw new ArgumentException("The correspondences do not determine a well-conditioned planar homography.", parameter);

            token.ThrowIfCancellationRequested();
            using (var fit = Cv2.FindHomography(board.Points, image.Points, HomographyMethods.None))
            {
                token.ThrowIfCancellationRequested();
                if (fit.Rows != 3 || fit.Cols != 3) throw new ArgumentException("A planar homography could not be fitted.", parameter);
                double h20 = fit.At<double>(2, 0), h21 = fit.At<double>(2, 1), h22 = fit.At<double>(2, 2);
                int sign = 0;
                foreach (Point2d p in board.Points)
                {
                    double x = h20 * p.X, y = h21 * p.Y, w = x + y + h22;
                    if (!Finite(w) || Math.Abs(w) <= 1e-8 * (Math.Abs(x) + Math.Abs(y) + Math.Abs(h22)) ||
                        (sign != 0 && (w > 0) != (sign > 0)))
                        throw new ArgumentException("The fitted homography crosses a projective horizon in the observed plane.", parameter);
                    sign = w > 0 ? 1 : -1;
                }
                if (!invert) return ReadHomography(fit, parameter);
                using (var inverse = new Mat())
                {
                    if (Cv2.Invert(fit, inverse, DecompTypes.LU) == 0) throw new ArgumentException("Singular working-plane homography.", parameter);
                    return ReadHomography(inverse, parameter);
                }
            }
        }

        private static double[] SingularValues(double[,] values, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var input = Mat.FromArray(values))
            using (var w = new Mat())
            using (var u = new Mat())
            using (var vt = new Mat())
            {
                Cv2.SVDecomp(input, w, u, vt, SVD.Flags.NoUV);
                token.ThrowIfCancellationRequested();
                return Enumerable.Range(0, w.Rows).Select(i => w.At<double>(i, 0)).ToArray();
            }
        }

        private static double[,] ReadHomography(Mat h, string parameter)
        {
            var values = new double[3, 3];
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                {
                    values[r, c] = h.At<double>(r, c);
                    if (!Finite(values[r, c])) throw new ArgumentException("The fitted homography is non-finite.", parameter);
                }
            return values;
        }

        private static double[] RestoreUnits(double[,] inverse, PlanePoints board, PlanePoints image)
        {
            // Compose the inverse image normalization on the right, then restore the board's millimeter axes on the left.
            for (int r = 0; r < 3; r++)
                inverse[r, 2] = image.Scale * inverse[r, 2] - image.Center.X * inverse[r, 0] - image.Center.Y * inverse[r, 1];
            var h = new double[9];
            for (int c = 0; c < 3; c++)
            {
                h[c] = board.Scale * inverse[0, c] + board.Center.X * inverse[2, c];
                h[3 + c] = board.Scale * inverse[1, c] + board.Center.Y * inverse[2, c];
                h[6 + c] = inverse[2, c];
            }
            return h;
        }

        private sealed class View
        {
            internal View(IReadOnlyList<PlanarCalibrationCorrespondence> points, Size imageSize, int minimum, string parameter, CancellationToken token)
            {
                if (points == null || points.Count < minimum)
                    throw new ArgumentException($"Each view needs at least {minimum} correspondences.", parameter);
                Physical = new Point2d[points.Count];
                Pixels = new Point2d[points.Count];
                for (int i = 0; i < Physical.Length; i++)
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    var pair = points[i];
                    Point2d p = Physical[i] = pair.BoardPointMm, q = Pixels[i] = pair.DistortedPixel;
                    if (!Finite(p.X) || !Finite(p.Y) || !Finite(q.X) || !Finite(q.Y) ||
                        q.X < 0 || q.Y < 0 || q.X >= imageSize.Width || q.Y >= imageSize.Height)
                        throw new ArgumentException("Each correspondence needs a finite board site and a finite in-frame original pixel center.", parameter);
                }
                Board = new PlanePoints(Physical, parameter);
                _ = new PlanePoints(Pixels, parameter);
            }

            internal Point2d[] Physical { get; }
            internal Point2d[] Pixels { get; }
            internal PlanePoints Board { get; }
        }

        private sealed class PlanePoints
        {
            internal PlanePoints(Point2d[] input, string parameter)
            {
                double minX = input.Min(p => p.X), minY = input.Min(p => p.Y);
                double extentX = input.Max(p => p.X) - minX, extentY = input.Max(p => p.Y) - minY;
                Scale = Math.Max(extentX, extentY);
                Center = new Point2d(minX + .5 * extentX, minY + .5 * extentY);
                if (!(Finite(Scale) && Scale > 0)) throw new ArgumentException("Point extent is zero or unrepresentable.", parameter);
                Points = input.Select(p => new Point2d((p.X - Center.X) / Scale, (p.Y - Center.Y) / Scale)).ToArray();
                double cx = Points.Average(p => p.X), cy = Points.Average(p => p.Y), xx = 0, yy = 0, xy = 0;
                var unique = new HashSet<Point2f>();
                foreach (Point2d p in Points)
                {
                    if (!unique.Add(new Point2f((float)p.X, (float)p.Y)))
                        throw new ArgumentException("Each view needs distinct sites at the native fitting precision.", parameter);
                    double x = p.X - cx, y = p.Y - cy;
                    xx += x * x;
                    yy += y * y;
                    xy += x * y;
                }
                double trace = xx + yy;
                if (!(xx * yy - xy * xy > MinimumPlanarSpreadRatioSquared * trace * trace))
                    throw new ArgumentException("Each view needs well-spread, non-collinear points.", parameter);
            }

            internal Point2d[] Points { get; }
            internal Point2d Center { get; }
            internal double Scale { get; }
        }
    }
}
