using System;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Components
{
    // Local displacement axes are normalized together to keep the determinant and ray projections representable.
    internal sealed class AffineSamplingBasis
    {
        private readonly double scale, a, b, c, d, determinant;
        internal Point2d Origin { get; }
        internal Point2d XAxis { get; }
        internal Point2d YAxis { get; }
        internal bool Reflected { get; }

        internal AffineSamplingBasis(Point2d origin, Point2d xAxis, Point2d yAxis)
        {
            if (!Finite(origin.X) || !Finite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(origin));
            scale = Math.Max(Math.Max(Math.Abs(xAxis.X), Math.Abs(xAxis.Y)), Math.Max(Math.Abs(yAxis.X), Math.Abs(yAxis.Y)));
            if (!(scale > 0 && Finite(scale))) throw new ArgumentException("Expected two finite independent image axes.");
            a = xAxis.X / scale; b = yAxis.X / scale;
            c = xAxis.Y / scale; d = yAxis.Y / scale;
            determinant = a * d - b * c;
            if (!(Math.Abs(determinant) > 64 * 2.2204460492503131e-16 * (a*a + b*b + c*c + d*d)))
                throw new ArgumentException("Numerically degenerate local-to-image basis.");
            Origin = origin; XAxis = xAxis; YAxis = yAxis; Reflected = determinant < 0;
        }

        internal Point2d Direction(double dx, double dy) => new Point2d(a*dx + b*dy, c*dx + d*dy);

        internal Point2d Along(double distance, Point2d normalizedDirection)
        {
            double r = distance * scale;
            if (double.IsInfinity(r))
                return new Point2d(Origin.X + distance * normalizedDirection.X * scale, Origin.Y + distance * normalizedDirection.Y * scale);
            return new Point2d(Origin.X + r * normalizedDirection.X, Origin.Y + r * normalizedDirection.Y);
        }

        internal Point2d Map(double x, double y)
        {
            var p = Direction(x, y);
            if (Finite(p.X) && Finite(p.Y)) return new Point2d(Origin.X + scale*p.X, Origin.Y + scale*p.Y);
            double size = Math.Max(Math.Abs(x), Math.Abs(y));
            if (size == 0) return Origin;
            return Along(size, Direction(x/size, y/size));
        }

        internal Point2d InverseVector(double dx, double dy)
        {
            double magnitude = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (magnitude == 0) return new Point2d(0,0);
            double x=dx/magnitude, y=dy/magnitude;
            return new Point2d(ScaleInverse(magnitude,(d*x-b*y)/determinant),
                ScaleInverse(magnitude,(a*y-c*x)/determinant));
        }

        internal double InverseRadius(double radius)
        {
            // Product of singular values is |det|. Use sigma_max to obtain the inverse norm
            // without subtracting nearly equal eigenvalues in a highly anisotropic frame.
            double xx=a*a+c*c, yy=b*b+d*d, xy=a*b+c*d;
            double sigmaMax=Math.Sqrt(.5*(xx+yy+Math.Sqrt((xx-yy)*(xx-yy)+4*xy*xy)));
            return ScaleInverse(radius,sigmaMax/Math.Abs(determinant));
        }

        private double ScaleInverse(double magnitude,double factor)
        {
            if (magnitude==0 || factor==0) return 0;
            double ratio=magnitude/scale;
            if (Finite(ratio) && ratio!=0) return ratio*factor;
            double product=magnitude*factor;
            return Finite(product) && product!=0 ? product/scale : magnitude*(factor/scale);
        }

        internal static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
