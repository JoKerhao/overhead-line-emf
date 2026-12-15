using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace OverheadField {
    static class ContourVerify {
        static void Assert(bool pass,string message){if(!pass)throw new Exception(message);}
        static AreaResult Analytic(Func<double,double,double> function,double start,double end,double step){
            double[] axis=Engine.Grid(start,end,step);var r=new AreaResult{X=axis,Y=axis,Area=new AreaSettings{XMin=start,XMax=end,YMin=start,YMax=end,StepX=step,StepY=step},Conductors=new List<ConductorPosition>(),Points=new List<AreaPoint>()};
            foreach(double y in axis)foreach(double x in axis){double z=function(x,y);r.Points.Add(new AreaPoint{X=x,Y=y,E=z,B=z});}return r;
        }
        static double PolygonArea(ContourVertex[] p){double area=0;for(int i=0;i<p.Length;i++)area+=p[i].X*p[(i+1)%p.Length].Y-p[(i+1)%p.Length].X*p[i].Y;return Math.Abs(area)/2;}
        public static void Run(string folder){
            Directory.CreateDirectory(folder);var timer=System.Diagnostics.Stopwatch.StartNew();
            var plane=Analytic((x,y)=>3*x+4*y,0,4,.25);var pm=ContourMesh.Build(plane,false,new[]{5.0,10.0,15.0},null);
            Assert(pm.Paths.Count==3,"线性平面的三条等值线不连续。");
            double planeError=pm.Paths.Max(p=>p.Vertices.Max(v=>Math.Abs(3*v.X+4*v.Y-p.Level)));Assert(planeError<1e-10,"等值线线性插值错误。");
            double covered=pm.Polygons.Sum(p=>PolygonArea(p.Vertices));Assert(Math.Abs(covered-16)<1e-9,"分级色块存在遗漏或重复面积。");
            var radial=ContourMesh.Build(Analytic((x,y)=>x*x+y*y,-4,4,.25),false,new[]{1.0,4.0,9.0},null);
            Assert(radial.Paths.Count==3,"圆形解析场的闭合等值线数量错误。");foreach(var path in radial.Paths)Assert(Math.Abs(path.Vertices.First().X-path.Vertices.Last().X)+Math.Abs(path.Vertices.First().Y-path.Vertices.Last().Y)<1e-8,"圆形等值线未闭合。");
            var s=Settings.Synthetic();var area=new AreaSettings{XMin=-50,XMax=50,YMin=0,YMax=40,StepX=.5,StepY=.1};var r=AreaEngine.Calculate(s,area,null,null);
            Assert(r.Points.Count==Engine.Grid(area.XMin,area.XMax,area.StepX).Length*Engine.Grid(area.YMin,area.YMax,area.StepY).Length,"演示范围的二维网格点数错误。");int masked=r.Points.Count(p=>!p.E.HasValue);Assert(masked>0,"导线中心未留空。");
            var line=Engine.Calculate(s);double maxE=0,maxB=0;foreach(var p in line.Points){var q=r.Points.Single(v=>Math.Abs(v.X-p.X)<1e-10&&Math.Abs(v.Y-1.5)<1e-10);maxE=Math.Max(maxE,Math.Abs(q.E.Value-p.E));maxB=Math.Max(maxB,Math.Abs(q.B.Value-p.B));}Assert(maxE<1e-7&&maxB<1e-9,"二维1.5m切片与原断面不一致。");
            var e=ContourMesh.Build(r,false,AreaEngine.ReportE,null);var b=ContourMesh.Build(r,true,AreaEngine.ReportB,null);Assert(e.SkippedCells>0&&b.SkippedCells==e.SkippedCells,"导线相交单元未屏蔽。");
            foreach(var path in e.Paths.Concat(b.Paths))foreach(var p in path.Vertices)Assert(!AreaEngine.Masked(p.X,p.Y,r.Conductors),"等值线穿入导线等效截面。");
            bool cancelled=false;try{AreaEngine.Calculate(s,area,null,()=>true);}catch(OperationCanceledException){cancelled=true;}Assert(cancelled,"取消标志无效。");
            bool rejected=false;try{AreaEngine.Calculate(s,new AreaSettings{StepX=.01,StepY=.01},null,null);}catch(ArgumentException){rejected=true;}Assert(rejected,"未拒绝超大网格。");
            rejected=false;try{AreaEngine.ParseLevels("1,1,2");}catch(ArgumentException){rejected=true;}Assert(rejected,"未拒绝重复分级值。");
            var tail=AreaEngine.Calculate(s,new AreaSettings{XMin=-2,XMax=2,YMin=0,YMax=2,StepX=.3,StepY=.7},null,null);Assert(tail.X.Last()==2&&tail.Y.Last()==2,"二维网格遗漏范围终点。");
            for(int count=1;count<=4;count++){var multi=Settings.Synthetic();multi.CircuitCount=count;var check=AreaEngine.Calculate(multi,new AreaSettings{YMax=30,StepX=5,StepY=5},null,null);Assert(check.Points.Any(p=>p.E.HasValue&&p.B.HasValue),"多回二维计算失败。");}
            var setup=new ContourSetup{SchemaVersion=1,Inputs=s,Area=area,ElectricLevels=AreaEngine.ReportE,MagneticLevels=AreaEngine.ReportB,Style=0};
            Files.Json(Path.Combine(folder,"双回合成演示_二维参数.json"),setup);
            Files.Json(Path.Combine(folder,"二维完整结果.json"),new ContourExport{Setup=setup,Result=r,Interpolation="三角形线性插值；与导线等效截面相交的单元屏蔽。"});
            AreaEngine.Csv(Path.Combine(folder,"二维网格数据.csv"),r);Assert(File.ReadAllLines(Path.Combine(folder,"二维网格数据.csv"),Encoding.UTF8).Length==r.Points.Count+1,"CSV网格导出行数错误。");
            foreach(bool magnetic in new[]{false,true})foreach(int style in new[]{0,1,2})ContourDrawing.Png(Path.Combine(folder,(magnetic?"磁场":"电场")+(style==0?"_彩色分级图":style==1?"_带数值等值线图":"_彩色叠加等值线图")+".png"),r,magnetic?b:e,magnetic,style);
            Files.Json(Path.Combine(folder,"边界复算点.json"),new {Electric=e.Paths.Where(p=>p.Level==4000).ToArray(),Magnetic=b.Paths.Where(p=>p.Level==100).ToArray()});
            foreach(float scale in new[]{1f,1.25f,1.5f,1.75f,2f})using(var form=new ContourForm(s,scale)){try{form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-30000,-30000);form.Show();Application.DoEvents();form.VerifyCapture(r,e,b,folder,scale);form.Close();}catch(Exception ex){File.WriteAllText(Path.Combine(folder,"界面流程失败.txt"),"Scale="+scale+"\n"+ex,Encoding.UTF8);throw;}}
            timer.Stop();Files.Json(Path.Combine(folder,"二维验证结果.json"),new {Passed=true,Version="2.0.0",GridPoints=r.Points.Count,MaskedPoints=masked,MaskedCells=e.SkippedCells,SlicePoints=line.Points.Count,MaxSliceEDifference=maxE,MaxSliceBDifference=maxB,LinearContourResidual=planeError,LinearFilledArea=covered,ClosedRadialContours=radial.Paths.Count,ElectricContourPaths=e.Paths.Count,MagneticContourPaths=b.Paths.Count,ElapsedSeconds=timer.Elapsed.TotalSeconds,Checks=new[]{"二维与原断面逐点一致","导线截面留空与单元屏蔽","解析平面等值线位置与色块面积","解析径向场等值线闭合","1至4回二维计算","超大网格与非法分级拦截","取消计算","非整除步长包含终点","CSV与PNG输出","100/125/150/175/200%界面模拟","后台计算按钮实际流程","二维参数保存读取","参数变化后旧结果禁用"}});
        }
    }
}
