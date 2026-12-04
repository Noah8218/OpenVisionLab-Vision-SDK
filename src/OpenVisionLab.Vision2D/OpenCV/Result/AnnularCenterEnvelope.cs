using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Attained angular-mean extrema on a shared source-center translation rectangle, to floating-point precision.</summary>
    public sealed class AnnularDirectionRange
    {
        internal AnnularDirectionRange(double minimum,double maximum,Point2d minimumOffset,Point2d maximumOffset,int corners)
        { Minimum=minimum;Maximum=maximum;MinimumOffset=minimumOffset;MaximumOffset=maximumOffset;PartitionCorners=corners; }
        public double Minimum { get; }
        public double Maximum { get; }
        public Point2d MinimumOffset { get; }
        public Point2d MaximumOffset { get; }
        public int PartitionCorners { get; }
    }

    /// <summary>Angular-mean sensitivity to a shared camera-pixel translation of the nominal annulus.
    /// Different directions can reach their extrema at different translations.</summary>
    public sealed class AnnularCenterEnvelope
    {
        private AnnularCenterEnvelope(AnnularGrayProfile nominal,Point2d halfExtent,AnnularDirectionRange[] ranges,int[] supported)
        {
            Nominal=nominal;SourceHalfExtent=halfExtent;Directions=Array.AsReadOnly(ranges);
            FullySupportedRadii=Array.AsReadOnly(supported);Complete=ranges.All(x=>x!=null);
        }
        public AnnularGrayProfile Nominal { get; }
        public Point2d SourceHalfExtent { get; }
        /// <summary>Null for a direction with any radius missing four-neighbor support anywhere on the closed rectangle.</summary>
        public IReadOnlyList<AnnularDirectionRange> Directions { get; }
        public IReadOnlyList<int> FullySupportedRadii { get; }
        public bool Complete { get; }

        /// <summary>Samples local polar bearings in the supplied source basis and translates them by (dx,dy) in
        /// [-halfExtent.X,+halfExtent.X] × [-halfExtent.Y,+halfExtent.Y] source pixels. A reflected sampling basis
        /// does not reflect the reported source translations. The caller retains the Gray8 image throughout the call.</summary>
        /// <remarks>The mean across all declared radii is piecewise bilinear over the common translation. Every source
        /// grid crossing of every radius contributes to its cell partition. Within each cell the extrema occur at corners.
        /// Work is bounded to 64 million knot insertions and individual corner samples per call.</remarks>
        public static AnnularCenterEnvelope Evaluate(Mat source,Point2d center,Point2d imageXAxis,Point2d imageYAxis,
            IReadOnlyList<double> radiiPx,int directionCount,Point2d halfExtent,double startDegrees=0,CancellationToken cancellationToken=default)
        {
            if(!(halfExtent.X>=0 && halfExtent.X<double.PositiveInfinity && halfExtent.Y>=0 && halfExtent.Y<double.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(halfExtent));
            var nominal=AnnularGrayProfile.SampleAffine(source,center,imageXAxis,imageYAxis,radiiPx,directionCount,startDegrees,cancellationToken);
            var basis=new AffineSamplingBasis(center,imageXAxis,imageYAxis);
            var sampler=new Gray8BilinearSampler(source);
            var ranges=new AnnularDirectionRange[directionCount];
            var covered=new int[directionCount];
            var probes=new Point2d[nominal.RadiiPx.Count];
            long budget=64000000;
            void Spend(long count)
            {
                if(count>budget)throw new ArgumentOutOfRangeException(nameof(halfExtent),"Translation partition exceeds the bounded probe budget.");
                budget-=count;
            }
            for(int i=0;i<directionCount;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var direction=AnnularGrayProfile.Direction(basis,(nominal.StartDegrees+i*360.0/directionCount)%360);
                for(int j=0;j<probes.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    var p=basis.Along(nominal.RadiiPx[j],direction);
                    probes[j]=p;
                    if(p.X-halfExtent.X>=0 && p.X+halfExtent.X<source.Width-1 &&
                        p.Y-halfExtent.Y>=0 && p.Y+halfExtent.Y<source.Height-1)covered[i]++;
                }
                if(covered[i]!=probes.Length)continue;
                var xs=Knots(true,halfExtent.X);
                var ys=Knots(false,halfExtent.Y);
                // Check the budget before multiplying by the radius count to avoid overflow.
                long corners=(long)xs.Count*ys.Count;
                if(corners>budget/probes.Length)throw new ArgumentOutOfRangeException(nameof(halfExtent),"Translation partition exceeds the bounded probe budget.");
                Spend(corners*probes.Length);
                double min=double.PositiveInfinity,max=double.NegativeInfinity;
                Point2d minAt=default,maxAt=default;
                foreach(double y in ys)
                foreach(double x in xs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    double sum=0;
                    for(int j=0;j<probes.Length;j++)
                    {
                        if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                        if(!sampler.TrySample(probes[j].X+x,probes[j].Y+y,out double v))
                            throw new InvalidOperationException("Supported translation lost a source footprint.");
                        sum+=v;
                    }
                    double mean=sum/probes.Length;
                    if(mean<min){min=mean;minAt=new Point2d(x,y);}
                    if(mean>max){max=mean;maxAt=new Point2d(x,y);}
                }
                ranges[i]=new AnnularDirectionRange(min,max,minAt,maxAt,(int)corners);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new AnnularCenterEnvelope(nominal,halfExtent,ranges,covered);

            SortedSet<double> Knots(bool horizontal,double extent)
            {
                var values=new SortedSet<double>{-extent,extent};
                if(extent==0)return values;
                for(int j=0;j<probes.Length;j++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    double location=horizontal?probes[j].X:probes[j].Y;
                    int first=(int)Math.Ceiling(location-extent),last=(int)Math.Floor(location+extent);
                    Spend(Math.Max(0L,(long)last-first+1));
                    for(int line=first;line<=last;line++)
                    {
                        if((line&255)==0)cancellationToken.ThrowIfCancellationRequested();
                        double offset=line-location;
                        if(offset>-extent && offset<extent)values.Add(offset);
                    }
                }
                return values;
            }
        }
    }
}
