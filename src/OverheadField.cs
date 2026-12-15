using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("架空线路电磁场计算器")]
[assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.0.0.0")]

namespace OverheadField {
    public sealed class Circuit {
        public string PhaseOrder { get; set; }
        public double XTop { get; set; } public double XMiddle { get; set; } public double XBottom { get; set; }
        public double GapUpper { get; set; } public double GapLower { get; set; } public double BottomHeight { get; set; }
        public double VoltageKv { get; set; } public double CurrentA { get; set; } public double Radius { get; set; }
        public double PhaseAngleDeg { get; set; }
        public Circuit() { PhaseOrder="ABC"; GapUpper=6; GapLower=6; BottomHeight=15; VoltageKv=231; CurrentA=1000; Radius=.1; }
    }
    public sealed class Settings {
        public int SchemaVersion { get; set; }
        public string Name { get; set; }
        public int CircuitCount { get; set; }
        public List<Circuit> Circuits { get; set; }
        public string Direction { get; set; }
        public double XStart { get; set; } public double XEnd { get; set; }
        public double YStart { get; set; } public double YEnd { get; set; }
        public double FixedX { get; set; } public double Step { get; set; }
        public Settings() { SchemaVersion=1; Name="未命名方案"; CircuitCount=2; Circuits=new List<Circuit>(); Direction="Horizontal"; XStart=-70; XEnd=70; YStart=1.5; YEnd=30; Step=1; }
        public static Settings Synthetic() {
            var s=new Settings { Name="双回线路 · 合成演示", XStart=-50, XEnd=50 };
            s.Circuits.Add(new Circuit { PhaseOrder="BAC", XTop=-5.8, XMiddle=-7.1, XBottom=-6.1, GapUpper=6.4, GapLower=6.1, BottomHeight=9.3, VoltageKv=115.5, CurrentA=900, Radius=.0152, PhaseAngleDeg=13 });
            s.Circuits.Add(new Circuit { PhaseOrder="BCA", XTop=5.8, XMiddle=7.1, XBottom=6.1, GapUpper=6.4, GapLower=6.1, BottomHeight=9.3, VoltageKv=231, CurrentA=1754, Radius=.10039920318408906, PhaseAngleDeg=-7 });
            s.Circuits.Add(new Circuit { XTop=-35, XMiddle=-35, XBottom=-35 });
            s.Circuits.Add(new Circuit { XTop=35, XMiddle=35, XBottom=35 });
            return s;
        }
        public static Settings Analytic() {
            var s=Synthetic(); s.Name="三相水平排列 · 1000A解析校验"; s.CircuitCount=1; s.XStart=-10; s.XEnd=10;
            s.Circuits[0]=new Circuit { PhaseOrder="ABC", XTop=-10, XMiddle=0, XBottom=10, GapUpper=0, GapLower=0, BottomHeight=11.5, VoltageKv=110, CurrentA=1000, Radius=.02 };
            return s;
        }
    }
    public sealed class PointResult {
        public double Position { get; set; } public double X { get; set; } public double Y { get; set; }
        public double E { get; set; } public double B { get; set; }
    }
    public sealed class ResultSet {
        public string ApplicationVersion { get; set; }
        public string CalculatedAt { get; set; }
        public string QuantityConvention { get; set; }
        public Settings Inputs { get; set; }
        public List<PointResult> Points { get; set; }
        public double VoltageResidual { get; set; }
    }
    sealed class Wire { public double X,Y,R; public Complex Voltage,Current; }
    public static class Engine {
        const double Epsilon=8.8541878128e-12;
        public static bool Finite(double x) { return !Double.IsNaN(x)&&!Double.IsInfinity(x); }
        static void Need(bool condition,string message) { if(!condition) throw new ArgumentException(message); }
        public static double BundleRadius(int n,double r,double spacing) {
            Need(n>=1&&n<=12,"分裂数应为1至12。"); Need(Finite(r)&&r>0,"子导线半径必须大于0。");
            if(n==1) return r;
            Need(Finite(spacing)&&spacing>2*r,"相邻子导线间距必须大于子导线直径。");
            double circle=spacing/(2*Math.Sin(Math.PI/n));
            return circle*Math.Pow(n*r/circle,1.0/n);
        }
        public static double CapacityCurrent(double mva,double kv) {
            Need(Finite(mva)&&mva>=0&&Finite(kv)&&kv>0,"容量应不小于0，线电压必须大于0。");
            return mva*1000/(Math.Sqrt(3)*kv);
        }
        public static double[] Grid(double start,double end,double step) {
            Need(Finite(start)&&Finite(end)&&Finite(step),"范围及步长必须为有限数值。");
            Need(end>=start,"范围终点不能小于起点。"); Need(step>0,"步长必须大于0。");
            double span=(end-start)/step; Need(Finite(span)&&span<=20000,"取点过多：最多20001点，请增大步长。");
            var values=new List<double>(); int n=(int)Math.Floor(span+1e-10);
            for(int k=0;k<=n;k++) values.Add(start+k*step);
            double tolerance=1e-9*Math.Max(1,Math.Abs(end-start));
            if(end-values[values.Count-1]>tolerance) values.Add(end); else values[values.Count-1]=end;
            Need(values.Count<=20001,"取点过多：最多20001点。"); return values.ToArray();
        }
        public static ResultSet Calculate(Settings settings) {
            Need(settings!=null,"缺少方案参数。");
            var s=Files.Clone(settings);
            Need(s.SchemaVersion==1,"不支持该参数文件版本。");
            Need(s.CircuitCount>=1&&s.CircuitCount<=4,"仅支持1至4回线路。");
            Need(s.Circuits!=null&&s.Circuits.Count>=s.CircuitCount,"线路参数数量不足。");
            Need(s.Direction=="Horizontal"||s.Direction=="Vertical","计算方向无效。");
            Need(Finite(s.YStart)&&s.YStart>=0,"观察高度不能低于地面。");
            if(s.Direction=="Vertical") Need(Finite(s.YEnd)&&s.YEnd>=0&&Finite(s.FixedX),"竖向断面的高度和固定X坐标无效。");
            var wires=new List<Wire>();
            for(int k=0;k<s.CircuitCount;k++) {
                Circuit c=s.Circuits[k]; string label="第"+(k+1)+"回：";
                Need(c!=null,label+"缺少参数。");
                Need(c.PhaseOrder!=null&&new[]{"ABC","ACB","BAC","BCA","CAB","CBA"}.Contains(c.PhaseOrder.ToUpperInvariant()),label+"相序应为ABC的一个排列。");
                c.PhaseOrder=c.PhaseOrder.ToUpperInvariant();
                foreach(double z in new[]{c.XTop,c.XMiddle,c.XBottom,c.GapUpper,c.GapLower,c.BottomHeight,c.VoltageKv,c.CurrentA,c.Radius,c.PhaseAngleDeg}) Need(Finite(z),label+"存在非有限数值。");
                Need(c.GapUpper>=0&&c.GapLower>=0,label+"相间垂直间距不能为负。");
                Need(c.Radius>0&&c.BottomHeight>c.Radius,label+"半径必须大于0，最低导线必须高于等效半径。");
                Need(c.VoltageKv>=0&&c.CurrentA>=0,label+"电压和电流不能为负。");
                double[] xs={c.XTop,c.XMiddle,c.XBottom}; double[] ys={c.BottomHeight+c.GapLower+c.GapUpper,c.BottomHeight+c.GapLower,c.BottomHeight};
                for(int j=0;j<3;j++) {
                    Need(Finite(ys[j]),label+"导线高度溢出。");
                    char phase=c.PhaseOrder[j]; double angle=((phase=='A'?0:phase=='B'?-120:120)+c.PhaseAngleDeg)*Math.PI/180;
                    Complex rotation=Complex.FromPolarCoordinates(1,angle);
                    wires.Add(new Wire { X=xs[j],Y=ys[j],R=c.Radius,Voltage=c.VoltageKv*1000/Math.Sqrt(3)*rotation,Current=c.CurrentA*rotation });
                }
            }
            for(int i=0;i<wires.Count;i++) for(int j=0;j<i;j++) {
                double d=Distance(wires[i].X-wires[j].X,wires[i].Y-wires[j].Y);
                Need(d>wires[i].R+wires[j].R,"两根导线位置重叠或间距小于等效半径之和，请检查水平坐标和高度。");
            }
            int count=wires.Count; double factor=1/(2*Math.PI*Epsilon); double[,] matrix=new double[count,count];
            for(int i=0;i<count;i++) for(int j=0;j<count;j++) {
                Wire a=wires[i],b=wires[j];
                matrix[i,j]=factor*Math.Log(i==j?2*a.Y/a.R:Distance(a.X-b.X,a.Y+b.Y)/Distance(a.X-b.X,a.Y-b.Y));
            }
            Complex[] charges=Solve(matrix,wires.Select(w=>w.Voltage).ToArray()); double residual=0;
            for(int i=0;i<count;i++) { Complex sum=0; for(int j=0;j<count;j++) sum+=matrix[i,j]*charges[j]; residual=Math.Max(residual,(sum-wires[i].Voltage).Magnitude); }
            Need(Finite(residual)&&residual<Math.Max(1e-5,wires.Max(w=>w.Voltage.Magnitude)*1e-9),"电位系数矩阵求解不稳定，请检查导线位置。");
            bool horizontal=s.Direction=="Horizontal"; double[] positions=Grid(horizontal?s.XStart:s.YStart,horizontal?s.XEnd:s.YEnd,s.Step);
            var points=new List<PointResult>();
            foreach(double pos in positions) {
                double x=horizontal?pos:s.FixedX,y=horizontal?s.YStart:pos; Complex ex=0,ey=0,bx=0,by=0;
                for(int j=0;j<count;j++) {
                    Wire c=wires[j]; double dx=x-c.X,dy=y-c.Y,mirrorY=y+c.Y;
                    double r2=dx*dx+dy*dy,mirror2=dx*dx+mirrorY*mirrorY;
                    Need(r2>c.R*c.R,"预测点("+x.ToString("G6")+", "+y.ToString("G6")+")位于导线等效截面内，请调整范围。");
                    ex+=factor*charges[j]*(dx/r2-dx/mirror2);
                    ey+=factor*charges[j]*(dy/r2-mirrorY/mirror2);
                    bx+=-.2*c.Current*dy/r2; by+=.2*c.Current*dx/r2;
                }
                double e=Distance(ex.Magnitude,ey.Magnitude),bfield=Distance(bx.Magnitude,by.Magnitude);
                Need(Finite(e)&&Finite(bfield),"计算数值溢出，请检查参数。");
                points.Add(new PointResult { Position=pos,X=x,Y=y,E=e,B=bfield });
            }
            return new ResultSet { ApplicationVersion="2.0.0",CalculatedAt=DateTimeOffset.Now.ToString("o"),QuantityConvention="输入：计算线电压kV、每相电流有效值A；输出：电场有效值V/m、磁感应强度有效值μT。",Inputs=s,Points=points,VoltageResidual=residual };
        }
        static double Distance(double x,double y) { return Math.Sqrt(x*x+y*y); }
        static Complex[] Solve(double[,] input,Complex[] source) {
            int n=source.Length; double[,] a=(double[,])input.Clone(); Complex[] b=(Complex[])source.Clone();
            for(int k=0;k<n;k++) {
                int pivot=k; for(int i=k+1;i<n;i++) if(Math.Abs(a[i,k])>Math.Abs(a[pivot,k])) pivot=i;
                Need(Math.Abs(a[pivot,k])>1e-12,"导线参数导致电位系数矩阵奇异。");
                if(pivot!=k) { for(int j=k;j<n;j++) { double temp=a[k,j];a[k,j]=a[pivot,j];a[pivot,j]=temp; } Complex tmp=b[k];b[k]=b[pivot];b[pivot]=tmp; }
                for(int i=k+1;i<n;i++) { double scale=a[i,k]/a[k,k];a[i,k]=0;for(int j=k+1;j<n;j++) a[i,j]-=scale*a[k,j];b[i]-=scale*b[k]; }
            }
            var answer=new Complex[n];
            for(int i=n-1;i>=0;i--) { Complex z=b[i];for(int j=i+1;j<n;j++) z-=a[i,j]*answer[j];answer[i]=z/a[i,i]; }
            return answer;
        }
    }
    public static class Files {
        public static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength=64000000,RecursionLimit=100 }; }
        public static Settings Clone(Settings s) { return Serializer().Deserialize<Settings>(Serializer().Serialize(s)); }
        public static void Json(string path,object data) { File.WriteAllText(path,Serializer().Serialize(data),new UTF8Encoding(false)); }
        public static Settings ReadSettings(string path) {
            NeedSize(path); var s=Serializer().Deserialize<Settings>(File.ReadAllText(path,Encoding.UTF8));
            if(s==null||s.SchemaVersion!=1||s.Circuits==null||s.Circuits.Count<1||s.Circuits.Count>4) throw new ArgumentException("这不是支持的线路参数文件。");
            Engine.Calculate(s); while(s.Circuits.Count<4) s.Circuits.Add(new Circuit()); return s;
        }
        static void NeedSize(string path) { if(new FileInfo(path).Length>1000000) throw new ArgumentException("参数文件超过1MB，请检查文件。"); }
        public static void Csv(string path,ResultSet r) {
            var b=new StringBuilder();b.AppendLine("位置(m),横向X(m),离地Y(m),电场有效值(V/m),磁感应强度有效值(μT)");
            foreach(var p in r.Points) b.AppendLine(String.Join(",",new[]{p.Position,p.X,p.Y,p.E,p.B}.Select(x=>x.ToString("G17",CultureInfo.InvariantCulture))));
            File.WriteAllText(path,b.ToString(),new UTF8Encoding(true));
        }
    }
    public sealed class Plot : Control {
        public ResultSet Result; public bool Magnetic=true;public float ScreenScale=.75f;
        public Plot() { DoubleBuffered=true;BackColor=Color.White;ResizeRedraw=true; }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Draw(e.Graphics,ClientRectangle,Result,Magnetic,ScreenScale); }
        static string Tick(double v) { return v!=0&&(Math.Abs(v)<.001||Math.Abs(v)>=100000)?v.ToString("0.##E+0",CultureInfo.InvariantCulture):v.ToString("0.###",CultureInfo.InvariantCulture); }
        public static void Draw(Graphics g,Rectangle bounds,ResultSet r,bool magnetic) {
            Draw(g,bounds,r,magnetic,.75f);
        }
        static void Draw(Graphics g,Rectangle bounds,ResultSet r,bool magnetic,float minimumScale) {
            g.Clear(Color.White); g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float scale=Math.Max(minimumScale,Math.Min(bounds.Width/900f,bounds.Height/340f));
            using(var titleFont=new Font("Microsoft YaHei UI",18*scale,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var font=new Font("Microsoft YaHei UI",12*scale,FontStyle.Regular,GraphicsUnit.Pixel))
            using(var ink=new SolidBrush(Color.FromArgb(34,50,70)))
            using(var muted=new SolidBrush(Color.FromArgb(99,115,131))) {
                if(r==null) { g.DrawString("填写线路参数后，点击“计算电场”或“计算磁场”",font,muted,35,Math.Max(35,bounds.Height/2-15));return; }
                bool h=r.Inputs.Direction=="Horizontal";
                string title=(magnetic?"工频磁感应强度":"工频电场强度")+(h?"横向分布":"竖向分布");
                g.DrawString(title,titleFont,ink,24*scale,16*scale);
                string sub=(r.Inputs.Name??"")+"  ·  "+r.Inputs.CircuitCount+"回  ·  "+(h?"观察高度 "+r.Inputs.YStart.ToString("G6")+" m":"固定 X = "+r.Inputs.FixedX.ToString("G6")+" m");
                using(var sf=new StringFormat { Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap }) g.DrawString(sub,font,muted,new RectangleF(24*scale,43*scale,bounds.Width-48*scale,25*scale),sf);
                RectangleF box=new RectangleF(83*scale,94*scale,Math.Max(30,bounds.Width-117*scale),Math.Max(30,bounds.Height-155*scale));
                double lo=r.Points.First().Position,hi=r.Points.Last().Position;if(hi==lo) {lo-=1;hi+=1;}
                double maximum=r.Points.Max(p=>magnetic?p.B:p.E),ymax=maximum>0?maximum*1.12:1;
                Func<double,float> px=x=>box.Left+(float)((x-lo)/(hi-lo))*box.Width;
                Func<double,float> py=y=>box.Bottom-(float)(y/ymax)*box.Height;
                using(var grid=new Pen(Color.FromArgb(226,232,238),1))
                using(var axis=new Pen(Color.FromArgb(133,148,163),1))
                using(var curve=new Pen(magnetic?Color.FromArgb(38,100,210):Color.FromArgb(12,139,119),2.2f*scale)) {
                    for(int i=0;i<=5;i++) {double v=ymax*i/5;float yy=py(v);g.DrawLine(grid,box.Left,yy,box.Right,yy);string label=Tick(v);SizeF size=g.MeasureString(label,font);g.DrawString(label,font,muted,box.Left-size.Width-8*scale,yy-size.Height/2);}
                    int ticks=bounds.Width/scale<600?4:7;
                    for(int i=0;i<=ticks;i++) {double v=lo+(hi-lo)*i/ticks;float xx=px(v);g.DrawLine(grid,xx,box.Top,xx,box.Bottom);string label=Tick(v);SizeF size=g.MeasureString(label,font);g.DrawString(label,font,muted,xx-size.Width/2,box.Bottom+7*scale);}
                    g.DrawRectangle(axis,box.Left,box.Top,box.Width,box.Height);
                    if(lo<0&&hi>0) using(var zero=new Pen(Color.FromArgb(143,164,191),1)){zero.DashStyle=DashStyle.Dash;g.DrawLine(zero,px(0),box.Top,px(0),box.Bottom);}
                    PointF[] points=r.Points.Select(p=>new PointF(px(p.Position),py(magnetic?p.B:p.E))).ToArray();
                    if(points.Length>1) g.DrawLines(curve,points);else g.FillEllipse(ink,points[0].X-3,points[0].Y-3,6,6);
                    var peak=r.Points.First(p=>(magnetic?p.B:p.E)==maximum);float mx=px(peak.Position),my=py(maximum);
                    using(var dot=new SolidBrush(Color.FromArgb(226,132,49))) g.FillEllipse(dot,mx-4*scale,my-4*scale,8*scale,8*scale);
                }
                g.DrawString(magnetic?"B (μT)":"E (V/m)",font,ink,box.Left,box.Top-23*scale);
                string xlabel=h?"距线路中心的水平距离 X (m)":"离地高度 Y (m)";SizeF xs=g.MeasureString(xlabel,font);g.DrawString(xlabel,font,ink,box.Left+(box.Width-xs.Width)/2,bounds.Height-25*scale);
            }
        }
        public static void Png(string path,ResultSet result,bool magnetic) {
            using(var bmp=new Bitmap(2400,1400)) {bmp.SetResolution(200,200);using(var g=Graphics.FromImage(bmp)) Draw(g,new Rectangle(0,0,bmp.Width,bmp.Height),result,magnetic);bmp.Save(path,ImageFormat.Png);}
        }
    }
    // System-DPI-aware, content-sized layout. Scale physical spacing once here;
    // point-sized fonts already follow system DPI. Do not mix this with Form autoscaling.
    sealed class UiMetrics {
        public readonly float Scale,PreviewScale;
        public readonly Font Font;
        public UiMetrics(float previewScale) {
            PreviewScale=previewScale;
            using(var g=Graphics.FromHwnd(IntPtr.Zero)) Scale=g.DpiX/96f*previewScale;
            Font=new Font("Microsoft YaHei UI",9*previewScale,FontStyle.Regular,GraphicsUnit.Point);
        }
        public int Px(float value) {return Math.Max(1,(int)Math.Ceiling(value*Scale));}
        public Padding Pad(int value) {return new Padding(Px(value));}
        public Label Label(string text) {return new Label {Text=text,AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(Px(3),Px(6),Px(6),Px(6))};}
        public Button Button(string text) {return new Button {Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,MinimumSize=new Size(Px(105),Px(32)),Padding=new Padding(Px(8),Px(3),Px(8),Px(3)),Margin=Pad(3),FlatStyle=FlatStyle.Flat,BackColor=Color.White};}
    }
    sealed class CircuitEditor : Panel {
        public ComboBox Phase=new ComboBox();
        readonly Dictionary<string,TextBox> fields=new Dictionary<string,TextBox>();
        public event EventHandler Changed;
        readonly int number;readonly UiMetrics ui;
        readonly TableLayoutPanel body=new TableLayoutPanel();
        readonly List<Control> pairs=new List<Control>();
        readonly ToolTip tips=new ToolTip();
        bool? twoColumns;
        public CircuitEditor(int index,UiMetrics metrics) {
            ui=metrics;number=index;Text="第"+index+"回线路";Font=ui.Font;Dock=DockStyle.Top;AutoSize=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;Padding=ui.Pad(10);Margin=ui.Pad(4);BackColor=Color.White;
            var table=new TableLayoutPanel { Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=3,Margin=Padding.Empty };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));for(int i=0;i<3;i++)table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,ColumnCount=3,RowCount=1,Margin=new Padding(0,0,0,ui.Px(7))};
            title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));title.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));title.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,ui.Px(94)));title.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var caption=ui.Label("第 "+index+" 回线路");caption.Font=new Font(Font.FontFamily,10*ui.PreviewScale,FontStyle.Bold);caption.ForeColor=Color.FromArgb(24,52,86);title.Controls.Add(caption,0,0);title.Controls.Add(LabelFor("相序（上→下）"),1,0);
            Phase.DropDownStyle=ComboBoxStyle.DropDownList;Phase.Items.AddRange(new object[]{"ABC","ACB","BAC","BCA","CAB","CBA"});Phase.Width=ui.Px(86);Phase.Anchor=AnchorStyles.Left;Phase.SelectedIndex=0;Phase.Margin=ui.Pad(3);title.Controls.Add(Phase,2,0);Phase.SelectedIndexChanged+=OnChanged;
            body.Dock=DockStyle.Top;body.AutoSize=true;body.AutoSizeMode=AutoSizeMode.GrowAndShrink;body.Margin=Padding.Empty;
            string prefix=((char)('A'+index-1)).ToString();
            Add("XTop","上层 X (m)",prefix+"d1：上层导线的水平坐标");Add("GapUpper","上—中间距 (m)",prefix+"h12：上层与中层导线的垂直间距");
            Add("XMiddle","中层 X (m)",prefix+"d2：中层导线的水平坐标");Add("GapLower","中—下间距 (m)",prefix+"h23：中层与下层导线的垂直间距");
            Add("XBottom","下层 X (m)",prefix+"d3：下层导线的水平坐标");Add("BottomHeight","最低线高 (m)",prefix+"h3：下层导线的离地高度");
            Add("VoltageKv","计算线电压 (kV)","计算线电压有效值，程序不自动乘1.05。");Add("CurrentA","每相有效电流 (A)","每回每相的总电流有效值。");
            Add("Radius","等效半径 (m)","完整精度参与计算，可使用下方按钮换算。");Add("PhaseAngleDeg","整回相角偏移 (°)","无另行依据时保持0°。该偏移同时应用于本回三相电压和电流。");
            var actions=new FlowLayoutPanel {Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,Margin=new Padding(0,ui.Px(6),0,0)};
            var radius=ui.Button("半径换算");var current=ui.Button("容量换算");
            foreach(var button in new[]{radius,current}){button.FlatAppearance.BorderColor=Color.FromArgb(206,217,230);button.ForeColor=Color.FromArgb(45,69,99);button.BackColor=Color.FromArgb(247,250,253);}
            radius.Click+=delegate { RadiusDialog(); };current.Click+=delegate { CapacityDialog(); };
            actions.Controls.Add(radius);actions.Controls.Add(current);table.Controls.Add(title,0,0);table.Controls.Add(body,0,1);table.Controls.Add(actions,0,2);Controls.Add(table);SetCompactColumns(false);
        }
        Label LabelFor(string name) { return ui.Label(name); }
        void Add(string key,string name,string tip) {
            var pair=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=2,RowCount=1,Margin=new Padding(ui.Px(2),0,ui.Px(5),0)};
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));pair.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,ui.Px(146)));pair.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label=LabelFor(name);label.ForeColor=Color.FromArgb(65,81,102);label.Margin=new Padding(ui.Px(3),ui.Px(5),ui.Px(3),ui.Px(5));
            var e=new TextBox {Width=ui.Px(140),Anchor=AnchorStyles.Left,TextAlign=HorizontalAlignment.Right,Margin=ui.Pad(3),BorderStyle=BorderStyle.FixedSingle,ForeColor=Color.FromArgb(27,44,65)};
            fields[key]=e;e.TextChanged+=OnChanged;pair.Controls.Add(label,0,0);pair.Controls.Add(e,1,0);pairs.Add(pair);tips.SetToolTip(label,tip);tips.SetToolTip(e,tip);
        }
        public void SetCompactColumns(bool wide) {
            if(twoColumns==wide)return;body.SuspendLayout();body.Controls.Clear();body.ColumnStyles.Clear();body.RowStyles.Clear();body.ColumnCount=wide?2:1;body.RowCount=wide?5:10;
            for(int i=0;i<body.ColumnCount;i++)body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/body.ColumnCount));for(int i=0;i<body.RowCount;i++)body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            // Preserve the geometry reading order when the two columns stack.
            int[] order=wide?new[]{0,1,2,3,4,5,6,7,8,9}:new[]{0,2,4,1,3,5,6,7,8,9};
            for(int i=0;i<order.Length;i++)body.Controls.Add(pairs[order[i]],i%body.ColumnCount,i/body.ColumnCount);body.ResumeLayout(true);twoColumns=wide;
        }
        public void CheckInputWidths() {foreach(var field in fields.Values)if(field.Width>ui.Px(140)+1)throw new Exception("输入框被横向拉长。");}
        protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
        void OnChanged(object sender,EventArgs e) { if(Changed!=null) Changed(this,EventArgs.Empty); }
        public void Set(Circuit c) {Phase.SelectedItem=c.PhaseOrder.ToUpperInvariant();foreach(var f in fields) f.Value.Text=((double)typeof(Circuit).GetProperty(f.Key).GetValue(c,null)).ToString("G15",CultureInfo.InvariantCulture);}
        public Circuit Get() {var c=new Circuit {PhaseOrder=(string)Phase.SelectedItem};foreach(var f in fields) typeof(Circuit).GetProperty(f.Key).SetValue(c,MainForm.Number(f.Value.Text,"第"+number+"回 "+f.Key),null);return c;}
        void RadiusDialog() {
            using(var d=new NumericDialog("等效半径换算",new[]{"分裂数（1至12）","子导线半径 (mm)","相邻子导线间距 (mm)"},new[]{4.0,16.8,500.0},"规则多边形布置；单导线时不使用分裂间距。",ui)) {
                if(d.ShowDialog(this)==DialogResult.OK) try {double[] v=d.Values();if(v[0]!=(int)v[0])throw new ArgumentException("分裂数必须为整数。");double r=Engine.BundleRadius((int)v[0],v[1]/1000,v[2]/1000);fields["Radius"].Text=r.ToString("G15",CultureInfo.InvariantCulture);}catch(Exception ex){MessageBox.Show(this,ex.Message,"参数错误",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            }
        }
        void CapacityDialog() {
            double voltage; if(!Double.TryParse(fields["VoltageKv"].Text,NumberStyles.Float,CultureInfo.InvariantCulture,out voltage)) voltage=500;
            using(var d=new NumericDialog("单回三相容量 → 每相电流有效值",new[]{"单回三相视在功率 (MVA)","容量换算用线电压有效值 (kV)"},new[]{1000.0,voltage},"I = S ÷ (√3 × U)。请使用该容量对应的运行线电压。",ui)) {
                if(d.ShowDialog(this)==DialogResult.OK) try {double[] v=d.Values();fields["CurrentA"].Text=Engine.CapacityCurrent(v[0],v[1]).ToString("G15",CultureInfo.InvariantCulture);}catch(Exception ex){MessageBox.Show(this,ex.Message,"参数错误",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            }
        }
    }
    sealed class NumericDialog : Form {
        readonly TextBox[] entries;
        public NumericDialog(string title,string[] labels,double[] values,string explanation,UiMetrics ui) {
            AutoScaleMode=AutoScaleMode.None;Text=title;StartPosition=FormStartPosition.CenterParent;MaximizeBox=false;MinimizeBox=false;Font=ui.Font;ClientSize=new Size(ui.Px(480),ui.Px(150+labels.Length*40));
            var scroll=new Panel {Dock=DockStyle.Fill,AutoScroll=true};Controls.Add(scroll);
            var table=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=2,RowCount=labels.Length+2,Padding=ui.Pad(12)};
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));entries=new TextBox[labels.Length];
            for(int i=0;i<labels.Length;i++){table.RowStyles.Add(new RowStyle(SizeType.AutoSize));table.Controls.Add(ui.Label(labels[i]),0,i);entries[i]=new TextBox {Text=values[i].ToString(CultureInfo.InvariantCulture),Dock=DockStyle.Fill,MinimumSize=new Size(ui.Px(115),0),Margin=ui.Pad(4)};table.Controls.Add(entries[i],1,i);}
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));var note=ui.Label(explanation);note.MaximumSize=new Size(ui.Px(440),0);table.Controls.Add(note,0,labels.Length);table.SetColumnSpan(note,2);
            var buttons=new FlowLayoutPanel {Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};var ok=ui.Button("填入");ok.DialogResult=DialogResult.OK;var cancel=ui.Button("取消");cancel.DialogResult=DialogResult.Cancel;buttons.Controls.Add(cancel);buttons.Controls.Add(ok);table.RowStyles.Add(new RowStyle(SizeType.AutoSize));table.Controls.Add(buttons,0,labels.Length+1);table.SetColumnSpan(buttons,2);scroll.Controls.Add(table);AcceptButton=ok;CancelButton=cancel;
            var work=Screen.FromControl(this).WorkingArea;Size=new Size(Math.Min(Width,work.Width),Math.Min(Height,work.Height));
        }
        public double[] Values() {return entries.Select((e,i)=>MainForm.Number(e.Text,"换算参数"+(i+1))).ToArray();}
    }
    public sealed class MainForm : Form {
        readonly CircuitEditor[] editors=new CircuitEditor[4];
        readonly ComboBox count=new ComboBox(),direction=new ComboBox();
        readonly TextBox name=new TextBox(),xStart=new TextBox(),xEnd=new TextBox(),yStart=new TextBox(),yEnd=new TextBox(),fixedX=new TextBox(),step=new TextBox();
        readonly Plot plot=new Plot();readonly DataGridView grid=new DataGridView();
        readonly Label summary=new Label(),status=new Label();
        readonly Button exportCsv=new Button(),exportJson=new Button(),exportPng=new Button();
        readonly ToolStripMenuItem csvMenu=new ToolStripMenuItem("数据 CSV（Excel可打开）"),jsonMenu=new ToolStripMenuItem("完整结果 JSON（含参数）"),pngMenu=new ToolStripMenuItem("当前曲线 PNG");
        bool loading=false,arranging=false;ResultSet result;
        readonly UiMetrics ui;
        readonly Panel scroll=new Panel();
        readonly TableLayoutPanel root=new TableLayoutPanel(),header=new TableLayoutPanel(),circuits=new TableLayoutPanel(),lower=new TableLayoutPanel(),results=new TableLayoutPanel(),range=new TableLayoutPanel();
        readonly Label rangeNote=new Label();
        readonly Label heading=new Label();readonly TableLayoutPanel namePanel=new TableLayoutPanel();
        readonly FlowLayoutPanel rangeLine=new FlowLayoutPanel(),buttonLine=new FlowLayoutPanel();
        int cardColumns=-1,shownCount=-1;bool? narrowHeader=null,stackedResults=null;
        public MainForm():this(1f) {}
        internal MainForm(float previewScale) {
            ui=new UiMetrics(previewScale);SuspendLayout();AutoScaleMode=AutoScaleMode.None;Font=ui.Font;plot.ScreenScale=ui.Scale;
            Text="架空线路电磁场计算器 V2.0 展示版";StartPosition=FormStartPosition.CenterScreen;BackColor=Color.FromArgb(241,245,249);
            var work=Screen.PrimaryScreen.WorkingArea;MinimumSize=new Size(Math.Min(640,work.Width),Math.Min(480,work.Height));ClientSize=new Size(Math.Min(ui.Px(1330),work.Width-32),Math.Min(ui.Px(920),work.Height-64));
            scroll.Dock=DockStyle.Fill;scroll.AutoScroll=true;scroll.AutoScrollMargin=new Size(0,ui.Px(12));Controls.Add(scroll);
            root.AutoSize=true;root.AutoSizeMode=AutoSizeMode.GrowAndShrink;root.ColumnCount=1;root.RowCount=4;root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));root.Padding=ui.Pad(8);root.Margin=Padding.Empty;
            for(int i=0;i<4;i++)root.RowStyles.Add(new RowStyle(SizeType.AutoSize));scroll.Controls.Add(root);
            var menu=new MenuStrip {Dock=DockStyle.Top,AutoSize=true,Font=ui.Font,BackColor=Color.White};var file=new ToolStripMenuItem("方案");
            file.DropDownItems.Add("打开参数…",null,delegate{Open();});file.DropDownItems.Add("保存参数…",null,delegate{Save();});file.DropDownItems.Add(new ToolStripSeparator());file.DropDownItems.Add("退出",null,delegate{Close();});menu.Items.Add(file);
            var examples=new ToolStripMenuItem("算例");examples.DropDownItems.Add("双回线路 · 合成演示",null,delegate{ConfirmExample(Settings.Synthetic());});examples.DropDownItems.Add("三相水平排列 · 20μT解析校验",null,delegate{ConfirmExample(Settings.Analytic());});menu.Items.Add(examples);
            var exports=new ToolStripMenuItem("导出");exports.DropDownItems.AddRange(new ToolStripItem[]{csvMenu,jsonMenu,pngMenu});csvMenu.Click+=delegate{Export("csv");};jsonMenu.Click+=delegate{Export("json");};pngMenu.Click+=delegate{Export("png");};menu.Items.Add(exports);menu.Items.Add("计算说明",null,delegate{Help();});Controls.Add(menu);MainMenuStrip=menu;
            var navigation=new ToolStripMenuItem("定位");navigation.DropDownItems.Add("线路参数",null,delegate{GoTo(editors[0]);});navigation.DropDownItems.Add("计算与导出",null,delegate{GoTo(range);});navigation.DropDownItems.Add("曲线图",null,delegate{GoTo(plot);});navigation.DropDownItems.Add("结果表",null,delegate{GoTo(summary);});menu.Items.Insert(3,navigation);
            menu.Items.Insert(3,new ToolStripMenuItem("二维等值线",null,delegate{OpenContours();}));
            header.Dock=DockStyle.Top;header.AutoSize=true;header.AutoSizeMode=AutoSizeMode.GrowAndShrink;header.Padding=new Padding(ui.Px(4),ui.Px(10),ui.Px(4),ui.Px(10));
            heading.Text="架空线路电磁场计算器";heading.Font=new Font(Font.FontFamily,18*ui.PreviewScale,FontStyle.Bold);heading.AutoSize=true;heading.ForeColor=Color.FromArgb(24,52,86);heading.Anchor=AnchorStyles.Left;heading.Margin=ui.Pad(3);header.Controls.Add(heading,0,0);
            namePanel.Dock=DockStyle.Top;namePanel.AutoSize=true;namePanel.AutoSizeMode=AutoSizeMode.GrowAndShrink;namePanel.ColumnCount=2;namePanel.RowCount=1;namePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));namePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));namePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));namePanel.Controls.Add(ui.Label("方案名称"),0,0);name.Dock=DockStyle.Fill;name.Margin=ui.Pad(4);namePanel.Controls.Add(name,1,0);header.Controls.Add(namePanel,1,0);root.Controls.Add(header,0,0);
            circuits.Dock=DockStyle.Top;circuits.AutoSize=true;circuits.AutoSizeMode=AutoSizeMode.GrowAndShrink;for(int i=0;i<4;i++){editors[i]=new CircuitEditor(i+1,ui);editors[i].Changed+=Dirty;}root.Controls.Add(circuits,0,1);
            range.Dock=DockStyle.Top;range.ColumnCount=1;range.RowCount=2;range.Padding=new Padding(0,ui.Px(4),0,ui.Px(4));for(int i=0;i<2;i++)range.RowStyles.Add(new RowStyle(SizeType.Absolute,1));range.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            rangeLine.Dock=DockStyle.Fill;rangeLine.WrapContents=true;
            count.DropDownStyle=ComboBoxStyle.DropDownList;count.Items.AddRange(new object[]{"1回","2回","3回","4回"});count.Width=ui.Px(70);direction.DropDownStyle=ComboBoxStyle.DropDownList;direction.Items.AddRange(new object[]{"水平断面 Hd","竖向断面 Vd"});direction.Width=ui.Px(138);
            AddField(rangeLine,"回数",count);AddField(rangeLine,"断面",direction);AddField(rangeLine,"X起点",xStart);AddField(rangeLine,"X终点",xEnd);AddField(rangeLine,"Y起点 / 观察高度",yStart);AddField(rangeLine,"Y终点",yEnd);AddField(rangeLine,"固定X",fixedX);AddField(rangeLine,"步长(m)",step);range.Controls.Add(rangeLine,0,0);
            buttonLine.Dock=DockStyle.Fill;buttonLine.WrapContents=true;buttonLine.Controls.Add(MakeButton("计算电场",delegate{Compute(false);},Color.FromArgb(12,139,119)));buttonLine.Controls.Add(MakeButton("计算磁场",delegate{Compute(true);},Color.FromArgb(38,100,210)));
            var contours=ui.Button("二维等值线");contours.ForeColor=Color.FromArgb(38,100,210);contours.FlatAppearance.BorderColor=Color.FromArgb(162,187,228);contours.Click+=delegate{OpenContours();};buttonLine.Controls.Add(contours);
            SetupExport(exportCsv,"导出数据 CSV",delegate{Export("csv");});SetupExport(exportJson,"导出完整结果",delegate{Export("json");});SetupExport(exportPng,"导出曲线 PNG",delegate{Export("png");});buttonLine.Controls.Add(exportCsv);buttonLine.Controls.Add(exportJson);buttonLine.Controls.Add(exportPng);range.Controls.Add(buttonLine,0,1);rangeNote.Text="长度 m · 电压填计算值 · 电流与输出均为有效值";rangeNote.AutoSize=true;rangeNote.Margin=new Padding(ui.Px(12),ui.Px(11),ui.Px(3),ui.Px(6));rangeNote.ForeColor=Color.FromArgb(91,106,125);buttonLine.Controls.Add(rangeNote);root.Controls.Add(range,0,2);
            lower.Dock=DockStyle.Top;lower.Padding=new Padding(0,ui.Px(6),0,0);plot.Dock=DockStyle.Fill;lower.Controls.Add(plot,0,0);
            results.Dock=DockStyle.Fill;results.ColumnCount=1;results.RowCount=2;results.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));results.BackColor=Color.White;results.RowStyles.Add(new RowStyle(SizeType.AutoSize));results.RowStyles.Add(new RowStyle(SizeType.Percent,100));summary.Dock=DockStyle.Top;summary.AutoSize=true;summary.Padding=ui.Pad(9);summary.ForeColor=Color.FromArgb(24,52,86);summary.Font=new Font(Font.FontFamily,9*ui.PreviewScale,FontStyle.Bold);results.Controls.Add(summary,0,0);
            results.SizeChanged+=delegate{summary.MaximumSize=new Size(Math.Max(100,results.ClientSize.Width-ui.Px(6)),0);};
            grid.Dock=DockStyle.Fill;grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.AllowUserToResizeRows=false;grid.RowHeadersVisible=false;grid.BackgroundColor=Color.White;grid.BorderStyle=BorderStyle.None;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.VirtualMode=true;grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;grid.ColumnHeadersDefaultCellStyle.WrapMode=DataGridViewTriState.False;grid.EnableHeadersVisualStyles=false;grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(225,233,245);grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(246,249,253);grid.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;grid.RowTemplate.Height=Math.Max(ui.Px(25),Font.Height+ui.Px(8));
            grid.Columns.Add("Position","X (m)");grid.Columns.Add("E","E (V/m)");grid.Columns.Add("B","B (μT)");foreach(DataGridViewColumn col in grid.Columns)col.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.CellValueNeeded+=delegate(object sender,DataGridViewCellValueEventArgs e){if(result!=null&&e.RowIndex<result.Points.Count){var p=result.Points[e.RowIndex];e.Value=e.ColumnIndex==0?p.Position.ToString("G9"):e.ColumnIndex==1?p.E.ToString("0.0000"):p.B.ToString("0.000000");}};
            results.Controls.Add(grid,0,1);lower.Controls.Add(results,1,0);root.Controls.Add(lower,0,3);status.Dock=DockStyle.Bottom;status.AutoSize=true;status.Padding=ui.Pad(6);status.ForeColor=Color.FromArgb(91,106,125);Controls.Add(status);status.MaximumSize=new Size(ClientSize.Width,0);
            name.TextChanged+=Dirty;foreach(TextBox e in new[]{xStart,xEnd,yStart,yEnd,fixedX,step})e.TextChanged+=Dirty;
            count.SelectedIndexChanged+=delegate{UpdateEnabled();Dirty(this,EventArgs.Empty);};direction.SelectedIndexChanged+=delegate{UpdateEnabled();Dirty(this,EventArgs.Empty);};
            scroll.ClientSizeChanged+=delegate{ResponsiveLayout();};ClientSizeChanged+=delegate{status.MaximumSize=new Size(ClientSize.Width,0);};
            Apply(Settings.Synthetic());Compute(true);ResumeLayout(true);ResponsiveLayout();
        }
        void AddField(FlowLayoutPanel line,string label,Control field) {
            var group=new FlowLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,Margin=ui.Pad(2)};group.Controls.Add(ui.Label(label));field.Margin=ui.Pad(3);
            var text=field as TextBox;if(text!=null){text.Width=ui.Px(75);text.TextAlign=HorizontalAlignment.Right;}group.Controls.Add(field);line.Controls.Add(group);
        }
        Button MakeButton(string label,Action action,Color color) {var b=ui.Button(label);b.BackColor=color;b.ForeColor=Color.White;b.FlatAppearance.BorderSize=0;b.Click+=delegate{action();};return b;}
        void SetupExport(Button b,string label,Action action) {b.Text=label;b.AutoSize=true;b.AutoSizeMode=AutoSizeMode.GrowAndShrink;b.MinimumSize=new Size(ui.Px(118),ui.Px(32));b.Padding=new Padding(ui.Px(8),ui.Px(3),ui.Px(8),ui.Px(3));b.Margin=ui.Pad(3);b.FlatStyle=FlatStyle.Flat;b.BackColor=Color.White;b.ForeColor=Color.FromArgb(45,69,99);b.FlatAppearance.BorderColor=Color.FromArgb(206,217,230);b.Click+=delegate{action();};}
        void ResponsiveLayout() {
            if(arranging||ui==null||editors[3]==null)return;arranging=true;
            try {
                root.SuspendLayout();int width=Math.Max(ui.Px(345),scroll.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-ui.Px(2));root.MinimumSize=new Size(width,0);root.MaximumSize=new Size(width,0);root.Width=width;
                int inner=width-root.Padding.Horizontal-ui.Px(8);bool nh=inner<ui.Px(850);
                if(narrowHeader!=nh){header.SuspendLayout();header.ColumnStyles.Clear();header.RowStyles.Clear();header.ColumnCount=nh?1:2;header.RowCount=nh?2:1;header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,nh?100:55));if(!nh)header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,45));header.RowStyles.Add(new RowStyle(SizeType.AutoSize));if(nh)header.RowStyles.Add(new RowStyle(SizeType.AutoSize));header.SetCellPosition(namePanel,new TableLayoutPanelCellPosition(nh?0:1,nh?1:0));header.ResumeLayout(true);narrowHeader=nh;}
                int active=Math.Max(1,count.SelectedIndex+1);int columns=inner>=ui.Px(1280)?4:inner>=ui.Px(660)?2:1;columns=Math.Min(columns,active);
                if(columns!=cardColumns||active!=shownCount){circuits.SuspendLayout();circuits.Controls.Clear();circuits.ColumnStyles.Clear();circuits.RowStyles.Clear();circuits.ColumnCount=columns;circuits.RowCount=(active+columns-1)/columns;for(int i=0;i<columns;i++)circuits.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/columns));for(int i=0;i<circuits.RowCount;i++)circuits.RowStyles.Add(new RowStyle(SizeType.AutoSize));for(int i=0;i<active;i++)circuits.Controls.Add(editors[i],i%columns,i/columns);circuits.ResumeLayout(true);cardColumns=columns;shownCount=active;}
                for(int i=0;i<active;i++)editors[i].SetCompactColumns(inner/columns-ui.Px(8)>=ui.Px(560));
                bool stacked=inner<ui.Px(950);if(stackedResults!=stacked){lower.SuspendLayout();lower.ColumnStyles.Clear();lower.RowStyles.Clear();lower.ColumnCount=stacked?1:2;lower.RowCount=stacked?2:1;lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,stacked?100:68));if(!stacked)lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,32));lower.RowStyles.Add(new RowStyle(SizeType.Percent,stacked?55:100));if(stacked)lower.RowStyles.Add(new RowStyle(SizeType.Percent,45));lower.SetCellPosition(results,new TableLayoutPanelCellPosition(stacked?0:1,stacked?1:0));lower.ResumeLayout(true);stackedResults=stacked;}
                int flowWidth=Math.Max(ui.Px(320),inner-ui.Px(6));rangeNote.MaximumSize=new Size(flowWidth-ui.Px(8),0);
                int lineHeight=rangeLine.GetPreferredSize(new Size(flowWidth,0)).Height+rangeLine.Margin.Vertical+ui.Px(2);
                int buttonsHeight=buttonLine.GetPreferredSize(new Size(flowWidth,0)).Height+buttonLine.Margin.Vertical+ui.Px(2);
                range.RowStyles[0].Height=lineHeight;range.RowStyles[1].Height=buttonsHeight;range.Height=lineHeight+buttonsHeight+range.Padding.Vertical;
                lower.Height=ui.Px(stacked?650:280);root.ResumeLayout(true);root.PerformLayout();
                if(!stacked){int available=scroll.ClientSize.Height-lower.Top-root.Padding.Bottom-ui.Px(12);lower.Height=Math.Max(ui.Px(280),available);root.PerformLayout();}
            }finally{arranging=false;}
        }
        public static double Number(string text,string label) {double value;string normalized=text.Trim().Replace('−','-').Replace('－','-');if(!Double.TryParse(normalized,NumberStyles.Float,CultureInfo.InvariantCulture,out value)||!Engine.Finite(value))throw new ArgumentException(label+"：请输入有效数字。");return value;}
        public Settings Read() {
            var s=new Settings {Name=name.Text,CircuitCount=count.SelectedIndex+1,Direction=direction.SelectedIndex==0?"Horizontal":"Vertical",XStart=Number(xStart.Text,"X起点"),XEnd=Number(xEnd.Text,"X终点"),YStart=Number(yStart.Text,"Y起点 / 观察高度"),YEnd=Number(yEnd.Text,"Y终点"),FixedX=Number(fixedX.Text,"固定X"),Step=Number(step.Text,"步长")};
            for(int i=0;i<4;i++) {if(i<s.CircuitCount)s.Circuits.Add(editors[i].Get());else try{s.Circuits.Add(editors[i].Get());}catch(ArgumentException){s.Circuits.Add(new Circuit());}}return s;
        }
        public void Apply(Settings s) {
            loading=true;name.Text=s.Name;count.SelectedIndex=s.CircuitCount-1;direction.SelectedIndex=s.Direction=="Vertical"?1:0;
            xStart.Text=s.XStart.ToString("G15",CultureInfo.InvariantCulture);xEnd.Text=s.XEnd.ToString("G15",CultureInfo.InvariantCulture);yStart.Text=s.YStart.ToString("G15",CultureInfo.InvariantCulture);yEnd.Text=s.YEnd.ToString("G15",CultureInfo.InvariantCulture);fixedX.Text=s.FixedX.ToString("G15",CultureInfo.InvariantCulture);step.Text=s.Step.ToString("G15",CultureInfo.InvariantCulture);
            for(int i=0;i<4;i++)editors[i].Set(i<s.Circuits.Count?s.Circuits[i]:new Circuit());loading=false;UpdateEnabled();Dirty(this,EventArgs.Empty);
        }
        void UpdateEnabled() {for(int i=0;i<4;i++)editors[i].Enabled=i<=count.SelectedIndex;bool h=direction.SelectedIndex!=1;xStart.Enabled=xEnd.Enabled=h;yEnd.Enabled=fixedX.Enabled=!h;ResponsiveLayout();}
        void ExportsEnabled(bool enabled) {exportCsv.Enabled=exportJson.Enabled=exportPng.Enabled=csvMenu.Enabled=jsonMenu.Enabled=pngMenu.Enabled=enabled;}
        void Dirty(object sender,EventArgs e) {if(loading)return;result=null;plot.Result=null;plot.Invalidate();grid.RowCount=0;summary.Text="参数已更改\n请重新计算";status.Text="输入修改后，旧结果与导出按钮自动失效。";ExportsEnabled(false);}
        public void Compute(bool magnetic) {
            try {Cursor=Cursors.WaitCursor;result=Engine.Calculate(Read());plot.Result=result;plot.Magnetic=magnetic;plot.Invalidate();grid.Columns[0].HeaderText=result.Inputs.Direction=="Horizontal"?"X (m)":"Y (m)";grid.RowCount=result.Points.Count;grid.Invalidate();var ep=result.Points.OrderByDescending(p=>p.E).First();var bp=result.Points.OrderByDescending(p=>p.B).First();summary.Text=String.Format("取点最大值（{0}个点）\nE  {1:0.0000} V/m  @ {2:G6} m\nB  {3:0.000000} μT  @ {4:G6} m",result.Points.Count,ep.E,ep.Position,bp.B,bp.Position);status.Text="计算完成  ·  电场 V/m，磁感应强度 μT  ·  当前导出对应本次计算参数";ExportsEnabled(true);}
            catch(Exception ex){Dirty(this,EventArgs.Empty);status.Text="未计算："+ex.Message;MessageBox.Show(this,ex.Message,"请检查输入",MessageBoxButtons.OK,MessageBoxIcon.Warning);}finally{Cursor=Cursors.Default;}
        }
        void ConfirmExample(Settings s) {if(MessageBox.Show(this,"载入算例将替换当前输入。需要保留时，请先保存参数。","载入算例",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)==DialogResult.OK){Apply(s);Compute(plot.Magnetic);}}
        void OpenContours(){try{using(var form=new ContourForm(Read()))form.ShowDialog(this);}catch(Exception ex){MessageBox.Show(this,ex.Message,"请检查线路参数",MessageBoxButtons.OK,MessageBoxIcon.Warning);}}
        void Open() {using(var d=new OpenFileDialog {Filter="线路参数 (*.json)|*.json",Title="打开线路参数"})if(d.ShowDialog(this)==DialogResult.OK)try{var s=Files.ReadSettings(d.FileName);Apply(s);Compute(plot.Magnetic);}catch(Exception ex){MessageBox.Show(this,ex.Message,"打开失败");}}
        void Save() {try{var s=Read();Engine.Calculate(s);using(var d=new SaveFileDialog {Filter="线路参数 (*.json)|*.json",FileName=SafeName(s.Name)+"_参数.json"})if(d.ShowDialog(this)==DialogResult.OK){Files.Json(d.FileName,s);status.Text="已保存参数："+d.FileName;}}catch(Exception ex){MessageBox.Show(this,ex.Message,"保存失败");}}
        static string SafeName(string name) {foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');return String.IsNullOrWhiteSpace(name)?"线路计算":name;}
        void Export(string kind) {
            if(result==null){MessageBox.Show(this,"请先按当前输入重新计算。");return;}
            string suffix=kind=="png"?(plot.Magnetic?"_磁场曲线":"_电场曲线"):kind=="csv"?"_计算数据":"_完整结果";
            using(var d=new SaveFileDialog {Filter=kind=="png"?"PNG图像 (*.png)|*.png":kind=="csv"?"CSV数据 (*.csv)|*.csv":"完整结果 (*.json)|*.json",FileName=SafeName(result.Inputs.Name)+suffix+"."+kind}) {
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                try {if(kind=="png")Plot.Png(d.FileName,result,plot.Magnetic);else if(kind=="csv")Files.Csv(d.FileName,result);else Files.Json(d.FileName,result);status.Text="已导出："+d.FileName;}catch(Exception ex){MessageBox.Show(this,ex.Message,"导出失败");}
            }
        }
        void Help() {
            MessageBox.Show(this,"输入口径\n• 电压填计算线电压有效值(kV)，程序不自动乘1.05。\n• 电流填每回每相有效值(A)，分裂导线填写该相总电流。\n• d1/d2/d3为三相上、中、下水平坐标；h12/h23为垂直间距；h3为最低线高。\n• 等效半径单位m。零相角偏移表示各回同名相同步。\n\n计算与结果\n• 二维无限长、平行导线模型。电场采用地面镜像和电位系数矩阵；磁场采用实际导线的电流相量叠加，忽略磁场镜像。\n• 输出为电场和磁感应强度有效值(RMS)，不是瞬时峰值或磁场大小的普通平均。\n• 未另建地线、屏蔽、建筑、弧垂曲线及有限档距模型。\n• 最大值指本次离散取点的最大值。等步长不能整除范围时追加终点。\n\n文件\n• CSV保存两种场量的全部取点，可用Excel打开；完整结果JSON同时保存输入、单位和计算时间。\n• 修改输入后必须重算才能导出。参数文件通过“方案”菜单保存和载入。\n\n依据：HJ 24—2020附录C、D的模型；GB 8702—2014的方均根评价量。V2.0 展示版提供合成演示与解析校验算例；工程应用须核对输入和模型适用条件。\n\n显示适配\n• 字体、控件间距按系统缩放协调设置；行高按内容确定。\n• 窄窗口会自动换行；滚动可查看全部参数与结果。\n• 可从“定位”菜单跳到参数、操作区或结果。","计算说明",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        public void Smoke(string folder) {
            Apply(Settings.Synthetic());Compute(true);if(result==null)throw new Exception("界面计算失败。");
            ResponsiveLayout();PerformLayout();Application.DoEvents();UiVerification.CheckTree(root);CheckReachable(exportCsv);
            Files.Csv(Path.Combine(folder,"界面导出数据.csv"),result);Files.Json(Path.Combine(folder,"界面完整结果.json"),result);Plot.Png(Path.Combine(folder,"磁场曲线.png"),result,true);Plot.Png(Path.Combine(folder,"电场曲线.png"),result,false);
            if(File.ReadAllLines(Path.Combine(folder,"界面导出数据.csv"),Encoding.UTF8).Length!=result.Points.Count+1)throw new Exception("CSV导出行数错误。");
            using(var exported=new Bitmap(Path.Combine(folder,"磁场曲线.png")))if(exported.Width!=2400||exported.Height!=1400)throw new Exception("图片尺寸错误。");
            ActiveControl=grid;
            using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(Path.Combine(folder,"界面预览.png"),ImageFormat.Png);}
            Size=MinimumSize;ResponsiveLayout();PerformLayout();Application.DoEvents();UiVerification.CheckTree(root);CheckReachable(exportCsv);CheckReachable(grid);scroll.AutoScrollPosition=Point.Empty;using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(Path.Combine(folder,"最小窗口预览.png"),ImageFormat.Png);}
            step.Text="0.5";if(result!=null||exportCsv.Enabled||exportPng.Enabled)throw new Exception("输入修改未清除旧结果。");
            Apply(Settings.Synthetic());Compute(true);
        }
        void CheckReachable(Control target) {
            scroll.ScrollControlIntoView(target);Application.DoEvents();var targetRect=scroll.RectangleToClient(target.RectangleToScreen(target.ClientRectangle));
            if(!scroll.ClientRectangle.IntersectsWith(targetRect))throw new Exception("滚动后控件仍不可达："+target.Text);
        }
        void GoTo(Control target) {if(target==null)return;Point position=scroll.PointToClient(target.PointToScreen(Point.Empty));scroll.AutoScrollPosition=new Point(0,Math.Max(0,position.Y-scroll.AutoScrollPosition.Y-ui.Px(8)));}
        internal object CaptureLayout(string folder,string id,int width,int height,int circuitCount) {
            ClientSize=new Size(width,height);count.SelectedIndex=circuitCount-1;Compute(true);ResponsiveLayout();PerformLayout();Application.DoEvents();
            ActiveControl=grid;scroll.AutoScrollPosition=Point.Empty;Application.DoEvents();CapturePreview(Path.Combine(folder,id+"_参数.png"));
            try{UiVerification.CheckTree(root);foreach(var editor in editors)editor.CheckInputWidths();CheckReachable(exportCsv);CheckReachable(grid);CheckReachable(editors[circuitCount-1]);}catch(Exception ex){throw new Exception(id+"；窗口="+ClientSize+"；内容="+root.Size+"；列数="+cardColumns+"；"+ex.Message,ex);}
            var diagnostics=new {Id=id,PreviewScale=ui.PreviewScale,SystemAndPreviewScale=ui.Scale,ClientWidth=ClientSize.Width,ClientHeight=ClientSize.Height,CircuitCount=circuitCount,CardColumns=cardColumns,CircuitPanelHeight=circuits.Height,ContentHeight=root.Height,VerticalScroll=scroll.VerticalScroll.Visible,HorizontalScroll=scroll.HorizontalScroll.Visible,SummaryHeight=summary.Height,SummaryPreferredHeight=summary.PreferredHeight,ExportButtonHeight=exportCsv.Height,GridRowHeight=grid.RowTemplate.Height,Passed=true};
            scroll.AutoScrollPosition=Point.Empty;Application.DoEvents();CapturePreview(Path.Combine(folder,id+"_参数.png"));GoTo(range);Application.DoEvents();CapturePreview(Path.Combine(folder,id+"_操作.png"));GoTo(plot);Application.DoEvents();CapturePreview(Path.Combine(folder,id+"_曲线.png"));CheckReachable(grid);CapturePreview(Path.Combine(folder,id+"_结果.png"));
            return diagnostics;
        }
        void CapturePreview(string path) {using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(path,ImageFormat.Png);}}
        internal void CheckResponsiveRoundTrip() {
            Apply(Settings.Synthetic());Settings before=Read();
            foreach(Size size in new[]{new Size(640,480),new Size(1330,900),new Size(800,600),new Size(1330,900)}){ClientSize=size;ResponsiveLayout();Application.DoEvents();UiVerification.CheckTree(root);}
            Settings after=Read();foreach(var p in typeof(Settings).GetProperties())if(p.Name!="Circuits"&&!Object.Equals(p.GetValue(before,null),p.GetValue(after,null)))throw new Exception("调整窗口改变了输入："+p.Name);
            for(int i=0;i<4;i++)foreach(var p in typeof(Circuit).GetProperties())if(!Object.Equals(p.GetValue(before.Circuits[i],null),p.GetValue(after.Circuits[i],null)))throw new Exception("调整窗口改变了线路参数："+p.Name);
        }
    }
    static class UiVerification {
        public static void CheckTree(Control parent) {
            if(parent is DataGridView||parent is ComboBox||parent is TextBox)return;
            var children=parent.Controls.Cast<Control>().Where(c=>c.Visible).ToList();
            foreach(var c in children) {
                Rectangle area=parent.ClientRectangle;area.Inflate(2,2);
                if(!area.Contains(c.Bounds))throw new Exception("控件超出父容器："+c.GetType().Name+" "+c.Text+" "+c.Bounds+" / "+parent.GetType().Name+" "+area);
                if(c is Label||c is Button){Size preferred=c.GetPreferredSize(new Size(c.Width,0));if(c.Height+1<preferred.Height)throw new Exception("文字高度不足："+c.Text+" "+c.Height+" < "+preferred.Height);}
                if(c is TextBox&&c.Height<((TextBox)c).PreferredHeight)throw new Exception("输入框文字被裁切："+c.Text);
                CheckTree(c);
            }
            if(parent is TableLayoutPanel||parent is FlowLayoutPanel)for(int i=0;i<children.Count;i++)for(int j=i+1;j<children.Count;j++)if(children[i].Bounds.IntersectsWith(children[j].Bounds))throw new Exception("控件重叠："+children[i].Text+" / "+children[j].Text);
        }
        public static void Run(string folder) {
            Directory.CreateDirectory(folder);var checks=new List<object>();
            foreach(float scale in new[]{1f,1.25f,1.5f,1.75f,2f})using(var form=new MainForm(scale)) {
                form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-30000,-30000);form.Show();Application.DoEvents();
                foreach(var viewport in new[]{new Size(1330,820),new Size(1000,700),new Size(760,520)})foreach(int circuits in new[]{2,4}) {
                    string id=(scale*100).ToString("0")+"pct_"+viewport.Width+"x"+viewport.Height+"_"+circuits+"回";
                    checks.Add(form.CaptureLayout(folder,id,viewport.Width,viewport.Height,circuits));
                }
                foreach(int circuits in new[]{1,3})checks.Add(form.CaptureLayout(folder,(scale*100).ToString("0")+"pct_1330x820_"+circuits+"回",1330,820,circuits));
                form.CheckResponsiveRoundTrip();form.Close();
                var ui=new UiMetrics(scale);
                using(var dialog=new NumericDialog("等效半径换算",new[]{"分裂数（1至12）","子导线半径 (mm)","相邻子导线间距 (mm)"},new[]{4.0,16.8,500.0},"规则多边形布置；单导线时不使用分裂间距。",ui)) {
                    dialog.ShowInTaskbar=false;dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new Point(-30000,-30000);dialog.Show();Application.DoEvents();
                    var container=(Panel)dialog.Controls[0];CheckTree(container.Controls[0]);
                    using(var bmp=new Bitmap(dialog.Width,dialog.Height)){dialog.DrawToBitmap(bmp,new Rectangle(0,0,dialog.Width,dialog.Height));bmp.Save(Path.Combine(folder,(scale*100).ToString("0")+"pct_换算窗口.png"),ImageFormat.Png);}dialog.Close();
                }
            }
            Files.Json(Path.Combine(folder,"界面适配验证.json"),new {Passed=true,Version="2.0.0",Method="在当前系统DPI下同步放大字体与布局，模拟100/125/150/175/200%缩放；未修改系统显示设置。非多台真实设备测试。",Cases=checks,Checks=new[]{"参数标签、换算按钮、摘要高度","控件无重叠与父容器裁切","滚动后可访问导出和结果表","窗口反复缩放不改变参数","2回/4回自动换行","换算窗口字体与布局"}});
        }
    }
    public sealed class ReferencePoint { public double X { get; set; } public double E { get; set; } public double B { get; set; } }
    public sealed class ReferenceCase { public string Name { get; set; } public Settings Inputs { get; set; } public List<ReferencePoint> Points { get; set; } }
    public static class Verify {
        static void Assert(bool pass,string message) {if(!pass)throw new Exception(message);}
        public static void Run(string referencePath,string folder) {
            Directory.CreateDirectory(folder);var cases=Files.Serializer().Deserialize<List<ReferenceCase>>(File.ReadAllText(referencePath,Encoding.UTF8));var checks=new List<object>();
            foreach(var test in cases){var r=Engine.Calculate(test.Inputs);Assert(r.Points.Count==test.Points.Count,"取点数不匹配："+test.Name);double de=0,db=0;for(int i=0;i<r.Points.Count;i++){Assert(Math.Abs(r.Points[i].Position-test.Points[i].X)<1e-8,"坐标不一致");de=Math.Max(de,Math.Abs(r.Points[i].E-test.Points[i].E));db=Math.Max(db,Math.Abs(r.Points[i].B-test.Points[i].B));}Assert(de<1e-7&&db<1e-9,"与原Python计算不一致："+test.Name);checks.Add(new{Name=test.Name,Points=r.Points.Count,MaxElectricDifference=de,MaxMagneticDifference=db});}
            var analytical=Engine.Calculate(Settings.Analytic());Assert(Math.Abs(analytical.Points.Single(p=>p.X==0).B-20)<1e-10,"三相20μT校验失败");
            var s=Settings.Synthetic();var first=Engine.Calculate(s);foreach(var c in s.Circuits)c.CurrentA*=2;var doubled=Engine.Calculate(s);Assert(Math.Abs(doubled.Points[70].B/first.Points[70].B-2)<1e-12,"电流线性失败");Assert(Math.Abs(doubled.Points[70].E-first.Points[70].E)<1e-9,"电流影响了电场");
            Assert(Math.Abs(Engine.BundleRadius(2,.0134,.6)-Math.Sqrt(.0134*.6))<1e-15,"双分裂半径失败");Assert(Math.Abs(Engine.BundleRadius(4,.0168,.5)-.23344446066420219)<1e-14,"四分裂半径失败");Assert(Math.Abs(Engine.CapacityCurrent(1080,220)-2834.264957839981)<1e-9,"容量换算失败");
            Assert(Engine.Grid(-1,1,.3).Last()==1,"未包含范围终点");
            bool rejected=false;try{var invalid=Settings.Synthetic();invalid.Step=0;Engine.Calculate(invalid);}catch(ArgumentException){rejected=true;}Assert(rejected,"未拒绝零步长");
            rejected=false;try{var invalid=Settings.Analytic();invalid.YStart=11.5;Engine.Calculate(invalid);}catch(ArgumentException){rejected=true;}Assert(rejected,"未拒绝落在导线内的预测点");
            string saved=Path.Combine(folder,"参数往返测试.json");Files.Json(saved,Settings.Synthetic());var round=Engine.Calculate(Files.ReadSettings(saved));Assert(Math.Abs(round.Points[70].B-first.Points[70].B)<1e-12,"参数保存读取改变结果");
            using(var form=new MainForm()){form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-30000,-30000);form.Show();Application.DoEvents();form.Smoke(folder);form.Close();}
            Files.Json(Path.Combine(folder,"验证结果.json"),new {Passed=true,Version="2.0.0",CalculatedAt=DateTimeOffset.Now.ToString("o"),ReferenceCases=checks,AnalyticThreePhaseMicroT=20,Checks=new[]{"原Python多工况全点比对","三相解析解20μT","电流线性与E/B相互独立","双/四分裂半径","MVA换算","范围终点","输入异常拦截","参数保存读取","界面绘制","CSV及PNG导出","参数变化清除旧结果"}});
        }
    }
    static class Program {
        [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
        [STAThread] static int Main(string[] args) {
            try {SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                if(args.Length==3&&args[0]=="--verify"){Verify.Run(args[1],args[2]);return 0;}
                if(args.Length==2&&args[0]=="--verify-ui"){UiVerification.Run(args[1]);return 0;}
                if(args.Length==2&&args[0]=="--verify-contours"){ContourVerify.Run(args[1]);return 0;}
                if(args.Length==3&&args[0]=="--calculate"){Files.Json(args[2],Engine.Calculate(Files.ReadSettings(args[1])));return 0;}
                Application.Run(new MainForm());return 0;
            }catch(Exception ex){if(args.Length==2&&args[0].StartsWith("--verify-")){Directory.CreateDirectory(args[1]);File.WriteAllText(Path.Combine(args[1],"验证失败.txt"),ex.ToString(),Encoding.UTF8);}else if(args.Length>=3){string dest=args[0]=="--verify"?Path.Combine(args[2],"验证失败.txt"):args[2]+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dest)));File.WriteAllText(dest,ex.ToString(),Encoding.UTF8);}else MessageBox.Show(ex.Message,"启动失败",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;}
        }
    }
}
