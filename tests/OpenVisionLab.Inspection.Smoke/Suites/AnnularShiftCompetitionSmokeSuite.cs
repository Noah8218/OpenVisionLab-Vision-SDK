using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class AnnularShiftCompetitionSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Common center competition independent whole-plane vertex oracle and witnessed rival",Oracle);
            yield return new SmokeCase("Common center competition flat, symmetric, partial, point and recovery",Limits);
        }

        private static void Oracle()
        {
            using var image=new Mat(35,40,MatType.CV_8UC1);
            var pixels=new byte[35,40];
            for(int y=0;y<35;y++)for(int x=0;x<40;x++)
            {
                pixels[y,x]=(byte)((17*x*x+13*x*y+11*y*y+7*x+5*y)%251);
                image.Set(y,x,pixels[y,x]);
            }
            double[] radii={.75,2.4},reference={13,81,74,129,109,14,118};
            var c=new Point2d(16.201,16.183);var half=new Point2d(.6,.42);
            var ux=new Point2d(.9,.2);var uy=new Point2d(.25,-.8);
            int n=reference.Length;
            var positions=new Point2d[n,radii.Length];
            var xs=new SortedSet<double>{-half.X,half.X};var ys=new SortedSet<double>{-half.Y,half.Y};
            // Enumerate every common source lattice crossing without the production subdivision or bound.
            for(int i=0;i<n;i++)for(int j=0;j<radii.Length;j++)
            {
                double theta=(21+i*360d/n)*Math.PI/180;
                double x=c.X+radii[j]*(ux.X*Math.Cos(theta)+uy.X*Math.Sin(theta));
                double y=c.Y+radii[j]*(ux.Y*Math.Cos(theta)+uy.Y*Math.Sin(theta));
                positions[i,j]=new Point2d(x,y);
                for(int k=0;k<40;k++)if(Math.Abs(k-x)<half.X)xs.Add(k-x);
                for(int k=0;k<35;k++)if(Math.Abs(k-y)<half.Y)ys.Add(k-y);
            }
            double[] Dot(double dx,double dy)
            {
                var observations=new double[n];
                for(int i=0;i<n;i++)for(int j=0;j<radii.Length;j++)
                {
                    double x=positions[i,j].X+dx,y=positions[i,j].Y+dy;
                    int l=(int)Math.Floor(x),a=(int)Math.Floor(y);
                    double u=x-l,v=y-a;
                    observations[i]+=((1-u)*(1-v)*pixels[a,l]+u*(1-v)*pixels[a,l+1]+(1-u)*v*pixels[a+1,l]+u*v*pixels[a+1,l+1])/radii.Length;
                }
                return Enumerable.Range(0,n).Select(s=>Enumerable.Range(0,n).Sum(i=>reference[i]*observations[(i+s)%n])).ToArray();
            }
            double scale=n*255*(reference.Max()-reference.Min());
            var surface=(from y in ys from x in xs select Dot(x,y)).ToArray();
            int stable=0,moved=0,budget=0;
            for(int h=0;h<n;h++)for(int t=0;t<n;t++)
            {
                if(t==h)continue;
                double truth=surface.Max(v=>(v[t]-v[h])/scale);
                var e=AnnularShiftCompetition.Evaluate(image,c,ux,uy,radii,reference,h-n,t,half,255,21);
                Require(e.UpperAdvantageBound>=truth-2e-12,"Continuous comparison underbounded oracle.");
                var at=e.SampledOffset.Value;var d=Dot(at.X,at.Y);
                RequireApproximately(e.LargestSampledAdvantage.Value,(d[t]-d[h])/scale,1e-12,"Witness did not reproduce.");
                if(truth<0){Require(e.Status=="CompetitorExcluded","Negative whole rectangle not certified.");stable++;}
                else{Require(e.Status=="OvertakenAtCenter" && e.LargestSampledAdvantage>0,"Reachable positive difference lost.");moved++;}
                var limited=AnnularShiftCompetition.Evaluate(image,c,ux,uy,radii,reference,h,t,half,1,21);
                if(limited.Status=="Unresolved")
                {
                    budget++;
                    Require(limited.EvaluatedRectangles==1 && limited.UpperAdvantageBound>=truth-2e-12,"Budget stop invented a conclusion.");
                }
            }
            Require(stable>0 && moved>0 && budget>0,$"Oracle exhausted {budget} budgets with {stable} exclusions and {moved} reversals.");
        }

        private static void Limits()
        {
            using var image=new Mat(26,26,MatType.CV_8UC1,Scalar.All(127));
            var c=new Point2d(12,12);var x=new Point2d(1,0);var y=new Point2d(0,1);var half=new Point2d(1,1);
            double[] radii={1,4},r={0,50,70,100};
            Require(AnnularShiftCompetition.Evaluate(image,c,x,y,radii,new double[4],0,1,half,4).Status=="FlatReference","Flat ranked.");
            Require(AnnularShiftCompetition.Evaluate(image,c,x,y,radii,new[]{20d,40,20,40},0,2,half,4).Status=="IdenticalReferenceShift","Symmetry hidden.");
            var clipped=AnnularShiftCompetition.Evaluate(image,new Point2d(3,12),x,y,radii,r,0,-1,half,8);
            Require(clipped.Status=="IncompleteSourceSupport" && clipped.UnsupportedProbes>0 && !clipped.SampledOffset.HasValue,"Clipping manufactured a witness.");
            RequireThrows<ArgumentException>(()=>AnnularShiftCompetition.Evaluate(image,c,x,y,radii,r,1,5,half,5));
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularShiftCompetition.Evaluate(image,c,x,y,radii,r,1,2,half,0));
            RequireThrows<OperationCanceledException>(()=>AnnularShiftCompetition.Evaluate(image,c,x,y,radii,r,1,2,half,5,0,new CancellationToken(true)));
            var tie=AnnularShiftCompetition.Evaluate(image,c,x,y,radii,r,-1,2,default,1);
            Require(tie.Status=="Unresolved" && tie.HypothesisIndex==3 && tie.EvaluatedRectangles==1 && tie.UpperAdvantageBound>=0,"Tied flat observation was ranked.");
        }
    }
}
