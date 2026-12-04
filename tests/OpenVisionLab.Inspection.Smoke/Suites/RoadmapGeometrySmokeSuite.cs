using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class RoadmapGeometrySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Roadmap geometry spatial budget and historical artifacts", Teaching);
            yield return new SmokeCase("Roadmap geometry feature overlap preserves adjacent instances", Neighbors);
            yield return new SmokeCase("Roadmap geometry coarse angle grid and wall-clock budget", Budget);
            yield return new SmokeCase("Roadmap geometry sampled rigid fixture width and intersection", FixtureSensitivity);
            yield return new SmokeCase("Roadmap geometry local contrast noise and edge bias", Noise);
        }

        private static Mat Pattern()
        {
            var image=new Mat(32,32,MatType.CV_8UC1,Scalar.All(0));
            Cv2.Rectangle(image,new Rect(3,4,5,18),Scalar.All(230),-1);
            Cv2.Rectangle(image,new Rect(7,17,18,5),Scalar.All(230),-1);
            Cv2.Circle(image,new Point(23,7),3,Scalar.All(180),-1);
            return image;
        }
        private static EdgeBasedTemplateMatchingToolProperty Settings() => new EdgeBasedTemplateMatchingToolProperty
        { USE_FIND_ANGLE=false, USE_FIND_SCALE=false, SCORE_MIN=.55, NUM_MATCH=1, SEARCH_STEP=1, USE_DRAW_IMAGE=false,
            MAX_TEMPLATE_POINTS=80, CONTOUR_RETRIEVAL_MODE=RetrievalModes.List, CONTOUR_APPROXIMATION_MODE=ContourApproximationModes.ApproxNone };
        private static void Place(Mat target,Mat template,int x,int y)
        {
            using var roi=new Mat(target,new Rect(x,y,template.Width,template.Height)); template.CopyTo(roi);
        }
        private static void Teaching()
        {
            using var image=new Mat(128,128,MatType.CV_8UC1,Scalar.All(0));
            using var shape=Pattern();
            Place(image,shape,7,7);
            using var tool=new EdgeBasedTemplateMatchingTool();
            tool.SetProperty(Settings());tool.SetTemplateImage(image);
            var legacy=tool.PrepareLearnedModel("fixture");
            Require(!legacy.LearningParameters.Contains("SpatialGrid"),"Legacy identity must stay compatible.");
            tool.TeachingGridSize=2;tool.MinimumOccupiedTeachingCells=4;
            RequireThrows<InvalidOperationException>(()=>tool.PrepareLearnedModel("fixture"));
            Place(image,shape,79,5);Place(image,shape,3,78);Place(image,shape,80,80);
            tool.SetTemplateImage(image);
            var spread=tool.PrepareLearnedModel("fixture");
            var counts=spread.Points.GroupBy(p=>(p.X/64,p.Y/64)).Select(g=>g.Count()).ToArray();
            Require(spread.Points.Count==80 && counts.Length==4 && counts.All(x=>x==20),"The four independent features need equal budgets.");
            using var restored=new EdgeBasedTemplateMatchingTool{TeachingGridSize=2,MinimumOccupiedTeachingCells=4};
            restored.SetProperty(Settings());restored.SetLearnedModel(spread);
            RequireThrows<ArgumentException>(()=>restored.SetLearnedModel(legacy));
        }
        private static void Neighbors()
        {
            using var shape=Pattern();
            for(int gap=0;gap<=6;gap+=2)
            {
                using var frame=new Mat(75,112,MatType.CV_8UC1,Scalar.All(0));
                Place(frame,shape,10,18);Place(frame,shape,42+gap,18);
                var p=Settings();p.USE_MULTI_ROI=true;
                p.CvROIS=new List<Rect>{new Rect(6,13,42,42),new Rect(7,12,43,43),new Rect(38+gap,13,42,42)};
                using var tool=new EdgeBasedTemplateMatchingTool {MultiRoiInstanceOverlap=new EdgeInstanceOverlap(1,.75,5,.6,.15)};
                tool.SetProperty(p);tool.SetTemplateImage(shape);
                using var result=tool.Execute(frame);
                Require(result.Success && tool.results.Count==2,"Keep both neighboring parts and suppress the repeated ROI.");
                var centers=tool.results.Select(x=>x.Center.X).OrderBy(x=>x).ToArray();
                Require(Math.Abs(centers[1]-centers[0]-32-gap)<1.1,"Neighbor center separation changed.");
            }
        }
        private static void Budget()
        {
            using var shape=Pattern();
            var p=Settings();p.USE_FIND_ANGLE=true;p.FIND_ANGLE_MIN=-12;p.FIND_ANGLE_MAX=12;p.FIND_ANGLE=4;p.COARSE_ANGLE_STEP=8;p.COARSE_ANGLE_TOP_K=1;
            using var tool=new EdgeBasedTemplateMatchingTool();tool.SetProperty(p);tool.SetTemplateImage(shape);
            using var zero=tool.ExecuteWithTimeBudget(shape,0);
            Require(zero.ErrorCode==VisionToolErrorCode.StepCanceled && tool.results.Count==0 && zero.Metrics["Search.DeadlineReached"]==1,"A zero budget returned a pose.");
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            RequireThrows<OperationCanceledException>(()=>tool.ExecuteWithTimeBudget(shape,100,cancel.Token));
            int missed=0, boundary=0;double exhaustiveMs=0,coarseMs=0;
            for(int angle=-12;angle<=12;angle+=4)
            {
                using var frame=new Mat(84,100,MatType.CV_8UC1,Scalar.All(0));Place(frame,shape,32,24);
                using var rotation=Cv2.GetRotationMatrix2D(new Point2f(48,40),angle,1);
                using var source=new Mat();Cv2.WarpAffine(frame,source,rotation,frame.Size(),InterpolationFlags.Linear);
                p.USE_COARSE_TO_FINE_ANGLE_SEARCH=false;
                var sw=Stopwatch.StartNew();using var exact=tool.ExecuteWithTimeBudget(source,10000);exhaustiveMs+=sw.Elapsed.TotalMilliseconds;
                Require(exact.Success && tool.results.Count==1 && Math.Abs(tool.results[0].Angle-angle)<=4,"Reference angle grid failed.");
                boundary+=(int)exact.Metrics["Search.MatchesAtAngleLimit"];
                p.USE_COARSE_TO_FINE_ANGLE_SEARCH=true;
                sw.Restart();using var coarse=tool.ExecuteWithTimeBudget(source,10000);coarseMs+=sw.Elapsed.TotalMilliseconds;
                Require(coarse.Metrics["Search.CoarseCandidates"]>coarse.Metrics["Search.CoarseCandidatesDiscarded"] &&
                    coarse.Metrics["Search.CoarseCandidatesDiscarded"]>0,"Coarse-angle trimming was not observed.");
                if(!coarse.Success || tool.results.Count!=1 || Math.Abs(tool.results[0].Angle-angle)>4) missed++;
            }
            Require(boundary>=1,"Selected limit pose was not reported.");
            Console.WriteLine($"Search grid n=7; coarse misses={missed}; exhaustiveMs={exhaustiveMs:F3}; coarseMs={coarseMs:F3}; limit={boundary}");
        }
        private static CaliperMeasurementEvidence Line(double x,double y,double nx,double ny)
        {
            var stations=Enumerable.Range(-30,61).Select((s,i)=>
            {
                var pt=new Point2d(x-ny*s,y+nx*s);
                return new CaliperStationEvidence(i,pt,new Point2d(nx,ny),1,1,1,CaliperStationStatus.EdgeFound,point:pt);
            }).ToArray();
            return new CaliperMeasurementEvidence(new Size(100,100),CaliperShape.Line,stations,Enumerable.Range(0,61).ToArray(),Array.Empty<int>(),
                new CaliperLineGeometry(x,y,nx,ny),null,0,0,null,null,CaliperAcceptance.Accepted,"fixture",1e-10);
        }
        private static void FixtureSensitivity()
        {
            var pivot=new Point2d(50,50);var dx=new Point2d(1,0);
            var left=Line(42,50,1,0);var right=Line(62,50,1,0);
            var poses=new[]{new MatchingCoordinateTransform(pivot,pivot,0,1),new MatchingCoordinateTransform(pivot,new Point2d(53,49),7,1)};
            var widths=CaliperPoseSensitivity.SectionWidths(left,right,pivot,dx,1,1,poses);
            Require(Math.Abs(widths.MinimumWidthPx.Value-20)<1e-9 && Math.Abs(widths.MaximumWidthPx.Value-20/Math.Cos(7*Math.PI/180))<1e-9,"Width envelope differs from independent intersections.");
            var horizontal=Line(42,53,0,1);
            var cross=CaliperPoseSensitivity.Intersections(left,horizontal,poses);
            var expected=poses[1].InverseTransformPoint(new Point2d(42,53));
            Require(cross.Probes[1].FixtureIntersection.Value.DistanceTo(expected)<1e-10 && cross.MinimumFixtureCoordinate.HasValue,"Fixture intersection range differs.");
            var near=CaliperPoseSensitivity.Intersections(left,Line(43,50,1,1e-10),poses);
            Require(!near.MinimumFixtureCoordinate.HasValue && near.Probes.All(p=>p.Intersection.Status==CaliperPairGeometryStatus.IllConditionedLines),"Nearly parallel lines returned a fixture range.");
            var outside=new MatchingCoordinateTransform(pivot,new Point2d(50,99),0,1);
            Require(!CaliperPoseSensitivity.SectionWidths(left,right,pivot,dx,1,1,new[]{poses[0],outside}).MaximumWidthPx.HasValue,"A partially unsupported envelope was published.");
        }
        private static void Noise()
        {
            foreach(int contrast in new[]{0,35,100})
            foreach(double blur in new[]{.8,1.4})
            foreach(int ramp in new[]{0,2})
            {
                using var frame=new Mat(65,85,MatType.CV_8UC1);
                for(int x=0;x<frame.Width;x++)
                {
                    double offset=x-42.2,step=contrast/(1+Math.Exp(-offset/blur));
                    byte gray=(byte)Math.Clamp((int)Math.Round(65+ramp*(x-18)*.12+step),0,255);
                    using var col=frame.Col(x);col.SetTo(Scalar.All(gray));
                }
                double? prior=null;
                bool? priorSuccess=null;
                foreach(double k in new[]{0d,3d})
                {
                    var p=new RotatedCaliperToolProperty{CenterX=42,CenterY=32,AngleDegrees=-90,StationCount=9,StationPitch=2,ScanLength=28,
                        ScanSampleCount=29,TangentSampleCount=1,Polarity=CaliperPolarity.Rising,MinimumContrast=2,ContrastNoiseMultiplier=k};
                    using var tool=new RotatedCaliperTool();tool.SetProperty(p);
                    using var result=tool.Execute(frame);var obs=result.CaliperMeasurement;
                    Require(obs!=null && obs.Stations.All(s=>s.EffectiveMinimumContrast>=2 && s.ContrastNoiseEstimate.HasValue==(k>0)),"Missing threshold evidence.");
                    if(contrast==0){Require(!result.Success,"A flat or ramp-only image produced a line.");continue;}
                    if(priorSuccess.HasValue) Require(priorSuccess.Value==result.Success,"Noise adaptation changed the quantized fixture decision.");
                    priorSuccess=result.Success;
                    if (!result.Success)
                    {
                        Require(obs.Stations.All(s=>s.Status==CaliperStationStatus.FlatPeak || s.Status==CaliperStationStatus.Ambiguous),
                            "An unmeasurable authored edge must explain its tied sampled peak.");
                        continue;
                    }
                    Require(Math.Abs(obs.Line.CenterX-42.2)<1.5,"Measured edge was outside the analytic tolerance.");
                    if(prior.HasValue) Require(Math.Abs(prior.Value-obs.Line.CenterX)<1e-9,"Known edge unexpectedly changed.");
                    prior=obs.Line.CenterX;
                }
            }
            using var noiseImage=new Mat(65,85,MatType.CV_8UC1);
            var random=new Random(41);
            for(int x=0;x<noiseImage.Width;x++) { using var column=noiseImage.Col(x); column.SetTo(Scalar.All(110+random.Next(-7,8))); }
            var noisy=new RotatedCaliperToolProperty{CenterX=42,CenterY=32,AngleDegrees=-90,StationCount=9,ScanLength=28,
                ScanSampleCount=29,TangentSampleCount=1,MinimumContrast=1,ContrastNoiseMultiplier=12};
            using var detector=new RotatedCaliperTool();detector.SetProperty(noisy);
            using var rejected=detector.Execute(noiseImage);
            Require(!rejected.Success && rejected.CaliperMeasurement.Stations.All(s=>s.EffectiveMinimumContrast>10),
                "A noisy no-edge profile was not rejected with an increased threshold.");
        }
    }
}
