using System;
using System.Threading;
using System.Collections.Generic;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class RegisteredMaskAreaSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Registered mask area: nearest-rank excess on an off-step trailing window", Trailing);
            yield return new SmokeCase("Registered mask area: per-window validity, tied windows and exact union", Support);
            yield return new SmokeCase("Registered mask area: direct summation agrees on varied masks and dimensions", Direct);
            yield return new SmokeCase("Registered mask area: invalid geometry, types, quantiles and cancellation", InvalidInputs);
        }

        private static void Trailing()
        {
            using var empty = new Mat(6, 8, MatType.CV_8UC1, Scalar.Black);
            using var one = empty.Clone();
            using var four = empty.Clone();
            one.Set(5, 7, (byte)17);
            for (int y = 4; y < 6; y++)
            for (int x = 6; x < 8; x++) four.Set(y, x, (byte)255);
            using var validBacking = new Mat(9, 17, MatType.CV_8UC1, Scalar.All(7));
            using var valid = validBacking.SubMat(new Rect(4, 1, 8, 6));
            var model = RegisteredMaskAreaModel.Teach(new[] { four, empty, one }, new[] { valid, valid, valid }, 3, 2, 3, .5);
            one.SetTo(Scalar.White);
            four.SetTo(Scalar.Black);
            using var imageBacking = new Mat(10, 13, MatType.CV_8UC1, Scalar.Black);
            using var measured = imageBacking.SubMat(new Rect(2, 2, 8, 6));
            for (int y = 3; y < 6; y++)
            for (int x = 5; x < 8; x++) measured.Set(y, x, (byte)21);
            var result = model.Measure(measured, valid);
            Require(result.Measured && result.EligibleWindows == 12 && result.Window == new Rect(5, 3, 3, 3),
                "The true trailing start was omitted or duplicated.");
            Require(result.Area == 9 && result.NormalArea == 1 && result.Score == 8, "Expected 9 observed minus median 1.");
        }

        private static void Support()
        {
            using var zero = new Mat(3, 5, MatType.CV_8UC1, Scalar.Black);
            using var all = new Mat(3, 5, MatType.CV_8UC1, Scalar.All(1));
            using var train = all.Clone();
            train.Set(1, 1, (byte)0);
            var model = RegisteredMaskAreaModel.Teach(new[] {zero, zero}, new[] {all, train}, 2, 2, 2, .9);
            using var observed = all.Clone();
            observed.Set(2, 4, (byte)0);
            var result = model.Measure(all, observed);
            Require(result.EligibleWindows == 3 && result.Window == new Rect(2,0,2,2) && result.Score == 4,
                "A hole in training or measurement support must disqualify the whole window, and ties are row-major.");
            observed.SetTo(Scalar.Black);
            using var union = result.CreateSupportMask();
            for (int y = 0; y < 3; y++)
            for (int x = 0; x < 5; x++)
                Require(union.At<byte>(y, x) == (x >= 2 && !(x == 4 && y == 2) ? 255 : 0), "Unexpected support union.");
            union.SetTo(Scalar.Black);
            using var second = result.CreateSupportMask();
            Require(second.At<byte>(0,2) == 255, "Result masks must be caller-owned.");
            var none = model.Measure(all, observed);
            using var noSupport = none.CreateSupportMask();
            Require(!none.Measured && none.EligibleWindows == 0 && !none.Score.HasValue && !none.Window.HasValue
                && !none.Area.HasValue && !none.NormalArea.HasValue && Cv2.CountNonZero(noSupport) == 0, "Unsupported input is unmeasured.");
            var noExcess = RegisteredMaskAreaModel.Teach(new[] {all}, new[] {all}, 2, 2, 1, 1).Measure(zero, all);
            Require(noExcess.Measured && noExcess.Score == 0 && noExcess.Area == 0 && noExcess.NormalArea == 4,
                "A complete observation below its normal area must return a measured zero score.");
        }

        private static void Direct()
        {
            var random = new Random(7149);
            for (int trial = 0; trial < 24; trial++)
            {
                int width = random.Next(3,10), height = random.Next(3,9), side = random.Next(1,Math.Min(width,height)+1);
                int step = random.Next(1,side+1), minimum = random.Next(1,4);
                double quantile = (trial%3+1)/3.0;
                var masks = new Mat[4]; var valid = new Mat[4];
                try
                {
                    for (int f = 0; f < 4; f++)
                    {
                        masks[f] = new Mat(height,width,MatType.CV_8UC1);
                        valid[f] = new Mat(height,width,MatType.CV_8UC1);
                        for (int y=0;y<height;y++)
                        for (int x=0;x<width;x++)
                        {
                            masks[f].Set(y,x,(byte)(random.Next(3) == 0 ? 3 : 0));
                            valid[f].Set(y,x,(byte)(random.Next(17) == 0 ? 0 : 2));
                        }
                    }
                    var model = RegisteredMaskAreaModel.Teach(new ArraySegment<Mat>(masks,0,3),new ArraySegment<Mat>(valid,0,3),
                        side,step,minimum,quantile);
                    var actual=model.Measure(masks[3],valid[3]);
                    int count=0; int? best=null, area=null, normal=null; Rect? winner=null;
                    var support=new bool[height,width];
                    for(int y=0;y<=height-side;y++)
                    for(int x=0;x<=width-side;x++)
                    {
                        if ((x%step!=0 && x!=width-side) || (y%step!=0 && y!=height-side)) continue;
                        var counts=new List<int>(); int? current=null;
                        for (int f=0;f<4;f++)
                        {
                            int sum=0; bool complete=true;
                            for(int dy=0;dy<side;dy++)
                            for(int dx=0;dx<side;dx++)
                            {
                                if(valid[f].At<byte>(y+dy,x+dx)==0) complete=false;
                                if(masks[f].At<byte>(y+dy,x+dx)!=0) sum++;
                            }
                            if(!complete) continue;
                            if(f==3) current=sum; else counts.Add(sum);
                        }
                        if(!current.HasValue || counts.Count<minimum) continue;
                        count++;
                        for(int dy=0;dy<side;dy++)
                        for(int dx=0;dx<side;dx++) support[y+dy,x+dx]=true;
                        counts.Sort(); int level=counts[(int)Math.Ceiling(counts.Count*quantile)-1];
                        int score=Math.Max(0,current.Value-level);
                        if(!best.HasValue || score>best.Value) {best=score;area=current;normal=level;winner=new Rect(x,y,side,side);}
                    }
                    Require(actual.Score==best && actual.Area==area && actual.NormalArea==normal &&
                        actual.EligibleWindows==count && actual.Window==winner, "Direct enumeration disagrees with summed-area counts.");
                    using var union=actual.CreateSupportMask();
                    for(int y=0;y<height;y++)
                    for(int x=0;x<width;x++) Require((union.At<byte>(y,x)!=0)==support[y,x],"Unsupported pixel in union.");
                }
                finally {foreach(var m in masks)m?.Dispose();foreach(var m in valid)m?.Dispose();}
            }
        }

        private static void InvalidInputs()
        {
            using var mask=new Mat(3,4,MatType.CV_8UC1,Scalar.All(1));
            using var wrongType=new Mat(3,4,MatType.CV_32FC1,Scalar.Black);
            using var wrongShape=new Mat(4,3,MatType.CV_8UC1,Scalar.Black);
            var one=new[] {mask};
            RequireThrows<ArgumentNullException>(()=>RegisteredMaskAreaModel.Teach(null,one,2,1,1,1));
            RequireThrows<ArgumentNullException>(()=>RegisteredMaskAreaModel.Teach(one,null,2,1,1,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,0,1,1,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,int.MaxValue,1,1,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,0,1,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,3,1,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,1,0,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,1,2,1));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,1,1,double.NaN));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,1,1,0));
            RequireThrows<ArgumentOutOfRangeException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,1,1,double.PositiveInfinity));
            RequireThrows<ArgumentException>(()=>RegisteredMaskAreaModel.Teach(one,Array.Empty<Mat>(),2,1,1,1));
            RequireThrows<ArgumentException>(()=>RegisteredMaskAreaModel.Teach(one,new[] {wrongType},2,1,1,1));
            var m=RegisteredMaskAreaModel.Teach(one,one,2,1,1,1);
            RequireThrows<ArgumentException>(()=>m.Measure(mask,wrongShape));
            RequireThrows<ArgumentException>(()=>m.Measure(wrongType,mask));
            var cancel=new CancellationToken(true);
            RequireThrows<OperationCanceledException>(()=>RegisteredMaskAreaModel.Teach(one,one,2,1,1,1,cancel));
            RequireThrows<OperationCanceledException>(()=>m.Measure(mask,mask,cancel));
        }
    }
}
