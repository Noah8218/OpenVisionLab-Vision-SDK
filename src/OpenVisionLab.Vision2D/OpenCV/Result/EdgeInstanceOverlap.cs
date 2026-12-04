using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Cross-ROI duplicate policy for one learned template. Per-ROI search parameters remain unchanged.</summary>
    public sealed class EdgeInstanceOverlap
    {
        public EdgeInstanceOverlap(double supportRadiusPx, double minimumSharedFraction, double maximumAngleDifferenceDegrees,
            double minimumAlignedCosine, double minimumMagnitude)
        {
            if (!(supportRadiusPx > 0) || double.IsInfinity(supportRadiusPx)) throw new ArgumentOutOfRangeException(nameof(supportRadiusPx));
            if (!(minimumSharedFraction > 0 && minimumSharedFraction <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumSharedFraction));
            if (!(maximumAngleDifferenceDegrees >= 0 && maximumAngleDifferenceDegrees <= 180)) throw new ArgumentOutOfRangeException(nameof(maximumAngleDifferenceDegrees));
            if (!(minimumAlignedCosine >= -1 && minimumAlignedCosine <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumAlignedCosine));
            if (!(minimumMagnitude >= 0 && minimumMagnitude <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumMagnitude));
            SupportRadiusPx = supportRadiusPx;
            MinimumSharedFraction = minimumSharedFraction;
            MaximumAngleDifferenceDegrees = maximumAngleDifferenceDegrees;
            MinimumAlignedCosine = minimumAlignedCosine;
            MinimumMagnitude = minimumMagnitude;
        }
        public double SupportRadiusPx { get; }
        public double MinimumSharedFraction { get; }
        public double MaximumAngleDifferenceDegrees { get; }
        public double MinimumAlignedCosine { get; }
        public double MinimumMagnitude { get; }

        internal Point2d[] SupportedPoints(EdgeFeatureSupportEvidence evidence) =>
            evidence.Points.Where(p => p.MeetsSupportThresholds(MinimumAlignedCosine, MinimumMagnitude)).Select(p => p.SourcePoint).ToArray();

        internal bool Duplicate(double angle, Point2d[] a, double otherAngle, Point2d[] b, System.Threading.CancellationToken token)
        {
            if (Math.Abs(Math.IEEERemainder(angle - otherAngle,360)) > MaximumAngleDifferenceDegrees || a.Length==0 || b.Length==0) return false;
            return SharesEnough(a,b,token) && SharesEnough(b,a,token);
        }

        private bool SharesEnough(Point2d[] source, Point2d[] other, System.Threading.CancellationToken token)
        {
            // Sorted X bounds prune the distance tests even when the two bounding boxes overlap.
            Array.Sort(other, (x,y) => x.X.CompareTo(y.X));
            int shared=0;
            foreach (Point2d p in source)
            {
                token.ThrowIfCancellationRequested();
                int low=0, high=other.Length;
                while (low<high) { int mid=low+(high-low)/2; if(other[mid].X < p.X-SupportRadiusPx) low=mid+1; else high=mid; }
                for(int i=low; i<other.Length && other[i].X <= p.X+SupportRadiusPx; i++)
                    if(p.DistanceTo(other[i]) <= SupportRadiusPx) { shared++; break; }
            }
            return (double)shared/source.Length >= MinimumSharedFraction;
        }
    }
}
