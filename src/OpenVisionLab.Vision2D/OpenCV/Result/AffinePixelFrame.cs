using System;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>A declared rectified pixel extent and its local-to-source affine mapping. No calibration is estimated.</summary>
    public sealed class AffinePixelFrame
    {
        internal AffineSamplingBasis Basis { get; }
        public Size LocalImageSize { get; }
        public Point2d ImageOrigin => Basis.Origin;
        public Point2d ImageXAxis => Basis.XAxis;
        public Point2d ImageYAxis => Basis.YAxis;
        public bool IsReflected => Basis.Reflected;

        public AffinePixelFrame(Size localImageSize, Point2d imageOrigin, Point2d imageXAxis, Point2d imageYAxis)
        {
            if (localImageSize.Width <= 0 || localImageSize.Height <= 0) throw new ArgumentOutOfRangeException(nameof(localImageSize));
            Basis = new AffineSamplingBasis(imageOrigin, imageXAxis, imageYAxis);
            LocalImageSize = localImageSize;
        }

        /// <summary>Maps a local coordinate to source pixels. This does not test image coverage.</summary>
        public Point2d MapToSource(Point2d local)
        {
            if (!AffineSamplingBasis.Finite(local.X) || !AffineSamplingBasis.Finite(local.Y))
                throw new ArgumentOutOfRangeException(nameof(local));
            var p = Basis.Map(local.X, local.Y);
            if (!AffineSamplingBasis.Finite(p.X) || !AffineSamplingBasis.Finite(p.Y))
                throw new ArgumentOutOfRangeException(nameof(local), "Source coordinate is unrepresentable.");
            return p;
        }

        /// <summary>Maps a finite source-image position to local pixels. Image coverage is independent of coordinate conversion.</summary>
        public Point2d MapToLocal(Point2d source)
        {
            if (!AffineSamplingBasis.Finite(source.X) || !AffineSamplingBasis.Finite(source.Y))
                throw new ArgumentOutOfRangeException(nameof(source));
            double x=source.X-ImageOrigin.X, y=source.Y-ImageOrigin.Y;
            if (AffineSamplingBasis.Finite(x) && AffineSamplingBasis.Finite(y)) return MapVectorToLocal(new Point2d(x,y));
            var p=Basis.InverseVector(.5*source.X-.5*ImageOrigin.X,.5*source.Y-.5*ImageOrigin.Y);
            return Representable(new Point2d(2*p.X,2*p.Y),nameof(source));
        }

        /// <summary>Maps a displacement without translation, including handedness and unequal axis scales.</summary>
        public Point2d MapVectorToLocal(Point2d sourceVector)
        {
            if (!AffineSamplingBasis.Finite(sourceVector.X) || !AffineSamplingBasis.Finite(sourceVector.Y))
                throw new ArgumentOutOfRangeException(nameof(sourceVector));
            return Representable(Basis.InverseVector(sourceVector.X,sourceVector.Y),nameof(sourceVector));
        }

        /// <summary>Largest local displacement for a source displacement inside the supplied Euclidean radius, in local pixels.</summary>
        public double MapRadiusBoundToLocal(double sourceRadiusPx)
        {
            if (!(sourceRadiusPx>=0 && AffineSamplingBasis.Finite(sourceRadiusPx))) throw new ArgumentOutOfRangeException(nameof(sourceRadiusPx));
            double value=Basis.InverseRadius(sourceRadiusPx);
            if (!AffineSamplingBasis.Finite(value)) throw new ArgumentOutOfRangeException(nameof(sourceRadiusPx),"Local bound is unrepresentable.");
            return value;
        }

        /// <summary>Copies an entirely observed local tile to a new caller-owned Gray8 matrix. Each local
        /// pixel center requires all four source neighbors and is bilinearly sampled and rounded to the nearest
        /// byte. Returns false and null if local or source coverage is incomplete. No border value is synthesized.</summary>
        public bool TrySampleTile(Mat source,Rect localTile,out Mat sampled,CancellationToken cancellationToken=default)
        {
            sampled=null;
            if (source==null) throw new ArgumentNullException(nameof(source));
            if (source.IsDisposed || source.Empty() || source.Type()!=MatType.CV_8UC1)
                throw new ArgumentException("Expected a nonempty Gray8 source.",nameof(source));
            long count=(long)localTile.Width*localTile.Height;
            if (localTile.Width<=0 || localTile.Height<=0 || count>64L*1024*1024)
                throw new ArgumentOutOfRangeException(nameof(localTile),"Expected a positive tile of at most 64 MiB.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!ContainsTile(localTile)) return false;
            byte[] bytes=new byte[(int)count];
            if (!TryCopyObservedTile(source,localTile,bytes,cancellationToken)) return false;
            Mat tile=new Mat(localTile.Height,localTile.Width,MatType.CV_8UC1);
            try
            {
                Marshal.Copy(bytes,0,tile.Data,bytes.Length);
                cancellationToken.ThrowIfCancellationRequested();
                sampled=tile;tile=null;
                return true;
            }
            finally { tile?.Dispose(); }
        }

        private bool ContainsTile(Rect tile) => tile.X>=0 && tile.Y>=0 && (long)tile.X+tile.Width<=LocalImageSize.Width &&
            (long)tile.Y+tile.Height<=LocalImageSize.Height;

        internal bool TryCopyObservedTile(Mat source,Rect tile,byte[] values,CancellationToken token)
        {
            if (!ContainsTile(tile)) return false;
            var sampler=new Gray8BilinearSampler(source);
            bool Read(int x,int y,out double value)
            {
                Point2d p=Basis.Map(x,y);
                return sampler.TrySample(p.X,p.Y,out value);
            }
            if (!Read(tile.X,tile.Y,out _) || !Read(tile.Right-1,tile.Y,out _) ||
                !Read(tile.X,tile.Bottom-1,out _) || !Read(tile.Right-1,tile.Bottom-1,out _)) return false;
            for (int y=0;y<tile.Height;y++)
            for (int x=0;x<tile.Width;x++)
            {
                if ((x&255)==0) token.ThrowIfCancellationRequested();
                if (!Read(tile.X+x,tile.Y+y,out double value)) return false;
                values[y*tile.Width+x]=(byte)Math.Round(value);
            }
            return true;
        }

        private static Point2d Representable(Point2d point,string argument)
        {
            if (!AffineSamplingBasis.Finite(point.X) || !AffineSamplingBasis.Finite(point.Y))
                throw new ArgumentOutOfRangeException(argument,"Local coordinate is unrepresentable.");
            return point;
        }
    }
}
