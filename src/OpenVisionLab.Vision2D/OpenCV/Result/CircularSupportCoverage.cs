using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>One cyclic run of equal sampled states. Null means unobserved. The span is between sample centers.</summary>
    public sealed class CircularSupportRun
    {
        internal CircularSupportRun(bool? state,int first,int last,int count,double angle,double pitch)
        {
            Supported=state;FirstIndex=first;LastIndex=last;Count=count;
            FirstDegrees=(angle+first*pitch)%360;LastDegrees=(angle+last*pitch)%360;SampledSpanDegrees=(count-1)*pitch;
        }
        public bool? Supported { get; }
        public int FirstIndex { get; }
        public int LastIndex { get; }
        public int Count { get; }
        public double FirstDegrees { get; }
        public double LastDegrees { get; }
        public double SampledSpanDegrees { get; }
    }

    /// <summary>Counts and angular runs for one uniformly sampled circle, including the seam.
    /// Counts describe actual directions; the region between probes is unmeasured.</summary>
    public sealed class CircularSupportCoverage
    {
        private CircularSupportCoverage(int count,int observed,int supported,double start,double? gap,int? from,int? to,List<CircularSupportRun> runs)
        {
            SampleCount=count;ObservedCount=observed;SupportedCount=supported;StartDegrees=start;MaximumGapDegrees=gap;
            GapFromIndex=from;GapToIndex=to;Runs=runs.AsReadOnly();
        }

        public int SampleCount { get; }
        public int ObservedCount { get; }
        public int SupportedCount { get; }
        public int MissingCount => SampleCount-ObservedCount;
        public int UnsupportedCount => ObservedCount-SupportedCount;
        public double StartDegrees { get; }
        /// <summary>Largest forward interval between two successive supported bearings.
        /// One supported sample gives 360°, none gives null. A fully supported ring gives one sample pitch.</summary>
        public double? MaximumGapDegrees { get; }
        public int? GapFromIndex { get; }
        public int? GapToIndex { get; }
        public IReadOnlyList<CircularSupportRun> Runs { get; }

        /// <summary>Index i is at startDegrees+i*360/count. Supply no duplicate endpoint.
        /// An empty schedule is allowed and has no angular support.</summary>
        public static CircularSupportCoverage Evaluate(IReadOnlyList<bool?> support,double startDegrees=0,CancellationToken cancellationToken=default)
        {
            if(support==null)throw new ArgumentNullException(nameof(support));
            if(double.IsNaN(startDegrees)||double.IsInfinity(startDegrees))throw new ArgumentOutOfRangeException(nameof(startDegrees));
            cancellationToken.ThrowIfCancellationRequested();
            double start=startDegrees%360;
            if(start<0)start=(start+360)%360;
            var states=support.ToArray();
            int n=states.Length,seen=0,positive=0,first=-1,last=-1,largest=0;
            int? from=null,to=null;
            var runs=new List<CircularSupportRun>();
            if(n==0)return new CircularSupportCoverage(0,0,0,start,null,null,null,runs);
            double pitch=360d/n;
            for(int i=0;i<n;i++)
            {
                if((i&255)==0)cancellationToken.ThrowIfCancellationRequested();
                if(states[i].HasValue)seen++;
                if(states[i]!=true)continue;
                positive++;
                if(first<0)first=i;
                if(last>=0 && i-last>largest){largest=i-last;from=last;to=i;}
                last=i;
            }
            if(first>=0)
            {
                int seam=n-last+first;
                if(seam>largest){largest=seam;from=last;to=first;}
            }
            int begin=0;
            while(begin<n && states[begin]==states[begin==0?n-1:begin-1])
            {
                if((begin&255)==0)cancellationToken.ThrowIfCancellationRequested();
                begin++;
            }
            if(begin==n)begin=0;
            int index=begin,runFirst=begin,length=0;
            for(int processed=0;processed<n;processed++)
            {
                if((processed&255)==0)cancellationToken.ThrowIfCancellationRequested();
                int next=index==n-1?0:index+1;
                length++;
                if(processed==n-1 || states[next]!=states[index])
                {
                    runs.Add(new CircularSupportRun(states[index],runFirst,index,length,start,pitch));
                    runFirst=next;length=0;
                }
                index=next;
            }
            return new CircularSupportCoverage(n,seen,positive,start,from.HasValue?largest*pitch:(double?)null,from,to,runs);
        }
    }
}
