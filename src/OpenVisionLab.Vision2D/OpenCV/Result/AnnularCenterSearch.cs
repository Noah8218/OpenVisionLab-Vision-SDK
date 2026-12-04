using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>One connected local score maximum on the searched integer center lattice.</summary>
    public sealed class AnnularCenterPeak
    {
        internal AnnularCenterPeak(Point center,double score,int count,bool boundary)
        { Center = center; MeanCorrelation = score; PlateauSize = count; TouchesBoundary = boundary; }
        public Point Center { get; }
        public double MeanCorrelation { get; }
        public int PlateauSize { get; }
        public bool TouchesBoundary { get; }
    }

    /// <summary>Exhaustive location hypotheses for a learned radial Gray8 signature. Search has no angle or process acceptance semantics.</summary>
    public sealed class AnnularCenterSearch
    {
        private AnnularCenterSearch(List<AnnularCenterPeak> peaks, AnnularCenterPeak alternate, double[] rays, int tested, AffinePixelFrame frame)
        {
            Peaks = peaks.AsReadOnly(); Best = peaks.FirstOrDefault(); Alternative = alternate;
            BestRayCorrelations = Array.AsReadOnly(rays); EvaluatedCenters = tested;
            Frame = frame;
        }
        public IReadOnlyList<AnnularCenterPeak> Peaks { get; }
        public AnnularCenterPeak Best { get; }
        public AnnularCenterPeak Alternative { get; }
        public IReadOnlyList<double> BestRayCorrelations { get; }
        public int EvaluatedCenters { get; }
        /// <summary>Non-null for peaks expressed in rectified local pixel coordinates.</summary>
        public AffinePixelFrame Frame { get; }

        /// <summary>At each integer center in the half-open rectangle, average normalized radial correlations
        /// over uniformly spaced clockwise rays starting at +X. A flat ray contributes zero. All sampled
        /// footprints must fit, including a one-pixel bilinear margin. A uniform score surface has no distinguished peak.</summary>
        /// <remarks>Alternative is the strongest separate local maximum more than distinctDistancePx from Best.
        /// Equal neighboring scores within 4 * radial sample count * binary64 machine epsilon form one plateau.
        /// Bounds: up to 4096 directions and radii, one million taps per center, one million centers,
        /// 64 million bilinear probes and a 64 MiB sampled image crop.</remarks>
        public static AnnularCenterSearch Search(Mat source, Rect centerRegion, IReadOnlyList<double> radiiPx,
            IReadOnlyList<double> referenceGray, int directionCount, double distinctDistancePx, CancellationToken cancellationToken = default)
            => SearchCore(source,null,centerRegion,radiiPx,referenceGray,directionCount,distinctDistancePx,cancellationToken);

        /// <summary>Searches integer centers in the supplied local frame. The enclosing local Gray8 tile is
        /// bilinearly resampled from the source, rounded to the nearest byte, then scored with the same radial
        /// probes as Search. Every tile pixel must have a complete source footprint; border fill is never scored.</summary>
        /// <remarks>Best, Alternative and Peaks are in local coordinates. Map them with Frame.MapToSource for a source overlay.</remarks>
        public static AnnularCenterSearch SearchAffine(Mat source, AffinePixelFrame frame, Rect centerRegion,
            IReadOnlyList<double> radiiPx, IReadOnlyList<double> referenceGray, int directionCount, double distinctDistancePx,
            CancellationToken cancellationToken = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            return SearchCore(source,frame,centerRegion,radiiPx,referenceGray,directionCount,distinctDistancePx,cancellationToken);
        }

        private static AnnularCenterSearch SearchCore(Mat source, AffinePixelFrame frame, Rect centerRegion, IReadOnlyList<double> radiiPx,
            IReadOnlyList<double> referenceGray, int directionCount, double distinctDistancePx, CancellationToken cancellationToken)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.IsDisposed || source.Empty() || source.Type() != MatType.CV_8UC1) throw new ArgumentException("Expected a nonempty Gray8 matrix.", nameof(source));
            if (referenceGray == null) throw new ArgumentNullException(nameof(referenceGray));
            if (radiiPx == null) throw new ArgumentNullException(nameof(radiiPx));
            if (radiiPx.Count != referenceGray.Count || radiiPx.Count < 2 || radiiPx.Count > 4096)
                throw new ArgumentException("Expected matching radial vectors of 2..4096 samples.");
            if (directionCount < 3 || directionCount > 4096) throw new ArgumentOutOfRangeException(nameof(directionCount));
            if (!(distinctDistancePx >= 0 && distinctDistancePx < double.PositiveInfinity)) throw new ArgumentOutOfRangeException(nameof(distinctDistancePx));
            long centers = (long)centerRegion.Width * centerRegion.Height;
            long taps = (long)directionCount * radiiPx.Count;
            if (centerRegion.Width <= 0 || centerRegion.Height <= 0 || centers > 1000000 || taps > 1000000 || taps > 64000000 / centers)
                throw new ArgumentOutOfRangeException(nameof(centerRegion), "Center lattice exceeds search budget.");
            cancellationToken.ThrowIfCancellationRequested();
            double[] radii = radiiPx.ToArray();
            for(int i=0;i<radii.Length;i++)
                if (!(radii[i] >= 0 && radii[i] < int.MaxValue-2) || (i>0 && radii[i] <= radii[i-1]))
                    throw new ArgumentOutOfRangeException(nameof(radiiPx),"Expected ascending representable radii.");
            var model = CircularProfileAlignment.Normalize(referenceGray);
            if (model == null) throw new ArgumentException("Flat radial signature.",nameof(referenceGray));

            int margin = (int)Math.Ceiling(radii[radii.Length-1])+1;
            long left = (long)centerRegion.X-margin, top = (long)centerRegion.Y-margin;
            long w = centerRegion.Width+2L*margin, h = centerRegion.Height+2L*margin;
            Size extent = frame?.LocalImageSize ?? source.Size();
            if (left < 0 || top < 0 || left+w > extent.Width || top+h > extent.Height || w*h > 64L*1024*1024)
                throw new ArgumentOutOfRangeException(nameof(centerRegion),"The search crop and bilinear margin must fit the declared frame and 64 MiB.");
            int width = (int)w;
            byte[] crop = new byte[checked((int)(w*h))];
            if (frame == null)
            {
                for(int row=0;row<h;row++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Marshal.Copy(source.Ptr((int)top+row)+(int)left,crop,row*width,width);
                }
            }
            else if (!frame.TryCopyObservedTile(source,new Rect((int)left,(int)top,width,(int)h),crop,cancellationToken))
                throw new ArgumentOutOfRangeException(nameof(centerRegion),"The rectified housing search tile extends beyond observed source pixels.");
            var samples = BuildTaps(radii,directionCount,width,cancellationToken);
            var scores = new double[(int)centers];
            for(int j=0;j<centerRegion.Height;j++)
            for(int i=0;i<centerRegion.Width;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scores[j*centerRegion.Width+i] = Score(crop,(margin+j)*width+margin+i,width,samples,model,directionCount,null,cancellationToken);
            }
            var peaks = FindPeaks(scores,centerRegion,4*radii.Length*2.2204460492503131e-16,cancellationToken);
            double[] rays = Array.Empty<double>();
            AnnularCenterPeak alternative = null;
            if(peaks.Count>0)
            {
                var p = peaks[0].Center;
                rays = new double[directionCount];
                Score(crop,(margin+p.Y-centerRegion.Y)*width+margin+p.X-centerRegion.X,width,samples,model,directionCount,rays,cancellationToken);
                double limit=distinctDistancePx*distinctDistancePx;
                alternative=peaks.Skip(1).FirstOrDefault(q=>(double)(q.Center.X-p.X)*(q.Center.X-p.X)+(double)(q.Center.Y-p.Y)*(q.Center.Y-p.Y)>limit);
            }
            return new AnnularCenterSearch(peaks,alternative,rays,(int)centers,frame);
        }

        private struct Tap
        {
            internal int Offset;
            internal double A,B,C,D;
        }

        private static Tap[] BuildTaps(double[] radii,int directions,int width,CancellationToken token)
        {
            var table=new Tap[radii.Length*directions];
            for(int ray=0;ray<directions;ray++)
            {
                token.ThrowIfCancellationRequested();
                double theta=2*Math.PI*ray/directions;
                double ux=Math.Cos(theta),uy=Math.Sin(theta);
                for(int j=0;j<radii.Length;j++)
                {
                    double x=radii[j]*ux,y=radii[j]*uy;
                    int ix=(int)Math.Floor(x),iy=(int)Math.Floor(y);
                    double fx=x-ix,fy=y-iy;
                    table[ray*radii.Length+j]=new Tap{Offset=iy*width+ix,A=(1-fx)*(1-fy),B=fx*(1-fy),C=(1-fx)*fy,D=fx*fy};
                }
            }
            return table;
        }

        private static double Score(byte[] data,int center,int width,Tap[] taps,double[] model,int directions,double[] rays,CancellationToken token)
        {
            double total=0;
            for(int k=0;k<directions;k++)
            {
                if ((k & 31)==0) token.ThrowIfCancellationRequested();
                double dot=0,sum=0,squares=0;
                for(int j=0;j<model.Length;j++)
                {
                    Tap t=taps[k*model.Length+j];
                    int i=center+t.Offset;
                    double v=data[i]*t.A+data[i+1]*t.B+data[i+width]*t.C+data[i+width+1]*t.D;
                    dot+=v*model[j];sum+=v;squares+=v*v;
                }
                double variance=squares-sum*sum/model.Length;
                double score=variance<=1e-8?0:Math.Max(-1,Math.Min(1,dot/Math.Sqrt(variance)));
                total+=score;
                if(rays!=null)rays[k]=score;
            }
            return total/directions;
        }

        private static List<AnnularCenterPeak> FindPeaks(double[] scores,Rect r,double epsilon,CancellationToken token)
        {
            var peaks=new List<AnnularCenterPeak>();
            var seen=new bool[scores.Length];
            var queue=new Queue<int>();
            for(int start=0;start<scores.Length;start++)
            {
                if(seen[start])continue;
                int count=0,best=start;
                bool maximum=true,boundary=false;
                queue.Enqueue(start);seen[start]=true;
                while(queue.Count>0)
                {
                    if((count++ & 255)==0)token.ThrowIfCancellationRequested();
                    int index=queue.Dequeue(),x=index%r.Width,y=index/r.Width;
                    if(scores[index]>scores[best])best=index;
                    if(x==0||y==0||x==r.Width-1||y==r.Height-1)boundary=true;
                    for(int b=Math.Max(0,y-1);b<=Math.Min(r.Height-1,y+1);b++)
                    for(int a=Math.Max(0,x-1);a<=Math.Min(r.Width-1,x+1);a++)
                    {
                        int next=b*r.Width+a;
                        double delta=scores[next]-scores[index];
                        if(delta>epsilon)maximum=false;
                        if(seen[next]||Math.Abs(delta)>epsilon)continue;
                        seen[next]=true;queue.Enqueue(next);
                    }
                }
                if(maximum && (count<scores.Length || count==1))
                    peaks.Add(new AnnularCenterPeak(new Point(r.X+best%r.Width,r.Y+best/r.Width),scores[best],count,boundary));
            }
            peaks.Sort((a,b)=>
            {
                int cmp=b.MeanCorrelation.CompareTo(a.MeanCorrelation);
                if(cmp!=0)return cmp;
                cmp=a.Center.Y.CompareTo(b.Center.Y);
                return cmp!=0?cmp:a.Center.X.CompareTo(b.Center.X);
            });
            return peaks;
        }
    }
}
