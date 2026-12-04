using System;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Components
{
    // The owner validates Gray8 type and holds the matrix unchanged for the synchronous scan.
    internal readonly struct Gray8BilinearSampler
    {
        private readonly Mat source;
        private readonly int width;
        private readonly int height;
        private readonly Size localExtent;
        private readonly AffineSamplingBasis basis;

        internal Gray8BilinearSampler(Mat source) : this(source, default, null) { }

        internal Gray8BilinearSampler(Mat source, Size localExtent, AffineSamplingBasis basis)
        {
            this.source = source;
            width = source.Width;
            height = source.Height;
            this.localExtent = localExtent;
            this.basis = basis;
        }

        internal bool TrySample(double x, double y, out double sample)
        {
            sample = 0;
            if (basis != null)
            {
                if (!(x >= 0 && y >= 0 && x <= localExtent.Width-1 && y <= localExtent.Height-1)) return false;
                Point2d p = basis.Map(x,y);
                x = p.X; y = p.Y;
            }
            if (!(x >= 0 && y >= 0 && x < width - 1 && y < height - 1)) return false;
            int left = (int)Math.Floor(x), top = (int)Math.Floor(y);
            double dx = x - left, dy = y - top;
            sample = (1 - dy) * ((1 - dx) * source.At<byte>(top, left) + dx * source.At<byte>(top, left + 1))
                + dy * ((1 - dx) * source.At<byte>(top + 1, left) + dx * source.At<byte>(top + 1, left + 1));
            return true;
        }
    }
}
