using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Observed radial residuals within one caller-declared ring. Empty groups keep their input index.</summary>
    public sealed class ConcentricRingFit
    {
        internal ConcentricRingFit(int count,double? radius=null,double? rms=null,double? maximum=null)
        { PointCount=count;Radius=radius;RmsResidual=rms;MaximumResidual=maximum; }
        public int PointCount { get; }
        /// <summary>Root mean squared distance to the common center. A singleton supplies one distance and no center constraint.</summary>
        public double? Radius { get; }
        public double? RmsResidual { get; }
        public double? MaximumResidual { get; }
    }

    /// <summary>Algebraic least squares with a common two-dimensional center and an independent radius for each labelled ring.</summary>
    public sealed class ConcentricCircleFit
    {
        private ConcentricCircleFit(string status,Point2d? center,double? ratio,int constraints,ConcentricRingFit[] rings)
        { Status=status;Center=center;ConditionRatio=ratio;WithinRingConstraints=constraints;Rings=Array.AsReadOnly(rings); }
        public string Status { get; }
        public Point2d? Center { get; }
        /// <summary>Smallest to largest eigenvalue of the sum of within-ring coordinate scatter matrices.</summary>
        public double? ConditionRatio { get; }
        /// <summary>Sum of count minus one over nonempty rings, before solving the two center coordinates.</summary>
        public int WithinRingConstraints { get; }
        public IReadOnlyList<ConcentricRingFit> Rings { get; }

        /// <summary>Every point has equal weight. Within each declared ring the squared-distance intercept is eliminated
        /// by subtracting its group mean. A single usable ring or complementary partial rings can determine the center.
        /// Labels and physical concentricity are supplied by the caller. No outlier rejection or image search is performed.</summary>
        public static ConcentricCircleFit Evaluate(IReadOnlyList<IReadOnlyList<Point2d>> ringPoints,double conditioningEpsilon=1e-12,
            CancellationToken cancellationToken=default)
        {
            if(ringPoints==null)throw new ArgumentNullException(nameof(ringPoints));
            if(!(conditioningEpsilon>0 && conditioningEpsilon<1))throw new ArgumentOutOfRangeException(nameof(conditioningEpsilon));
            if(ringPoints.Count>4000000)throw new ArgumentOutOfRangeException(nameof(ringPoints));
            cancellationToken.ThrowIfCancellationRequested();
            var groups=new Point2d[ringPoints.Count][];
            var hasSpread=new bool[groups.Length];
            var empty=new ConcentricRingFit[groups.Length];
            int total=0,constraints=0;
            double minX=double.PositiveInfinity,minY=double.PositiveInfinity,maxX=double.NegativeInfinity,maxY=double.NegativeInfinity;
            for(int i=0;i<groups.Length;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group=ringPoints[i]??throw new ArgumentException("Expected point arrays for all rings.",nameof(ringPoints));
                if(group.Count>4000000-total)throw new ArgumentOutOfRangeException(nameof(ringPoints),"At most four million points are supported.");
                total+=group.Count;constraints+=Math.Max(0,group.Count-1);
                empty[i]=new ConcentricRingFit(group.Count);groups[i]=group.ToArray();
                double x0=double.PositiveInfinity,y0=double.PositiveInfinity,x1=double.NegativeInfinity,y1=double.NegativeInfinity;
                for(int j=0;j<groups[i].Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    var p=groups[i][j];
                    if(!Finite(p.X) || !Finite(p.Y))throw new ArgumentOutOfRangeException(nameof(ringPoints),"Expected finite coordinates.");
                    x0=Math.Min(x0,p.X);x1=Math.Max(x1,p.X);y0=Math.Min(y0,p.Y);y1=Math.Max(y1,p.Y);
                }
                if(x1>x0 || y1>y0)
                {
                    hasSpread[i]=true;
                    minX=Math.Min(minX,x0);maxX=Math.Max(maxX,x1);minY=Math.Min(minY,y0);maxY=Math.Max(maxY,y1);
                }
            }
            ConcentricCircleFit Fail(string reason,double? condition=null)=>new ConcentricCircleFit(reason,null,condition,constraints,empty);
            if(constraints<2)return Fail("InsufficientWithinRingGeometry");
            if(!hasSpread.Any(v=>v))return Fail("IllConditionedGeometry");
            double ox=minX*.5+maxX*.5,oy=minY*.5+maxY*.5;
            double scale=Math.Max(Math.Max(maxX-ox,ox-minX),Math.Max(maxY-oy,oy-minY));
            if(!(scale>0 && Finite(scale)))return Fail("IllConditionedGeometry");
            double xx=0,yy=0,xy=0,bx=0,by=0;
            for(int i=0;i<groups.Length;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(!hasSpread[i])continue;
                var group=groups[i];
                double mx=0,my=0,mq=0;
                for(int j=0;j<group.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    var p=new Point2d((group[j].X-ox)/scale,(group[j].Y-oy)/scale);
                    group[j]=p;mx+=p.X;my+=p.Y;mq+=p.X*p.X+p.Y*p.Y;
                }
                mx/=group.Length;my/=group.Length;mq/=group.Length;
                for(int j=0;j<group.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    var p=group[j];
                    double u=p.X-mx,v=p.Y-my,q=p.X*p.X+p.Y*p.Y-mq;
                    xx+=u*u;yy+=v*v;xy+=u*v;bx+=u*q;by+=v*q;
                }
            }
            double largest=.5*(xx+yy+Math.Sqrt((xx-yy)*(xx-yy)+4*xy*xy));
            if(!(largest>0 && Finite(largest)))return Fail("IllConditionedGeometry");
            // Divide by the dominant eigenvalue before computing the determinant to preserve scale.
            xx/=largest;xy/=largest;yy/=largest;bx/=largest;by/=largest;
            double ratio=Math.Min(1,Math.Max(0,xx*yy-xy*xy));
            if(!(ratio>conditioningEpsilon))return Fail("IllConditionedGeometry",ratio);
            double cx=(yy*bx-xy*by)/(2*ratio),cy=(xx*by-xy*bx)/(2*ratio);
            var center=new Point2d(ox+scale*cx,oy+scale*cy);
            if(!Finite(center.X) || !Finite(center.Y))return Fail("NonrepresentableGeometry",ratio);
            var rings=new ConcentricRingFit[groups.Length];
            for(int i=0;i<groups.Length;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group=groups[i];
                if(group.Length==0){rings[i]=empty[i];continue;}
                if(!hasSpread[i])
                {
                    double dx=Math.Abs(group[0].X-center.X),dy=Math.Abs(group[0].Y-center.Y);
                    double big=Math.Max(dx,dy),small=Math.Min(dx,dy);
                    double distance=big==0?0:big*Math.Sqrt(1+(small/big)*(small/big));
                    if(!Finite(distance))return Fail("NonrepresentableGeometry",ratio);
                    rings[i]=new ConcentricRingFit(group.Length,distance,0,0);
                    continue;
                }
                double squared=0;
                for(int j=0;j<group.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    double dx=group[j].X-cx,dy=group[j].Y-cy;
                    squared+=dx*dx+dy*dy;
                }
                double radius=Math.Sqrt(squared/group.Length),sse=0,max=0;
                for(int j=0;j<group.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    double dx=group[j].X-cx,dy=group[j].Y-cy;
                    double residual=Math.Abs(Math.Sqrt(dx*dx+dy*dy)-radius);
                    sse+=residual*residual;max=Math.Max(max,residual);
                }
                double rms=scale*Math.Sqrt(sse/group.Length),maximum=scale*max;
                radius*=scale;
                if(!Finite(radius)||!Finite(rms)||!Finite(maximum))return Fail("NonrepresentableGeometry",ratio);
                rings[i]=new ConcentricRingFit(group.Length,radius,rms,maximum);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new ConcentricCircleFit("Fitted",center,ratio,constraints,rings);
        }
        private static bool Finite(double value)=>!double.IsNaN(value) && !double.IsInfinity(value);
    }
}
