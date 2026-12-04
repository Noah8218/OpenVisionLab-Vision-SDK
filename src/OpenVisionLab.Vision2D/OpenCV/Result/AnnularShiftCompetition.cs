using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Components;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Compares two cyclic correlation numerators for a fixed reference while every observed source probe
    /// undergoes the same translation. The image is Gray8 and the source shift is expressed in camera pixels.</summary>
    public sealed class AnnularShiftCompetition
    {
        private AnnularShiftCompetition(string status,int h,int t,int missing,int rectangles,long samples,double guard,
            double? observed,Point2d? offset,double? upper)
        {
            Status=status;HypothesisIndex=h;CompetitorIndex=t;UnsupportedProbes=missing;EvaluatedRectangles=rectangles;
            EvaluatedPixelSamples=samples;RoundoffAllowance=guard;LargestSampledAdvantage=observed;SampledOffset=offset;UpperAdvantageBound=upper;
        }
        public string Status { get; }
        public int HypothesisIndex { get; }
        public int CompetitorIndex { get; }
        public int UnsupportedProbes { get; }
        public int EvaluatedRectangles { get; }
        public long EvaluatedPixelSamples { get; }
        public double RoundoffAllowance { get; }
        /// <summary>Largest directly evaluated competitor-minus-hypothesis dot difference divided by direction count,
        /// reference range and 255. Positive values beyond the roundoff allowance witness a reversal.</summary>
        public double? LargestSampledAdvantage { get; }
        public Point2d? SampledOffset { get; }
        /// <summary>Upper bound on the normalized difference throughout the complete translation domain.</summary>
        public double? UpperAdvantageBound { get; }

        private readonly struct Region
        {
            internal Region(double x0,double x1,double y0,double y1,double upper)
            { X0=x0;X1=x1;Y0=y0;Y1=y1;Upper=upper; }
            internal readonly double X0,X1,Y0,Y1,Upper;
        }

        /// <summary>Tests one distinct competitor. CompetitorExcluded needs a strictly negative domain upper bound;
        /// OvertakenAtCenter needs an attained strictly positive difference. Unresolved includes an exhausted
        /// rectangle or 64-million-sample budget. Other angle acceptance conditions are not evaluated.</summary>
        public static AnnularShiftCompetition Evaluate(Mat source,Point2d center,Point2d imageXAxis,Point2d imageYAxis,
            IReadOnlyList<double> radiiPx,IReadOnlyList<double> reference,int hypothesisShift,int competitorShift,
            Point2d sourceHalfExtent,int maximumRectangles,double startDegrees=0,CancellationToken cancellationToken=default)
        {
            if(reference==null)throw new ArgumentNullException(nameof(reference));
            if(maximumRectangles<1)throw new ArgumentOutOfRangeException(nameof(maximumRectangles));
            if(!(sourceHalfExtent.X>=0 && AffineSamplingBasis.Finite(sourceHalfExtent.X) &&
                sourceHalfExtent.Y>=0 && AffineSamplingBasis.Finite(sourceHalfExtent.Y)))throw new ArgumentOutOfRangeException(nameof(sourceHalfExtent));
            var nominal=AnnularGrayProfile.SampleAffine(source,center,imageXAxis,imageYAxis,radiiPx,reference.Count,startDegrees,cancellationToken);
            var basis=new AffineSamplingBasis(center,imageXAxis,imageYAxis);
            int n=nominal.AngularMean.Count,nr=nominal.RadiiPx.Count;
            int h=(hypothesisShift%n+n)%n,t=(competitorShift%n+n)%n;
            if(h==t)throw new ArgumentException("Hypothesis and competitor must be distinct cyclic bins.",nameof(competitorShift));
            var r=reference.ToArray();
            if(r.Any(v=>!(v>=0 && v<=255)))throw new ArgumentOutOfRangeException(nameof(reference),"Expected Gray8 reference levels.");
            var probes=new Point2d[n*nr];var weights=new double[n];
            int missing=0,rectangles=0;long samples=0;
            double guard=128*2.2204460492503131e-16*(1+source.Width+(double)source.Height+Math.Abs(center.X)+Math.Abs(center.Y)+probes.Length);
            double range=r.Max()-r.Min();
            double? best=null;Point2d? at=null;
            AnnularShiftCompetition Result(string status,double? upper)=>
                new AnnularShiftCompetition(status,h,t,missing,rectangles,samples,guard,best,at,upper);
            if(range==0)return Result("FlatReference",null);
            for(int i=0;i<n;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                weights[i]=((r[(i-t+n)%n]-r[(i-h+n)%n])/range)/(255.0*n*nr);
                var direction=AnnularGrayProfile.Direction(basis,(nominal.StartDegrees+i*360.0/n)%360);
                for(int j=0;j<nr;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    var p=basis.Along(nominal.RadiiPx[j],direction);
                    probes[i*nr+j]=p;
                    if(!(p.X-sourceHalfExtent.X>=0 && p.X+sourceHalfExtent.X<source.Width-1 &&
                        p.Y-sourceHalfExtent.Y>=0 && p.Y+sourceHalfExtent.Y<source.Height-1))missing++;
                }
            }
            if(missing>0)return Result("IncompleteSourceSupport",null);
            if(Enumerable.Range(0,n).All(i=>r[(i-t+n)%n]==r[(i-h+n)%n]))return Result("IdenticalReferenceShift",0);
            if(weights.All(w=>w==0))return Result("Unresolved",1);
            var sampler=new Gray8BilinearSampler(source);
            var pending=new Stack<Region>();
            pending.Push(new Region(-sourceHalfExtent.X,sourceHalfExtent.X,-sourceHalfExtent.Y,sourceHalfExtent.Y,1));
            double terminal=double.NegativeInfinity;
            double RemainingUpper(double current)=>pending.Aggregate(Math.Max(current,terminal),(v,s)=>Math.Max(v,s.Upper));
            while(pending.Count!=0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var box=pending.Pop();
                if(rectangles>=maximumRectangles)return Result("Unresolved",RemainingUpper(box.Upper));
                var scores=new double[4];
                if(!Estimate(box,probes,weights,nr,sampler,scores,ref samples,out double error,cancellationToken))
                    return Result("Unresolved",RemainingUpper(box.Upper));
                rectangles++;
                for(int k=0;k<4;k++)
                {
                    if(!best.HasValue || scores[k]>best.Value)
                    {
                        best=scores[k];
                        at=new Point2d((k&1)==0?box.X0:box.X1,k<2?box.Y0:box.Y1);
                    }
                }
                double bound=Math.Min(box.Upper,scores.Max()+error+guard);
                if(best>guard)return Result("OvertakenAtCenter",RemainingUpper(bound));
                if(bound<0){terminal=Math.Max(terminal,bound);continue;}
                if(box.X1-box.X0>=box.Y1-box.Y0)
                {
                    double mid=box.X0+(box.X1-box.X0)*.5;
                    if(mid==box.X0 || mid==box.X1){terminal=Math.Max(terminal,bound);continue;}
                    pending.Push(new Region(mid,box.X1,box.Y0,box.Y1,bound));
                    pending.Push(new Region(box.X0,mid,box.Y0,box.Y1,bound));
                }
                else
                {
                    double mid=box.Y0+(box.Y1-box.Y0)*.5;
                    if(mid==box.Y0 || mid==box.Y1){terminal=Math.Max(terminal,bound);continue;}
                    pending.Push(new Region(box.X0,box.X1,mid,box.Y1,bound));
                    pending.Push(new Region(box.X0,box.X1,box.Y0,mid,bound));
                }
            }
            return Result(terminal<0?"CompetitorExcluded":"Unresolved",terminal);
        }

        // The bilinear interpolation of the four whole-image dot scores cannot exceed their maximum.
        // Its error is a weighted sum of the individual probe interpolation errors. Each such error
        // is bilinear on the probe's own source-cell partition, so its maximum occurs at a vertex.
        private static bool Estimate(Region b,Point2d[] probes,double[] weights,int nr,Gray8BilinearSampler sampler,
            double[] scores,ref long samples,out double error,CancellationToken token)
        {
            error=0;
            for(int index=0;index<probes.Length;index++)
            {
                if((index&63)==0)token.ThrowIfCancellationRequested();
                double w=weights[index/nr];
                if(w==0)continue;
                var p=probes[index];
                double Value(double dx,double dy)
                {
                    if(!sampler.TrySample(p.X+dx,p.Y+dy,out double value))throw new InvalidOperationException("Missing source footprint.");
                    return value;
                }
                int xFirst=(int)Math.Floor(p.X+b.X0)+1,xLast=(int)Math.Ceiling(p.X+b.X1)-1;
                int yFirst=(int)Math.Floor(p.Y+b.Y0)+1,yLast=(int)Math.Ceiling(p.Y+b.Y1)-1;
                int nx=Math.Max(0,xLast-xFirst+1),ny=Math.Max(0,yLast-yFirst+1);
                long cost=(2L+nx)*(2L+ny);
                if(cost>64000000-samples)return false;
                samples+=cost;
                double v00=Value(b.X0,b.Y0),v10=Value(b.X1,b.Y0),v01=Value(b.X0,b.Y1),v11=Value(b.X1,b.Y1);
                scores[0]+=w*v00;scores[1]+=w*v10;scores[2]+=w*v01;scores[3]+=w*v11;
                if(nx==0 && ny==0)continue;
                double largest=0;
                for(int iy=0;iy<ny+2;iy++)
                {
                    token.ThrowIfCancellationRequested();
                    double y=iy==0?b.Y0:iy==ny+1?b.Y1:yFirst+iy-1-p.Y;
                    double fy=b.Y1==b.Y0?0:(y-b.Y0)/(b.Y1-b.Y0);
                    double left=(1-fy)*v00+fy*v01,right=(1-fy)*v10+fy*v11;
                    for(int ix=0;ix<nx+2;ix++)
                    {
                        if((ix&255)==0)token.ThrowIfCancellationRequested();
                        if((iy==0 || iy==ny+1) && (ix==0 || ix==nx+1))continue;
                        double x=ix==0?b.X0:ix==nx+1?b.X1:xFirst+ix-1-p.X;
                        double fx=b.X1==b.X0?0:(x-b.X0)/(b.X1-b.X0);
                        largest=Math.Max(largest,w*(Value(x,y)-((1-fx)*left+fx*right)));
                    }
                }
                error+=largest;
            }
            return true;
        }
    }
}
