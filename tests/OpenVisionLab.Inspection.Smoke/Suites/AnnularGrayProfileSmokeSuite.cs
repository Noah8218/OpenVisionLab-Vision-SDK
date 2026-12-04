using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class AnnularGrayProfileSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Annular Gray8 affine plane, fractional center, stride and phase", TestPlane);
            yield return new SmokeCase("Annular Gray8 cardinal borders, missing denominators and recovery", TestCoverage);
            yield return new SmokeCase("Annular affine basis reflected local plane and scale-safe probe coordinates", TestAffineBasis);
            yield return new SmokeCase("Annular affine coverage distinguishes warp border fill and rejects degenerate axes", TestAffineCoverage);
            yield return new SmokeCase("Annular center search integer displacement, competing center and boundary", TestCenterSearch);
            yield return new SmokeCase("Annular center search full-lattice oracle, flat image, invalid domain and retry", TestCenterOracle);
            yield return new SmokeCase("Annular rectified search projected, reflected and unseen housing support", TestRectifiedSearch);
            yield return new SmokeCase("Affine pixel frame inverse markers and conservative Euclidean bounds", TestInverseFrame);
            yield return new SmokeCase("Affine observed tile owned pixels, fractional reflection and missing support", TestObservedTile);
            yield return new SmokeCase("Annular center envelope interior source extrema and shared radius translation", TestEnvelopeExtrema);
            yield return new SmokeCase("Annular center envelope plane, reflection, clipped rectangle and recovery", TestEnvelopeSupport);
            foreach(var item in AnnularShiftCompetitionSmokeSuite.Cases())yield return item;
        }

        private static void TestEnvelopeExtrema()
        {
            using var parent=new Mat(26,36,MatType.CV_8UC1,Scalar.All(0));
            using var image=new Mat(parent,new Rect(3,2,24,20));
            image.Set(11,11,(byte)240);
            var c=new Point2d(10.25,10.6);
            var x=new Point2d(1,0);var y=new Point2d(0,1);var half=new Point2d(1,1);
            var e=AnnularCenterEnvelope.Evaluate(image,c,x,y,new[]{0d},4,half);
            Require(e.Complete && !image.IsContinuous(),"Strided source rectangle lost support.");
            foreach(var r in e.Directions)
            {
                RequireApproximately(r.Maximum,240,1e-10,"Missed source lattice interior peak.");
                RequireApproximately(r.MaximumOffset.X,.75,1e-12,"Unexpected peak X.");
                RequireApproximately(r.MaximumOffset.Y,.4,1e-12,"Unexpected peak Y.");
                Require(r.Minimum==0 && r.PartitionCorners==16,"Wrong extremum or common partition.");
            }
            for(int j=0;j<image.Rows;j++)for(int k=0;k<image.Cols;k++)image.Set(j,k,(byte)(k%2*200));
            var pair=AnnularCenterEnvelope.Evaluate(image,c,x,y,new[]{0d,1d},4,half);
            // Two adjacent samples on this triangle wave always sum to 200, even between grid points.
            foreach(int i in new[]{0,2})
            {
                RequireApproximately(pair.Directions[i].Minimum,100,1e-11,"Contradictory minimum offsets combined.");
                RequireApproximately(pair.Directions[i].Maximum,100,1e-11,"Contradictory maximum offsets combined.");
            }
            Require(pair.Directions[1].Minimum==0 && pair.Directions[1].Maximum==200,"Parallel probes lost the real range.");
        }

        private static void TestEnvelopeSupport()
        {
            using var m=new Mat(66,70,MatType.CV_8UC1);
            for(int y=0;y<m.Rows;y++)for(int x=0;x<m.Cols;x++)m.Set(y,x,(byte)(x+2*y));
            var c=new Point2d(28.25,24.5);var ex=new Point2d(1,.3);var ey=new Point2d(.6,-1);
            var half=new Point2d(.7,.4);
            var e=AnnularCenterEnvelope.Evaluate(m,c,ex,ey,new[]{2d,5d},7,half,-35);
            Require(e.Complete && e.Nominal.IsReflected && e.FullySupportedRadii.All(v=>v==2),"Reflected plane support.");
            for(int i=0;i<7;i++)
            {
                double t=(-35+i*360d/7)*Math.PI/180;
                double mean=c.X+2*c.Y+3.5*(1.6*Math.Cos(t)-1.4*Math.Sin(t));
                RequireApproximately(e.Directions[i].Minimum,mean-1.5,1e-11,"Source-frame minimum.");
                RequireApproximately(e.Directions[i].Maximum,mean+1.5,1e-11,"Source-frame maximum.");
            }
            var ux=new Point2d(1,0);var uy=new Point2d(0,1);
            var partial=AnnularCenterEnvelope.Evaluate(m,new Point2d(2,10),ux,uy,new[]{0d,2d},4,new Point2d(.1,0));
            Require(partial.Nominal.Complete && !partial.Complete && partial.Directions[2]==null &&
                partial.FullySupportedRadii.SequenceEqual(new[]{2,2,1,2}),"Partially clipped translation supplied an angular bound.");
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularCenterEnvelope.Evaluate(m,c,ex,ey,new[]{1d},4,new Point2d(double.NaN,1)));
            RequireThrows<OperationCanceledException>(()=>AnnularCenterEnvelope.Evaluate(m,c,ex,ey,new[]{1d},4,half,0,new CancellationToken(true)));
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularCenterEnvelope.Evaluate(m,c,ux,uy,
                Enumerable.Range(0,250).Select(j=>j*.05).ToArray(),4,new Point2d(3,3),45));
            var zero=AnnularCenterEnvelope.Evaluate(m,c,ex,ey,new[]{1d},4,default);
            Require(zero.Complete && zero.Directions.Select((v,i)=>v.PartitionCorners==1 && v.Minimum==zero.Nominal.AngularMean[i] &&
                v.Maximum==v.Minimum).All(v=>v),"Zero rectangle or recovery failed.");
        }

        private static void TestPlane()
        {
            var radii = new double[] { 1, 4, 7 };
            AnnularGrayProfile saved = null;
            using (var parent = new Mat(50, 80, MatType.CV_8UC1, Scalar.All(240)))
            using (var roi = new Mat(parent, new Rect(9, 5, 48, 35)))
            {
                for (int y = 0; y < roi.Height; y++)
                for (int x = 0; x < roi.Width; x++) roi.Set(y,x,(byte)(x+2*y));
                var c = new Point2d(12.25,11.5);
                foreach (int n in new[] {4,7,360})
                {
                    saved = AnnularGrayProfile.Sample(roi,c,radii,n,-90);
                    Require(saved.Complete && saved.StartDegrees==270 && saved.ObservedSampleCount==3*n, "Complete plane lost support.");
                    double center = c.X+2*c.Y;
                    for (int i=0; i<n; i++)
                    {
                        double theta=(-90+360d*i/n)*Math.PI/180;
                        RequireApproximately(saved.AngularMean[i],center+4*(Math.Cos(theta)+2*Math.Sin(theta)),1e-10,"Wrong angular projection.");
                    }
                    foreach (double mean in saved.RadialMean) RequireApproximately(mean,center,1e-10,"Radial averaging changed affine mean.");
                    Require(parent.At<byte>(0,0)==240 && !roi.IsContinuous(), "Strided fixture changed.");
                }
            }
            radii[0]=77;
            Require(saved.RadiiPx[0]==1 && saved.AngularMean.Count==360, "Caller buffers leaked into the snapshot.");
        }

        private static void TestCoverage()
        {
            using var m=new Mat(24,24,MatType.CV_8UC1,Scalar.All(118));
            var c=new Point2d(0,11);
            double[] radii={0,3,8};
            var partial=AnnularGrayProfile.Sample(m,c,radii,4);
            Require(!partial.Complete && partial.ObservedSampleCount==10 &&
                partial.ObservedRadiiPerDirection.SequenceEqual(new[]{3,3,1,3}) &&
                partial.ObservedDirectionsPerRadius.SequenceEqual(new[]{4,3,3}),"Missing footprint counts are wrong.");
            Require(partial.AngularMean[0]==118 && partial.AngularMean[1]==118 && double.IsNaN(partial.AngularMean[2])
                && partial.AngularMean[3]==118 && partial.RadialMean[0]==118 && double.IsNaN(partial.RadialMean[1]), "Missing averaged as zero.");
            var border=AnnularGrayProfile.Sample(m,new Point2d(23,11),new double[]{0},4);
            Require(border.ObservedSampleCount==0 && border.AngularMean.All(double.IsNaN),"Last pixel had no right neighbor.");
            using var color=new Mat(24,24,MatType.CV_8UC3);
            RequireThrows<ArgumentException>(()=>AnnularGrayProfile.Sample(color,c,radii,4));
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularGrayProfile.Sample(m,c,new double[]{1,1},4));
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularGrayProfile.Sample(m,c,new double[]{double.NaN},4));
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularGrayProfile.Sample(m,c,radii,4097));
            RequireThrows<OperationCanceledException>(()=>AnnularGrayProfile.Sample(m,c,radii,4,0,new CancellationToken(true)));
            Require(AnnularGrayProfile.Sample(m,new Point2d(12,12),radii,4).Complete,"Recovery failed.");
        }

        private static void TestAffineBasis()
        {
            using var m = new Mat(84,96,MatType.CV_8UC1);
            for (int y=0;y<m.Rows;y++)
            for (int x=0;x<m.Cols;x++) m.Set(y,x,(byte)(x+y));
            var center = new Point2d(45.25,41.75);
            var axisX = new Point2d(1.5,.25);
            var axisY = new Point2d(.6,-1.2);
            var mapped = AnnularGrayProfile.SampleAffine(m,center,axisX,axisY,new double[]{3,6},8);
            Require(mapped.Complete && mapped.IsReflected && mapped.ImageXAxis==axisX && mapped.ImageYAxis==axisY, "Mapping identity lost.");
            for (int i=0;i<8;i++)
            {
                double t=i*Math.PI/4;
                double truth=center.X+center.Y+4.5*(1.75*Math.Cos(t)-.6*Math.Sin(t));
                RequireApproximately(mapped.AngularMean[i],truth,1e-10,"Wrong directed local axes.");
            }
            var huge = AnnularGrayProfile.SampleAffine(m,center,new Point2d(1.6e308,0),new Point2d(1.6e308,1.6e308),new[]{1e-307},8);
            Require(huge.Complete && !huge.IsReflected,"Representable mapped offsets overflowed.");
            RequireApproximately(huge.AngularMean[1],center.X+center.Y+48/Math.Sqrt(2),1e-10,"Scale-normalized probe differs.");
        }

        private static void TestAffineCoverage()
        {
            using var source = new Mat(16,16,MatType.CV_8UC1,Scalar.All(105));
            using var matrix = Mat.FromArray(new double[,] { { .5,0,4 }, { 0,1,0 } });
            using var padded = new Mat();
            Cv2.WarpAffine(source,padded,matrix,source.Size(),InterpolationFlags.Linear,BorderTypes.Constant,Scalar.All(0));
            var center = new Point2d(8,8);
            double[] radii = { 6 };
            var apparent = AnnularGrayProfile.Sample(padded,center,radii,4);
            var direct = AnnularGrayProfile.SampleAffine(source,center,new Point2d(2,0),new Point2d(0,1),radii,4);
            Require(apparent.Complete && apparent.AngularMean[0]==0 && apparent.AngularMean[2]==0,"Expected padded rectification control.");
            Require(!direct.Complete && direct.ObservedSampleCount==2 && double.IsNaN(direct.AngularMean[0])
                && double.IsNaN(direct.AngularMean[2]) && direct.AngularMean[1]==105 && direct.AngularMean[3]==105,"Border fill became measured texture.");
            RequireThrows<ArgumentException>(()=>AnnularGrayProfile.SampleAffine(source,center,new Point2d(1,1),new Point2d(2,2),radii,4));
            RequireThrows<ArgumentException>(()=>AnnularGrayProfile.SampleAffine(source,center,new Point2d(1,0),new Point2d(1,1e-16),radii,4));
            RequireThrows<ArgumentException>(()=>AnnularGrayProfile.SampleAffine(source,center,new Point2d(double.NaN,0),new Point2d(0,1),radii,4));
            Require(AnnularGrayProfile.Sample(source,center,radii,4).Complete,"Valid identity retry failed.");
        }

        private static Mat Rings(params Point[] centers)
        {
            var image = new Mat(110,130,MatType.CV_8UC1);
            for (int y=0;y<image.Rows;y++)
            for (int x=0;x<image.Cols;x++)
            {
                double v=200;
                foreach (var c in centers)
                {
                    double r=Math.Sqrt((x-c.X)*(x-c.X)+(y-c.Y)*(y-c.Y));
                    v-=130*Math.Exp(-Math.Pow((r-6)/1.7,2))+89*Math.Exp(-Math.Pow((r-13)/1.5,2));
                }
                image.Set(y,x,(byte)Math.Round(Math.Max(0,v)));
            }
            return image;
        }

        private static void TestCenterSearch()
        {
            double[] radii=Enumerable.Range(3,14).Select(i=>(double)i).ToArray();
            using var reference=Rings(new Point(50,50));
            var model=AnnularGrayProfile.Sample(reference,new Point2d(50,50),radii,12);
            using var single=Rings(new Point(43,58));
            var search=AnnularCenterSearch.Search(single,new Rect(30,40,41,31),radii,model.RadialMean,12,5);
            Require(search.Best.Center==new Point(43,58) && !search.Best.TouchesBoundary && search.Best.PlateauSize==1
                && search.EvaluatedCenters==41*31 && search.BestRayCorrelations.Count==12, "Shifted housing not found.");
            var boundary=AnnularCenterSearch.Search(single,new Rect(43,50,21,21),radii,model.RadialMean,12,5);
            Require(boundary.Best.Center==new Point(43,58) && boundary.Best.TouchesBoundary, "Boundary optimum lost.");
            using var twins=Rings(new Point(40,53),new Point(85,53));
            var aliases=AnnularCenterSearch.Search(twins,new Rect(24,40,78,27),radii,model.RadialMean,12,5);
            Require(aliases.Best.Center==new Point(40,53) && aliases.Alternative.Center==new Point(85,53)
                && Math.Abs(aliases.Best.MeanCorrelation-aliases.Alternative.MeanCorrelation)<1e-12,"Separated equal centers merged.");
        }

        private static void TestRectifiedSearch()
        {
            double[] radii=Enumerable.Range(3,14).Select(i=>(double)i).ToArray();
            using var local=Rings(new Point(43,58));
            var signature=AnnularGrayProfile.Sample(local,new Point2d(43,58),radii,24).RadialMean;
            Rect candidates=new Rect(30,40,41,31);
            var identity=new AffinePixelFrame(local.Size(),new Point2d(0,0),new Point2d(1,0),new Point2d(0,1));
            var raw=AnnularCenterSearch.Search(local,candidates,radii,signature,24,5);
            var id=AnnularCenterSearch.SearchAffine(local,identity,candidates,radii,signature,24,5);
            Require(id.Best.Center==raw.Best.Center && id.Best.MeanCorrelation==raw.Best.MeanCorrelation
                && id.BestRayCorrelations.SequenceEqual(raw.BestRayCorrelations) && id.Peaks.Count==raw.Peaks.Count,
                "Rectified identity tile changed scores or peak topology.");
            foreach(bool mirror in new[]{false,true})
            {
                double a=mirror?-1.24:1.24,b=.22,c=-.1,d=1.15,tx=mirror?174:25,ty=25;
                var frame=new AffinePixelFrame(local.Size(),new Point2d(tx,ty),new Point2d(a,c),new Point2d(b,d));
                using var matrix=Mat.FromArray(new double[,]{{a,b,tx},{c,d,ty}});
                using var projected=new Mat();
                Cv2.WarpAffine(local,projected,matrix,new Size(240,180),InterpolationFlags.Linear,BorderTypes.Constant,Scalar.All(0));
                var search=AnnularCenterSearch.SearchAffine(projected,frame,candidates,radii,signature,24,5);
                Require(search.Best.Center==new Point(43,58) && search.Best.MeanCorrelation>.97 && search.Frame.IsReflected==mirror,
                    "Rectified housing center differs from local truth.");
                var p=search.Frame.MapToSource(new Point2d(43,58));
                RequireApproximately(p.X,tx+a*43+b*58,1e-10,"Overlay center X differs.");
                RequireApproximately(p.Y,ty+c*43+d*58,1e-10,"Overlay center Y differs.");
            }
            var clipped=new AffinePixelFrame(local.Size(),new Point2d(-20,0),new Point2d(1,0),new Point2d(0,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularCenterSearch.SearchAffine(local,clipped,candidates,radii,signature,24,5));
            RequireThrows<OperationCanceledException>(()=>AnnularCenterSearch.SearchAffine(local,identity,candidates,radii,signature,24,5,new CancellationToken(true)));
        }

        private static void TestObservedTile()
        {
            Mat saved;
            using(var parent=new Mat(48,73,MatType.CV_8UC1,Scalar.All(200)))
            using(var source=new Mat(parent,new Rect(5,3,49,37)))
            {
                for(int y=0;y<source.Rows;y++)for(int x=0;x<source.Cols;x++)source.Set(y,x,(byte)(2*x+y));
                var frame=new AffinePixelFrame(new Size(20,20),new Point2d(36.25,4.125),new Point2d(-1.25,.125),new Point2d(.25,1.25));
                var rect=new Rect(3,5,7,6);
                Require(frame.TrySampleTile(source,rect,out saved) && saved.Size()==rect.Size,"Expected complete tile.");
                for(int y=0;y<rect.Height;y++)for(int x=0;x<rect.Width;x++)
                {
                    double u=x+rect.X,v=y+rect.Y;
                    double expected=2*(36.25-1.25*u+.25*v)+4.125+.125*u+1.25*v;
                    Require(saved.At<byte>(y,x)==(byte)Math.Round(expected),"Incorrect rectified image sample.");
                }
                var identity=new AffinePixelFrame(source.Size(),new Point2d(0,0),new Point2d(1,0),new Point2d(0,1));
                Require(!identity.TrySampleTile(source,new Rect(46,2,3,3),out Mat border) && border==null,"Unobserved last-column neighbor padded.");
                Require(!identity.TrySampleTile(source,new Rect(-1,0,3,3),out Mat outside) && outside==null,"Outside local extent accepted.");
                RequireThrows<ArgumentOutOfRangeException>(()=>identity.TrySampleTile(source,new Rect(0,0,0,1),out _));
                RequireThrows<OperationCanceledException>(()=>frame.TrySampleTile(source,rect,out _,new CancellationToken(true)));
                source.SetTo(Scalar.All(4));
            }
            using(saved) Require(saved.At<byte>(0,0)!=4,"Tile depended on caller storage.");
        }

        private static void TestInverseFrame()
        {
            var size=new Size(130,110);
            var shear=new AffinePixelFrame(size,new Point2d(7,-3),new Point2d(1,0),new Point2d(1,1));
            // Image (7+u+v,-3+v) has inverse (x-y-10,y+3).
            var local=shear.MapToLocal(new Point2d(14,2));
            RequireApproximately(local.X,2,1e-12,"Incorrect local point X.");
            RequireApproximately(local.Y,5,1e-12,"Incorrect local point Y.");
            double phi=(1+Math.Sqrt(5))/2;
            RequireApproximately(shear.MapRadiusBoundToLocal(2),2*phi,1e-12,"Wrong largest inverse singular value.");
            double length=Math.Sqrt(1+phi*phi);
            var attained=shear.MapVectorToLocal(new Point2d(2/length,-2*phi/length));
            RequireApproximately(Math.Sqrt(attained.X*attained.X+attained.Y*attained.Y),2*phi,1e-12,"Bound was not attained at the singular direction.");
            var mirror=new AffinePixelFrame(size,new Point2d(100,50),new Point2d(-2,0),new Point2d(0,.5));
            var direction=mirror.MapVectorToLocal(new Point2d(-6,2));
            Require(direction.X==3 && direction.Y==4 && mirror.MapRadiusBoundToLocal(1)==2,"Reflection or anisotropic displacement lost.");
            var huge=new AffinePixelFrame(size,new Point2d(-1.6e308,0),new Point2d(1.6e308,0),new Point2d(0,1.6e308));
            RequireApproximately(huge.MapToLocal(new Point2d(1.6e308,0)).X,2,1e-14,"Representable inverse of overflowing source difference lost.");
            var tiny=new AffinePixelFrame(size,new Point2d(0,0),new Point2d(1e-309,0),new Point2d(0,1e-309));
            RequireApproximately(tiny.MapRadiusBoundToLocal(1e-309),1,1e-14,"Tiny but representable radius conversion lost.");
            RequireThrows<ArgumentOutOfRangeException>(()=>tiny.MapRadiusBoundToLocal(double.MaxValue));
            RequireThrows<ArgumentOutOfRangeException>(()=>tiny.MapToLocal(new Point2d(1e308,1)));
            RequireThrows<ArgumentOutOfRangeException>(()=>mirror.MapVectorToLocal(new Point2d(double.NaN,0)));
        }

        private static void TestCenterOracle()
        {
            double[] radii={2,4,5,8,10}, model={100,180,140,79,170};
            using var parent=new Mat(64,84,MatType.CV_8UC1);
            using var image=new Mat(parent,new Rect(7,5,68,50));
            for(int y=0;y<image.Rows;y++)
            for(int x=0;x<image.Cols;x++) image.Set(y,x,(byte)((7*x*x+11*y+3*x*y)%251));
            Rect rect=new Rect(15,13,17,13);
            var result=AnnularCenterSearch.Search(image,rect,radii,model,4,2);
            var scores=new Dictionary<Point,double>();
            foreach(int y in Enumerable.Range(rect.Y,rect.Height))
            foreach(int x in Enumerable.Range(rect.X,rect.Width))
            {
                double total=0;
                foreach(var step in new[]{new Point(1,0),new Point(0,1),new Point(-1,0),new Point(0,-1)})
                {
                    var g=radii.Select(r=>(double)image.At<byte>(y+step.Y*(int)r,x+step.X*(int)r)).ToArray();
                    double ma=model.Average(),mb=g.Average(),dot=0,aa=0,bb=0;
                    for(int j=0;j<g.Length;j++){double a=model[j]-ma,b=g[j]-mb;dot+=a*b;aa+=a*a;bb+=b*b;}
                    total+=bb>0?dot/Math.Sqrt(aa*bb):0;
                }
                scores[new Point(x,y)]=total/4;
            }
            var oracle=scores.OrderByDescending(p=>p.Value).First();
            Require(result.Best.Center==oracle.Key,"Different maximum from independent per-pixel enumeration.");
            RequireApproximately(result.Best.MeanCorrelation,oracle.Value,1e-12,"Incorrect average of per-ray correlations.");
            foreach(var peak in result.Peaks)
                Require(scores.Where(v=>Math.Abs(v.Key.X-peak.Center.X)<=1 && Math.Abs(v.Key.Y-peak.Center.Y)<=1)
                    .All(v=>v.Value<=peak.MeanCorrelation+1e-12),"Reported a nonmaximum.");
            RequireThrows<ArgumentOutOfRangeException>(()=>AnnularCenterSearch.Search(image,new Rect(1,1,9,9),radii,model,4,2));
            RequireThrows<ArgumentException>(()=>AnnularCenterSearch.Search(image,rect,radii,new double[5],4,2));
            RequireThrows<OperationCanceledException>(()=>AnnularCenterSearch.Search(image,rect,radii,model,4,2,new CancellationToken(true)));
            image.SetTo(Scalar.All(100));
            var flat=AnnularCenterSearch.Search(image,rect,radii,model,4,2);
            Require(flat.Best==null && flat.Alternative==null && flat.Peaks.Count==0,"Flat image invented a position.");
        }
    }
}
