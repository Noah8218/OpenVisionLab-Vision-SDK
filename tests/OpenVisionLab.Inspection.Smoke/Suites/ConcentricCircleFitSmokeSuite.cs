using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class ConcentricCircleFitSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Grouped concentric circles complementary chords and unconstraining groups",Chords);
            yield return new SmokeCase("Grouped concentric circles partial arcs, symmetry, scaling and mislabeled residual",Arcs);
            yield return new SmokeCase("Grouped concentric circles rank loss, invalid points, cancellation and recovery",Limits);
        }
        private static void Chords()
        {
            // The horizontal and vertical chord bisectors determine the two coordinates of the center.
            var horizontal=new[]{new Point2d(-1,-3),new Point2d(9,-3)};
            var vertical=new[]{new Point2d(4,-13),new Point2d(4,7)};
            var singleton=new[]{new Point2d(1e200,-1e200)};
            IReadOnlyList<Point2d>[] groups={horizontal,vertical,Array.Empty<Point2d>(),singleton};
            var e=ConcentricCircleFit.Evaluate(groups);
            Require(e.Status=="Fitted" && e.WithinRingConstraints==2 && e.ConditionRatio>0 && e.Rings[2].PointCount==0 && e.Rings[2].Radius==null,
                "Lost chord, empty group or rank evidence.");
            RequireApproximately(e.Center.Value.X,4,1e-12,"Wrong horizontal bisector.");
            RequireApproximately(e.Center.Value.Y,-3,1e-12,"Wrong vertical bisector.");
            RequireApproximately(e.Rings[0].Radius.Value,5,1e-12,"First radius.");
            RequireApproximately(e.Rings[1].Radius.Value,10,1e-12,"Second radius.");
            RequireApproximately(e.Rings[3].Radius.Value/1e200,Math.Sqrt(2),1e-12,"Remote singleton changed the common fit.");
            horizontal[0]=default;
            Require(e.Rings[0].Radius.Value==5,"Caller storage leaked into the result.");
        }
        private static Point2d[] Arc(double cx,double cy,double radius,int start,int count)
            =>Enumerable.Range(start,count).Select(i=>new Point2d(cx+radius*Math.Cos(i*Math.PI/180),cy+radius*Math.Sin(i*Math.PI/180))).ToArray();
        private static void Arcs()
        {
            foreach(double scale in new[]{1e-180,1d,1e180})
            {
                var groups=new IReadOnlyList<Point2d>[] {Arc(11*scale,-8*scale,7*scale,310,75),Arc(11*scale,-8*scale,15*scale,80,80)};
                var e=ConcentricCircleFit.Evaluate(groups);
                Require(e.Status=="Fitted" && e.WithinRingConstraints==153,"Partial circles lost rank after a similarity transform.");
                RequireApproximately(e.Center.Value.X/scale,11,1e-11,"Partial common center X.");
                RequireApproximately(e.Center.Value.Y/scale,-8,1e-11,"Partial common center Y.");
                RequireApproximately(e.Rings[0].Radius.Value/scale,7,1e-11,"Partial first radius.");
                Require(e.Rings.All(g=>g.MaximumResidual/scale<1e-11),"Exact arcs have nonzero geometric residual.");
            }
            var mismatch=ConcentricCircleFit.Evaluate(new IReadOnlyList<Point2d>[] {Arc(0,0,10,0,360),Arc(3,0,20,0,360)});
            Require(mismatch.Status=="Fitted" && mismatch.Rings.All(r=>r.RmsResidual>.1),"Distinct ring centers were treated as exact concentric geometry.");
        }
        private static void Limits()
        {
            var parallel=new IReadOnlyList<Point2d>[] {new[]{new Point2d(0,0),new Point2d(2,0)},new[]{new Point2d(1,90),new Point2d(8,90)}};
            Require(ConcentricCircleFit.Evaluate(parallel).Status=="IllConditionedGeometry","Between-ring offsets falsely supplied rank.");
            Require(ConcentricCircleFit.Evaluate(new IReadOnlyList<Point2d>[] {new[]{new Point2d(0,0)},new[]{new Point2d(3,8)}}).Center==null,"Two independent intercepts located a center.");
            Require(ConcentricCircleFit.Evaluate(new IReadOnlyList<Point2d>[] {Enumerable.Repeat(new Point2d(1,1),4).ToArray()}).Rings[0].Radius==null,"Repeated points fabricated a circle.");
            RequireThrows<ArgumentOutOfRangeException>(()=>ConcentricCircleFit.Evaluate(new IReadOnlyList<Point2d>[] {new[]{new Point2d(double.NaN,0)}}));
            RequireThrows<ArgumentOutOfRangeException>(()=>ConcentricCircleFit.Evaluate(parallel,1));
            RequireThrows<OperationCanceledException>(()=>ConcentricCircleFit.Evaluate(parallel,1e-12,new CancellationToken(true)));
            var single=ConcentricCircleFit.Evaluate(new IReadOnlyList<Point2d>[] {Arc(420,380,130,0,360)});
            Require(single.Status=="Fitted" && single.Rings[0].PointCount==360 && single.Rings[0].MaximumResidual<2e-12,"Valid single-ring retry failed.");
        }
    }
}
