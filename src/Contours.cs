using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace OverheadField {
    public sealed class AreaSettings {
        public double XMin {get;set;} public double XMax {get;set;}
        public double YMin {get;set;} public double YMax {get;set;}
        public double StepX {get;set;} public double StepY {get;set;}
        public AreaSettings(){XMin=-70;XMax=70;YMin=0;YMax=70;StepX=.5;StepY=.5;}
    }
    public sealed class AreaPoint {
        public double X {get;set;} public double Y {get;set;}
        public double? E {get;set;} public double? B {get;set;}
    }
    public sealed class ConductorPosition {
        public double X {get;set;} public double Y {get;set;} public double Radius {get;set;} public string Label {get;set;}
    }
    public sealed class AreaResult {
        public string ApplicationVersion {get;set;} public string CalculatedAt {get;set;}
        public Settings Inputs {get;set;} public AreaSettings Area {get;set;}
        public double[] X {get;set;} public double[] Y {get;set;}
        public List<AreaPoint> Points {get;set;} public List<ConductorPosition> Conductors {get;set;}
        public string Convention {get;set;}
    }
    public static class AreaEngine {
        public static readonly double[] ReportE={1000,2000,4000,8000,16000,20000,30000,40000,100000,200000};
        public static readonly double[] ReportB={.5,1,5,10,50,100,500,1000,5000,6000};
        public static string LevelText(double[] values){return String.Join(", ",values.Select(x=>x.ToString("G10",CultureInfo.InvariantCulture)));}
        public static double[] ParseLevels(string text){
            string[] words=text.Replace('，',',').Replace('；',',').Split(new[]{',',';',' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            if(words.Length<1||words.Length>16)throw new ArgumentException("每组等值线请输入1至16个分级值，用逗号分隔。");
            var values=words.Select(w=>MainForm.Number(w,"等值线分级值")).ToArray();
            for(int i=0;i<values.Length;i++)if(values[i]<=0||(i>0&&values[i]<=values[i-1]))throw new ArgumentException("等值线分级值必须大于0，并按从小到大排列，不能重复。");
            return values;
        }
        public static List<ConductorPosition> Positions(Settings s){
            if(s==null||s.Circuits==null||s.CircuitCount<1||s.CircuitCount>4||s.Circuits.Count<s.CircuitCount)throw new ArgumentException("回路参数不完整。");
            var list=new List<ConductorPosition>();
            for(int i=0;i<s.CircuitCount;i++){
                var c=s.Circuits[i];if(c==null||c.PhaseOrder==null||c.PhaseOrder.Length!=3)throw new ArgumentException("相序参数不完整。");
                double[] x={c.XTop,c.XMiddle,c.XBottom},y={c.BottomHeight+c.GapLower+c.GapUpper,c.BottomHeight+c.GapLower,c.BottomHeight};
                for(int j=0;j<3;j++)list.Add(new ConductorPosition{X=x[j],Y=y[j],Radius=c.Radius,Label=(i+1)+c.PhaseOrder[j].ToString()});
            }return list;
        }
        public static bool Masked(double x,double y,List<ConductorPosition> wires){return wires.Any(w=>(x-w.X)*(x-w.X)+(y-w.Y)*(y-w.Y)<=w.Radius*w.Radius*(1+1e-12));}
        public static bool CellMasked(double xmin,double xmax,double ymin,double ymax,List<ConductorPosition> wires){
            foreach(var w in wires){double x=Math.Max(xmin,Math.Min(xmax,w.X)),y=Math.Max(ymin,Math.Min(ymax,w.Y));if((x-w.X)*(x-w.X)+(y-w.Y)*(y-w.Y)<=w.Radius*w.Radius*(1+1e-12))return true;}return false;
        }
        public static AreaResult Calculate(Settings inputs,AreaSettings area,Action<int> progress,Func<bool> cancelled){
            if(area==null||area.XMax<=area.XMin||area.YMax<=area.YMin||area.YMin<0)throw new ArgumentException("二维范围必须满足X终点>起点、Y终点>起点，且高度不小于0。");
            double[] xs=Engine.Grid(area.XMin,area.XMax,area.StepX),ys=Engine.Grid(area.YMin,area.YMax,area.StepY);
            if((long)xs.Length*ys.Length>250000)throw new ArgumentException("二维网格最多250000点，请缩小范围或增大步长。");
            var source=Files.Clone(inputs);var wires=Positions(source);
            // Validate the common field model at a point above all wires before masking anything.
            var probe=Files.Clone(source);probe.Direction="Horizontal";probe.XStart=probe.XEnd=0;probe.YStart=Math.Max(0,wires.Max(w=>w.Y+Math.Abs(w.Radius))+10);probe.Step=1;Engine.Calculate(probe);
            var result=new AreaResult {ApplicationVersion="2.0.0",CalculatedAt=DateTimeOffset.Now.ToString("o"),Inputs=source,Area=area,X=xs,Y=ys,Points=new List<AreaPoint>(xs.Length*ys.Length),Conductors=wires,Convention="E：电场有效值 V/m；B：磁感应强度有效值 μT。导线等效截面内的点为空值；与等效截面相交的网格单元不绘制或插值。"};
            for(int j=0;j<ys.Length;j++){
                if(cancelled!=null&&cancelled())throw new OperationCanceledException();
                var row=xs.Select(x=>new AreaPoint{X=x,Y=ys[j]}).ToArray();int a=0;
                while(a<xs.Length){
                    if(Masked(xs[a],ys[j],wires)){a++;continue;}
                    int b=a;while(b+1<xs.Length&&!Masked(xs[b+1],ys[j],wires))b++;
                    var line=Files.Clone(source);line.Direction="Horizontal";line.XStart=xs[a];line.XEnd=xs[b];line.YStart=ys[j];line.Step=area.StepX;
                    var field=Engine.Calculate(line);if(field.Points.Count!=b-a+1)throw new Exception("二维网格与断面取点不一致。");
                    for(int k=a;k<=b;k++){row[k].E=field.Points[k-a].E;row[k].B=field.Points[k-a].B;}a=b+1;
                }
                result.Points.AddRange(row);if(progress!=null)progress((j+1)*65/ys.Length);
            }if(!result.Points.Any(p=>p.E.HasValue))throw new ArgumentException("范围内没有可计算的导线外部网格点，请调整范围或步长。");return result;
        }
        public static void Csv(string path,AreaResult r){
            using(var writer=new StreamWriter(path,false,new UTF8Encoding(true))){writer.WriteLine("横向X(m),离地Y(m),电场有效值(V/m),磁感应强度有效值(μT),状态");foreach(var p in r.Points)writer.WriteLine(String.Join(",",new[]{p.X.ToString("G17",CultureInfo.InvariantCulture),p.Y.ToString("G17",CultureInfo.InvariantCulture),p.E.HasValue?p.E.Value.ToString("G17",CultureInfo.InvariantCulture):"",p.B.HasValue?p.B.Value.ToString("G17",CultureInfo.InvariantCulture):"",p.E.HasValue?"有效":"导线等效截面内，未计算"}));}
        }
    }
    public struct ContourVertex {
        public double X,Y,Z;
        public ContourVertex(double x,double y,double z){X=x;Y=y;Z=z;}
    }
    public sealed class ContourPolygon {public int Band;public ContourVertex[] Vertices;}
    public sealed class ContourPath {public double Level;public List<ContourVertex> Vertices;}
    sealed class ContourSegment {public ContourVertex A,B;public bool Used;}
    public sealed class ContourMesh {
        public double[] Levels;public List<ContourPolygon> Polygons=new List<ContourPolygon>();public List<ContourPath> Paths=new List<ContourPath>();public int SkippedCells;
        static ContourVertex Cross(ContourVertex a,ContourVertex b,double z){double t=(z-a.Z)/(b.Z-a.Z);return new ContourVertex(a.X+t*(b.X-a.X),a.Y+t*(b.Y-a.Y),z);}
        static List<ContourVertex> Clip(List<ContourVertex> polygon,double z,bool above){
            var output=new List<ContourVertex>();if(polygon.Count==0)return output;var previous=polygon[polygon.Count-1];bool was=above?previous.Z>=z:previous.Z<=z;
            foreach(var current in polygon){bool inside=above?current.Z>=z:current.Z<=z;if(inside!=was)output.Add(Cross(previous,current,z));if(inside)output.Add(current);previous=current;was=inside;}return output;
        }
        static int Band(double v,double[] levels){int k=0;while(k<levels.Length&&v>=levels[k])k++;return k;}
        void Triangle(ContourVertex[] v,List<ContourSegment>[] segments){
            double min=v.Min(p=>p.Z),max=v.Max(p=>p.Z);int first=Band(min,Levels),last=Band(max,Levels);
            for(int band=first;band<=last;band++){
                var polygon=new List<ContourVertex>(v);if(band>0)polygon=Clip(polygon,Levels[band-1],true);if(band<Levels.Length)polygon=Clip(polygon,Levels[band],false);
                if(polygon.Count>=3)Polygons.Add(new ContourPolygon{Band=band,Vertices=polygon.ToArray()});
            }
            for(int k=0;k<Levels.Length;k++){
                double z=Levels[k];if(z<min||z>max)continue;var hits=new List<ContourVertex>();
                for(int e=0;e<3;e++){var a=v[e];var b=v[(e+1)%3];if((a.Z>=z)!=(b.Z>=z))hits.Add(Cross(a,b,z));}
                if(hits.Count==2&&Math.Abs(hits[0].X-hits[1].X)+Math.Abs(hits[0].Y-hits[1].Y)>1e-12)segments[k].Add(new ContourSegment{A=hits[0],B=hits[1]});
            }
        }
        static string Key(ContourVertex p){return p.X.ToString("F8",CultureInfo.InvariantCulture)+","+p.Y.ToString("F8",CultureInfo.InvariantCulture);}
        static List<ContourPath> Stitch(List<ContourSegment> edges,double level){
            var adjacency=new Dictionary<string,List<int>>();for(int i=0;i<edges.Count;i++)foreach(var p in new[]{edges[i].A,edges[i].B}){string key=Key(p);if(!adjacency.ContainsKey(key))adjacency[key]=new List<int>();adjacency[key].Add(i);}
            var paths=new List<ContourPath>();Action<int,ContourVertex> follow=delegate(int first,ContourVertex start){
                var points=new List<ContourVertex>{start};int edge=first;ContourVertex at=start;
                while(edge>=0&&!edges[edge].Used){var s=edges[edge];s.Used=true;var next=Key(s.A)==Key(at)?s.B:s.A;points.Add(next);at=next;edge=-1;foreach(int candidate in adjacency[Key(at)])if(!edges[candidate].Used){edge=candidate;break;}}
                paths.Add(new ContourPath{Level=level,Vertices=points});
            };
            foreach(var item in adjacency.Where(p=>p.Value.Count==1)){int index=item.Value[0];if(!edges[index].Used)follow(index,Key(edges[index].A)==item.Key?edges[index].A:edges[index].B);}
            for(int i=0;i<edges.Count;i++)if(!edges[i].Used)follow(i,edges[i].A);return paths;
        }
        public static ContourMesh Build(AreaResult r,bool magnetic,double[] levels,Func<bool> cancelled){
            var mesh=new ContourMesh{Levels=(double[])levels.Clone()};var segments=levels.Select(x=>new List<ContourSegment>()).ToArray();int nx=r.X.Length;
            for(int j=0;j<r.Y.Length-1;j++){
                if(cancelled!=null&&cancelled())throw new OperationCanceledException();
                for(int i=0;i<nx-1;i++){
                    var p=new[]{r.Points[j*nx+i],r.Points[j*nx+i+1],r.Points[(j+1)*nx+i+1],r.Points[(j+1)*nx+i]};
                    if(p.Any(q=>!q.E.HasValue||!q.B.HasValue)||AreaEngine.CellMasked(r.X[i],r.X[i+1],r.Y[j],r.Y[j+1],r.Conductors)){mesh.SkippedCells++;continue;}
                    var v=p.Select(q=>new ContourVertex(q.X,q.Y,magnetic?q.B.Value:q.E.Value)).ToArray();mesh.Triangle(new[]{v[0],v[1],v[2]},segments);mesh.Triangle(new[]{v[0],v[2],v[3]},segments);
                }
            }
            for(int k=0;k<levels.Length;k++)mesh.Paths.AddRange(Stitch(segments[k],levels[k]));return mesh;
        }
    }
    sealed class ContourBundle {public AreaResult Result;public ContourMesh Electric,Magnetic;}
    static class ContourDrawing {
        static readonly Color[] palette={Color.White,Color.FromArgb(100,240,245),Color.FromArgb(82,245,75),Color.FromArgb(255,255,95),Color.FromArgb(255,232,0),Color.FromArgb(255,175,0),Color.FromArgb(255,120,0),Color.FromArgb(255,48,40),Color.FromArgb(226,0,87),Color.FromArgb(153,0,168),Color.Black};
        static Color BandColor(int band,int n){return palette[(int)Math.Round((double)band*10/(n-1))];}
        static string F(double value){return value==0||(Math.Abs(value)>=.0001&&Math.Abs(value)<1e7)?value.ToString("0.####",CultureInfo.InvariantCulture):value.ToString("G5",CultureInfo.InvariantCulture);}
        public static void Draw(Graphics g,Rectangle bounds,AreaResult data,ContourMesh mesh,bool magnetic,int style){
            Draw(g,bounds,data,mesh,magnetic,style,.65f);
        }
        public static void Draw(Graphics g,Rectangle bounds,AreaResult data,ContourMesh mesh,bool magnetic,int style,float minimumScale){
            g.Clear(Color.White);g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float scale=Math.Max(minimumScale,Math.Min(bounds.Width/1200f,bounds.Height/820f));
            using(var title=new Font("Microsoft YaHei UI",21*scale,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var font=new Font("Microsoft YaHei UI",15*scale,FontStyle.Regular,GraphicsUnit.Pixel))
            using(var small=new Font("Microsoft YaHei UI",13*scale,FontStyle.Regular,GraphicsUnit.Pixel))
            using(var ink=new SolidBrush(Color.FromArgb(27,43,62)))
            using(var muted=new SolidBrush(Color.FromArgb(84,101,121))){
                if(data==null||mesh==null){g.DrawString("设置二维范围和分级值后，点击“计算二维场”",font,muted,30*scale,40*scale);return;}
                string unit=magnetic?"μT":"V/m",quantity=magnetic?"工频磁感应强度":"工频电场强度";
                g.DrawString(quantity+"等值线图",title,ink,30*scale,17*scale);
                using(var sf=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})g.DrawString(data.Inputs.Name+"  ·  "+data.Inputs.CircuitCount+"回  ·  "+unit,font,muted,new RectangleF(30*scale,52*scale,bounds.Width-60*scale,26*scale),sf);
                float legendX=94*scale,legendY=98*scale,legendW=bounds.Width-145*scale,legendH=18*scale;int bands=mesh.Levels.Length+1;
                float plotTop=170*scale;
                if(style==1){string caption="等值线 ("+unit+")："+String.Join("、",mesh.Levels.Select(F));float legendHeight=g.MeasureString(caption,small,(int)(bounds.Width-60*scale)).Height;g.DrawString(caption,small,ink,new RectangleF(30*scale,94*scale,bounds.Width-60*scale,legendHeight+4*scale));plotTop=Math.Max(plotTop,102*scale+legendHeight);}
                else{
                    g.DrawString(magnetic?"B (μT)":"E (V/m)",small,ink,10*scale,legendY-2*scale);
                    for(int i=0;i<bands;i++)using(var brush=new SolidBrush(BandColor(i,bands)))g.FillRectangle(brush,legendX+legendW*i/bands,legendY,legendW/bands+1,legendH);
                    g.DrawRectangle(Pens.Gray,legendX,legendY,legendW,legendH);
                    for(int i=0;i<mesh.Levels.Length;i++){string text=F(mesh.Levels[i]);SizeF s=g.MeasureString(text,small);float x=legendX+legendW*(i+1)/bands;float y=legendY+legendH+4*scale+(i%2)*16*scale;g.DrawString(text,small,ink,x-s.Width/2,y);}
                }
                double xmin=data.X.First(),xmax=data.X.Last(),ymin=data.Y.First(),ymax=data.Y.Last();
                RectangleF available=new RectangleF(88*scale,plotTop,Math.Max(20,bounds.Width-133*scale),Math.Max(20,bounds.Height-plotTop-78*scale));
                double pixelPerM=Math.Min(available.Width/(xmax-xmin),available.Height/(ymax-ymin));float w=(float)((xmax-xmin)*pixelPerM),h=(float)((ymax-ymin)*pixelPerM);
                RectangleF box=new RectangleF(available.Left+(available.Width-w)/2,available.Top+(available.Height-h)/2,w,h);
                Func<ContourVertex,PointF> toPoint=p=>new PointF(box.Left+(float)((p.X-xmin)*pixelPerM),box.Bottom-(float)((p.Y-ymin)*pixelPerM));
                GraphicsState state=g.Save();g.SetClip(box);g.SmoothingMode=SmoothingMode.None;
                if(style!=1){
                    var brushes=Enumerable.Range(0,bands).Select(i=>new SolidBrush(BandColor(i,bands))).ToArray();
                    try{foreach(var polygon in mesh.Polygons)g.FillPolygon(brushes[polygon.Band],polygon.Vertices.Select(toPoint).ToArray());}finally{foreach(var b in brushes)b.Dispose();}
                }
                var occupied=new List<RectangleF>();foreach(var wire in data.Conductors){var p=toPoint(new ContourVertex(wire.X,wire.Y,0));float radius=Math.Max(7*scale,(float)(wire.Radius*pixelPerM)+3*scale);occupied.Add(new RectangleF(p.X-radius,p.Y-radius,2*radius,2*radius));}g.SmoothingMode=SmoothingMode.AntiAlias;
                if(style!=0){
                    using(var pen=new Pen(style==1?Color.FromArgb(22,88,180):Color.FromArgb(70,45,63),Math.Max(.7f,scale*.85f)))foreach(var path in mesh.Paths){var points=path.Vertices.Select(toPoint).ToArray();if(points.Length>=2)g.DrawLines(pen,points);}
                    foreach(var path in mesh.Paths){
                        PointF[] points=path.Vertices.Select(toPoint).ToArray();if(points.Length<2)continue;
                        float length=0;for(int k=1;k<points.Length;k++)length+=(float)Math.Sqrt(Math.Pow(points[k].X-points[k-1].X,2)+Math.Pow(points[k].Y-points[k-1].Y,2));
                        if(length<65*scale)continue;
                        foreach(double fraction in new[]{.50,.30,.70}){
                            int index=Math.Min(points.Length-1,(int)(points.Length*fraction));PointF point=points[index];string text=F(path.Level);SizeF textSize=g.MeasureString(text,small);
                            var rect=new RectangleF(point.X-textSize.Width/2-2*scale,point.Y-textSize.Height/2,textSize.Width+4*scale,textSize.Height);
                            RectangleF safe=box;safe.Inflate(-5*scale,-5*scale);if(!safe.Contains(rect)||occupied.Any(x=>x.IntersectsWith(rect)))continue;
                            g.FillRectangle(Brushes.White,rect);g.DrawString(text,small,ink,rect.Left+2*scale,rect.Top);rect.Inflate(6*scale,5*scale);occupied.Add(rect);break;
                        }
                    }
                }
                foreach(var wire in data.Conductors){var p=toPoint(new ContourVertex(wire.X,wire.Y,0));float radius=Math.Max(2.6f*scale,(float)(wire.Radius*pixelPerM));g.FillEllipse(Brushes.White,p.X-radius-1,p.Y-radius-1,2*radius+2,2*radius+2);g.FillEllipse(Brushes.Black,p.X-radius,p.Y-radius,2*radius,2*radius);}
                g.Restore(state);g.SmoothingMode=SmoothingMode.AntiAlias;
                using(var axis=new Pen(Color.FromArgb(88,101,114),Math.Max(1,scale*.75f))){
                    g.DrawRectangle(axis,box.Left,box.Top,box.Width,box.Height);
                    int xticks=box.Width/scale<600?5:10,yticks=box.Height/scale<350?5:7;
                    for(int k=0;k<=xticks;k++){double value=xmin+(xmax-xmin)*k/xticks;float x=box.Left+box.Width*k/xticks;g.DrawLine(axis,x,box.Bottom,x,box.Bottom+5*scale);string label=F(value);SizeF size=g.MeasureString(label,small);g.DrawString(label,small,ink,x-size.Width/2,box.Bottom+7*scale);}
                    for(int k=0;k<=yticks;k++){double value=ymin+(ymax-ymin)*k/yticks;float y=box.Bottom-box.Height*k/yticks;g.DrawLine(axis,box.Left-5*scale,y,box.Left,y);string label=F(value);SizeF size=g.MeasureString(label,small);g.DrawString(label,small,ink,box.Left-size.Width-9*scale,y-size.Height/2);}
                }
                string xlabel="水平距离 X (m)";SizeF labelSize=g.MeasureString(xlabel,font);g.DrawString(xlabel,font,ink,box.Left+(box.Width-labelSize.Width)/2,box.Bottom+32*scale);
                state=g.Save();g.TranslateTransform(box.Left-66*scale,box.Top+box.Height/2);g.RotateTransform(-90);string ylabel="离地高度 Y (m)";SizeF yy=g.MeasureString(ylabel,font);g.DrawString(ylabel,font,ink,-yy.Width/2,-yy.Height/2);g.Restore(state);
                string footer="网格 "+F(data.Area.StepX)+" × "+F(data.Area.StepY)+" m  ·  有效值  ·  黑点：导线位置  ·  等效截面及相交单元留空";
                g.DrawString(footer,small,muted,30*scale,bounds.Height-25*scale);
            }
        }
        public static void Png(string path,AreaResult r,ContourMesh mesh,bool magnetic,int style){using(var bmp=new Bitmap(3000,2000)){bmp.SetResolution(300,300);using(var g=Graphics.FromImage(bmp))Draw(g,new Rectangle(0,0,bmp.Width,bmp.Height),r,mesh,magnetic,style);bmp.Save(path,ImageFormat.Png);}}
    }
    sealed class ContourPlot : Control {
        public AreaResult Data;public ContourMesh Mesh;public bool Magnetic;public int Style;public float ScreenScale=.65f;
        Bitmap cached;
        public ContourPlot(){DoubleBuffered=true;BackColor=Color.White;ResizeRedraw=true;}
        public void RefreshPlot(){if(cached!=null){cached.Dispose();cached=null;}Invalidate();}
        protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);RefreshPlot();}
        protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);if(Width<1||Height<1)return;if(cached==null){cached=new Bitmap(Width,Height);using(var g=Graphics.FromImage(cached))ContourDrawing.Draw(g,ClientRectangle,Data,Mesh,Magnetic,Style,ScreenScale);}e.Graphics.DrawImageUnscaled(cached,0,0);}
        protected override void Dispose(bool disposing){if(disposing&&cached!=null)cached.Dispose();base.Dispose(disposing);}
    }
}
