using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace OverheadField {
    public sealed class ContourSetup {
        public int SchemaVersion {get;set;} public Settings Inputs {get;set;} public AreaSettings Area {get;set;}
        public double[] ElectricLevels {get;set;} public double[] MagneticLevels {get;set;} public int Style {get;set;}
    }
    public sealed class ContourExport {
        public ContourSetup Setup {get;set;} public AreaResult Result {get;set;}
        public string Interpolation {get;set;}
    }
    sealed class ContourForm : Form {
        readonly UiMetrics ui;Settings inputs;
        readonly Dictionary<string,TextBox> fields=new Dictionary<string,TextBox>();
        readonly TextBox electricLevels=new TextBox(),magneticLevels=new TextBox();
        readonly ComboBox quantity=new ComboBox(),style=new ComboBox();
        readonly Label status=new Label(),sourceLabel=new Label();
        readonly ProgressBar progress=new ProgressBar();
        readonly Button compute,cancel,exportPng,exportCsv,exportJson;
        readonly Panel scroll=new Panel();readonly TableLayoutPanel content=new TableLayoutPanel(),levelsPanel=new TableLayoutPanel();
        readonly FlowLayoutPanel ranges=new FlowLayoutPanel(),actions=new FlowLayoutPanel();
        readonly ContourPlot plot=new ContourPlot();readonly BackgroundWorker worker=new BackgroundWorker();
        readonly ToolStripMenuItem exportMenu=new ToolStripMenuItem("导出");
        ContourBundle bundle;bool loading,busy,arranging,levelsDirty;
        public ContourForm(Settings settings):this(settings,1f){}
        internal ContourForm(Settings settings,float previewScale){
            inputs=Files.Clone(settings);ui=new UiMetrics(previewScale);Font=ui.Font;AutoScaleMode=AutoScaleMode.None;Text="二维电磁场等值线图 · V2.0 展示版";StartPosition=FormStartPosition.CenterParent;BackColor=Color.FromArgb(241,245,249);
            var work=Screen.PrimaryScreen.WorkingArea;MinimumSize=new Size(Math.Min(640,work.Width),Math.Min(480,work.Height));ClientSize=new Size(Math.Min(ui.Px(1320),work.Width-32),Math.Min(ui.Px(960),work.Height-64));
            scroll.Dock=DockStyle.Fill;scroll.AutoScroll=true;Controls.Add(scroll);
            content.AutoSize=true;content.AutoSizeMode=AutoSizeMode.GrowAndShrink;content.ColumnCount=1;content.RowCount=5;content.Padding=ui.Pad(8);content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));for(int i=0;i<5;i++)content.RowStyles.Add(new RowStyle(SizeType.AutoSize));scroll.Controls.Add(content);
            var menu=new MenuStrip{Dock=DockStyle.Top,Font=ui.Font};var scheme=new ToolStripMenuItem("二维方案");scheme.DropDownItems.Add("打开二维参数…",null,delegate{OpenSetup();});scheme.DropDownItems.Add("保存二维参数…",null,delegate{SaveSetup();});scheme.DropDownItems.Add("关闭",null,delegate{Close();});menu.Items.Add(scheme);
            exportMenu.DropDownItems.Add("电场图 PNG",null,delegate{Export("png",false);});exportMenu.DropDownItems.Add("磁场图 PNG",null,delegate{Export("png",true);});exportMenu.DropDownItems.Add("全部网格数据 CSV",null,delegate{Export("csv",false);});exportMenu.DropDownItems.Add("完整结果 JSON",null,delegate{Export("json",false);});menu.Items.Add(exportMenu);
            var go=new ToolStripMenuItem("定位");go.DropDownItems.Add("参数设置",null,delegate{scroll.AutoScrollPosition=Point.Empty;});go.DropDownItems.Add("操作按钮",null,delegate{GoTo(actions);});go.DropDownItems.Add("等值线图",null,delegate{GoTo(plot);});menu.Items.Add(go);menu.Items.Add("说明",null,delegate{ShowHelp();});Controls.Add(menu);
            sourceLabel.AutoSize=true;sourceLabel.Dock=DockStyle.Top;sourceLabel.Padding=ui.Pad(5);sourceLabel.ForeColor=Color.FromArgb(24,52,86);content.Controls.Add(sourceLabel,0,0);
            ranges.Dock=DockStyle.Top;ranges.WrapContents=true;
            AddRange("X起点(m)","XMin");AddRange("X终点(m)","XMax");AddRange("Y起点(m)","YMin");AddRange("Y终点(m)","YMax");AddRange("X步长(m)","StepX");AddRange("Y步长(m)","StepY");content.Controls.Add(ranges,0,1);
            levelsPanel.Dock=DockStyle.Top;levelsPanel.ColumnCount=2;levelsPanel.RowCount=2;levelsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));levelsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(var box in new[]{electricLevels,magneticLevels}){box.Multiline=true;box.ScrollBars=ScrollBars.Vertical;box.Dock=DockStyle.Fill;box.Margin=ui.Pad(4);box.TextChanged+=delegate{if(!loading){levelsDirty=true;plot.Data=null;plot.Mesh=null;plot.RefreshPlot();UpdateExportState();status.Text="分级值已更改，请点击“计算二维场”刷新图形。";}};}
            levelsPanel.RowStyles.Add(new RowStyle(SizeType.Percent,50));levelsPanel.RowStyles.Add(new RowStyle(SizeType.Percent,50));levelsPanel.Controls.Add(ui.Label("电场分级 (V/m)"),0,0);levelsPanel.Controls.Add(electricLevels,1,0);levelsPanel.Controls.Add(ui.Label("磁场分级 (μT)"),0,1);levelsPanel.Controls.Add(magneticLevels,1,1);content.Controls.Add(levelsPanel,0,2);
            actions.Dock=DockStyle.Top;actions.WrapContents=true;quantity.DropDownStyle=ComboBoxStyle.DropDownList;quantity.Items.AddRange(new object[]{"电场 E (V/m)","磁场 B (μT)"});quantity.Width=ui.Px(150);quantity.Margin=ui.Pad(4);quantity.SelectedIndex=0;quantity.SelectedIndexChanged+=delegate{UpdatePlot();};actions.Controls.Add(quantity);
            style.DropDownStyle=ComboBoxStyle.DropDownList;style.Items.AddRange(new object[]{"彩色分级图","等值线图（带数值）","彩色 + 等值线"});style.Width=ui.Px(215);style.Margin=ui.Pad(4);style.SelectedIndex=0;style.SelectedIndexChanged+=delegate{UpdatePlot();};actions.Controls.Add(style);
            compute=ui.Button("计算二维场");compute.BackColor=Color.FromArgb(12,139,119);compute.ForeColor=Color.White;compute.Click+=delegate{BeginCompute();};actions.Controls.Add(compute);
            cancel=ui.Button("取消计算");cancel.Click+=delegate{worker.CancelAsync();status.Text="正在取消…";};cancel.Enabled=false;actions.Controls.Add(cancel);
            exportPng=ui.Button("导出当前图 PNG");exportPng.Click+=delegate{Export("png",quantity.SelectedIndex==1);};actions.Controls.Add(exportPng);
            exportCsv=ui.Button("导出网格 CSV");exportCsv.Click+=delegate{Export("csv",false);};actions.Controls.Add(exportCsv);
            exportJson=ui.Button("导出完整结果");exportJson.Click+=delegate{Export("json",false);};actions.Controls.Add(exportJson);
            var report=ui.Button("默认分级预设");report.Click+=delegate{electricLevels.Text=AreaEngine.LevelText(AreaEngine.ReportE);magneticLevels.Text=AreaEngine.LevelText(AreaEngine.ReportB);};actions.Controls.Add(report);content.Controls.Add(actions,0,3);
            plot.Dock=DockStyle.Top;plot.ScreenScale=ui.Scale;content.Controls.Add(plot,0,4);
            status.Dock=DockStyle.Bottom;status.AutoSize=true;status.Padding=ui.Pad(6);status.ForeColor=Color.FromArgb(75,94,115);Controls.Add(status);progress.Dock=DockStyle.Bottom;progress.Height=ui.Px(8);progress.Visible=false;Controls.Add(progress);
            worker.WorkerReportsProgress=true;worker.WorkerSupportsCancellation=true;
            worker.DoWork+=delegate(object sender,DoWorkEventArgs e){var request=(ContourSetup)e.Argument;try{e.Result=ComputeBundle(request,p=>worker.ReportProgress(p),()=>worker.CancellationPending);}catch(OperationCanceledException){e.Cancel=true;}};
            worker.ProgressChanged+=delegate(object sender,ProgressChangedEventArgs e){OnUi(delegate{if(!busy)return;progress.Value=e.ProgressPercentage;status.Text=e.ProgressPercentage<66?"正在计算二维网格… "+e.ProgressPercentage+"%":"正在生成分级区域与等值线… "+e.ProgressPercentage+"%";});};
            worker.RunWorkerCompleted+=delegate(object sender,RunWorkerCompletedEventArgs e){OnUi(delegate{if(e.Cancelled){bundle=null;status.Text="已取消计算。";}else if(e.Error!=null){bundle=null;status.Text="未完成："+e.Error.Message;MessageBox.Show(this,e.Error.Message,"二维计算失败",MessageBoxButtons.OK,MessageBoxIcon.Warning);}else{bundle=(ContourBundle)e.Result;levelsDirty=false;UpdatePlot();GoTo(plot);}SetBusy(false);UpdateExportState();});};
            FormClosing+=delegate(object sender,FormClosingEventArgs e){if(busy){worker.CancelAsync();e.Cancel=true;status.Text="正在取消计算，结束后即可关闭窗口。";}};
            scroll.ClientSizeChanged+=delegate{Arrange();};ClientSizeChanged+=delegate{status.MaximumSize=new Size(ClientSize.Width,0);};
            var positions=AreaEngine.Positions(inputs);double top=positions.Max(w=>w.Y);var area=new AreaSettings{XMin=inputs.XStart,XMax=inputs.XEnd,YMax=Math.Ceiling((top+10)/10)*10};if(area.XMax<=area.XMin){area.XMin=positions.Min(w=>w.X)-50;area.XMax=positions.Max(w=>w.X)+50;}
            ApplySetup(new ContourSetup{SchemaVersion=1,Inputs=inputs,Area=area,ElectricLevels=(double[])AreaEngine.ReportE.Clone(),MagneticLevels=(double[])AreaEngine.ReportB.Clone(),Style=0});Arrange();
        }
        void AddRange(string label,string key){var group=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,Margin=ui.Pad(2)};group.Controls.Add(ui.Label(label));var box=new TextBox{Width=ui.Px(80),TextAlign=HorizontalAlignment.Right,Margin=ui.Pad(4)};box.TextChanged+=delegate{if(!loading)ClearResult();};fields[key]=box;group.Controls.Add(box);ranges.Controls.Add(group);}
        void Arrange(){if(arranging)return;arranging=true;try{
            int width=Math.Max(ui.Px(630),scroll.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-ui.Px(2));content.MinimumSize=new Size(width,0);content.MaximumSize=new Size(width,0);content.Width=width;int inside=width-content.Padding.Horizontal-6;
            sourceLabel.MaximumSize=new Size(inside,0);ranges.Height=ranges.GetPreferredSize(new Size(inside,0)).Height+ui.Px(6);actions.Height=actions.GetPreferredSize(new Size(inside,0)).Height+ui.Px(8);levelsPanel.Height=Math.Max(ui.Px(106),Font.Height*4+ui.Px(22));plot.Height=Math.Max(ui.Px(460),(int)(inside*2.0/3));status.MaximumSize=new Size(ClientSize.Width,0);content.PerformLayout();
        }finally{arranging=false;}}
        void GoTo(Control target){var p=scroll.PointToClient(target.PointToScreen(Point.Empty));scroll.AutoScrollPosition=new Point(0,Math.Max(0,p.Y-scroll.AutoScrollPosition.Y-ui.Px(8)));}
        void ClearResult(){bundle=null;plot.Data=null;plot.Mesh=null;plot.RefreshPlot();status.Text="二维范围已更改，请重新计算；此前结果不能导出。";UpdateExportState();}
        void OnUi(Action action){if(IsDisposed||Disposing)return;Action safe=delegate{if(!IsDisposed&&!Disposing)action();};if(InvokeRequired)BeginInvoke(safe);else safe();}
        void UpdateExportState(){bool ready=!busy&&bundle!=null&&!levelsDirty;exportPng.Enabled=exportCsv.Enabled=exportJson.Enabled=exportMenu.Enabled=ready;}
        void SetBusy(bool value){busy=value;compute.Enabled=!value;cancel.Enabled=value;ranges.Enabled=levelsPanel.Enabled=!value;foreach(Control c in actions.Controls)if(c.Text=="默认分级预设")c.Enabled=!value;progress.Visible=value;progress.Value=0;UpdateExportState();}
        ContourSetup ReadSetup(){var area=new AreaSettings();foreach(var p in typeof(AreaSettings).GetProperties())p.SetValue(area,MainForm.Number(fields[p.Name].Text,p.Name),null);return new ContourSetup{SchemaVersion=1,Inputs=Files.Clone(inputs),Area=area,ElectricLevels=AreaEngine.ParseLevels(electricLevels.Text),MagneticLevels=AreaEngine.ParseLevels(magneticLevels.Text),Style=style.SelectedIndex};}
        void ApplySetup(ContourSetup s){if(s==null||s.SchemaVersion!=1||s.Inputs==null||s.Area==null||s.ElectricLevels==null||s.MagneticLevels==null||s.Style<0||s.Style>2)throw new ArgumentException("不是支持的二维方案文件。");AreaEngine.ParseLevels(AreaEngine.LevelText(s.ElectricLevels));AreaEngine.ParseLevels(AreaEngine.LevelText(s.MagneticLevels));AreaEngine.Positions(s.Inputs);
            loading=true;inputs=Files.Clone(s.Inputs);foreach(var p in typeof(AreaSettings).GetProperties())fields[p.Name].Text=((double)p.GetValue(s.Area,null)).ToString("G15",CultureInfo.InvariantCulture);electricLevels.Text=AreaEngine.LevelText(s.ElectricLevels);magneticLevels.Text=AreaEngine.LevelText(s.MagneticLevels);style.SelectedIndex=s.Style;sourceLabel.Text=inputs.Name+"  ·  "+inputs.CircuitCount+"回  ·  本窗口使用打开时的线路参数；主窗口修改后请重新打开。";loading=false;levelsDirty=false;ClearResult();Arrange();
        }
        static ContourBundle ComputeBundle(ContourSetup s,Action<int> progress,Func<bool> cancel){var r=AreaEngine.Calculate(s.Inputs,s.Area,progress,cancel);var e=ContourMesh.Build(r,false,s.ElectricLevels,cancel);if(progress!=null)progress(82);var b=ContourMesh.Build(r,true,s.MagneticLevels,cancel);if(progress!=null)progress(100);return new ContourBundle{Result=r,Electric=e,Magnetic=b};}
        void BeginCompute(){if(busy)return;try{var s=ReadSetup();ClearResult();SetBusy(true);worker.RunWorkerAsync(s);}catch(Exception ex){SetBusy(false);MessageBox.Show(this,ex.Message,"请检查二维参数",MessageBoxButtons.OK,MessageBoxIcon.Warning);}}
        void UpdatePlot(){if(bundle==null||levelsDirty)return;plot.Data=bundle.Result;plot.Magnetic=quantity.SelectedIndex==1;plot.Mesh=plot.Magnetic?bundle.Magnetic:bundle.Electric;plot.Style=style.SelectedIndex;plot.RefreshPlot();status.Text=String.Format("已完成 {0} × {1} = {2} 个网格点；有效 {3} 点。E：V/m，B：μT。",bundle.Result.X.Length,bundle.Result.Y.Length,bundle.Result.Points.Count,bundle.Result.Points.Count(p=>p.E.HasValue));}
        static string SafeName(string value){foreach(char c in Path.GetInvalidFileNameChars())value=value.Replace(c,'_');return String.IsNullOrWhiteSpace(value)?"二维等值线":value;}
        void Export(string kind,bool magnetic){if(bundle==null||levelsDirty||busy)return;string suffix=kind=="png"?(magnetic?"_磁场等值线":"_电场等值线"):kind=="csv"?"_二维网格":"_二维完整结果";
            using(var d=new SaveFileDialog{Filter=kind=="png"?"PNG图片 (*.png)|*.png":kind=="csv"?"CSV网格数据 (*.csv)|*.csv":"完整结果 (*.json)|*.json",FileName=SafeName(inputs.Name)+suffix+"."+kind}){if(d.ShowDialog(this)!=DialogResult.OK)return;try{Cursor=Cursors.WaitCursor;if(kind=="png")ContourDrawing.Png(d.FileName,bundle.Result,magnetic?bundle.Magnetic:bundle.Electric,magnetic,style.SelectedIndex);else if(kind=="csv")AreaEngine.Csv(d.FileName,bundle.Result);else Files.Json(d.FileName,new ContourExport{Setup=ReadSetup(),Result=bundle.Result,Interpolation="规则网格划分三角形，按顶点场量线性插值；屏蔽与导线等效截面相交的单元。"});status.Text="已导出："+d.FileName;}catch(Exception ex){MessageBox.Show(this,ex.Message,"导出失败");}finally{Cursor=Cursors.Default;}}
        }
        void SaveSetup(){if(busy)return;try{var s=ReadSetup();using(var d=new SaveFileDialog{Filter="二维方案 (*.json)|*.json",FileName=SafeName(inputs.Name)+"_二维参数.json"})if(d.ShowDialog(this)==DialogResult.OK)Files.Json(d.FileName,s);}catch(Exception ex){MessageBox.Show(this,ex.Message,"参数保存失败");}}
        void OpenSetup(){if(busy)return;using(var d=new OpenFileDialog{Filter="二维方案 (*.json)|*.json"})if(d.ShowDialog(this)==DialogResult.OK)try{if(new FileInfo(d.FileName).Length>1000000)throw new ArgumentException("参数文件超过1MB。");ApplySetup(Files.Serializer().Deserialize<ContourSetup>(File.ReadAllText(d.FileName,Encoding.UTF8)));}catch(Exception ex){MessageBox.Show(this,ex.Message,"参数读取失败");}}
        void ShowHelp(){MessageBox.Show(this,"二维范围\nX为水平距离、Y为离地高度，单位m。XY步长决定计算网格，最多250000点。\n\n图形\n“彩色分级图”按数值区间着色；“等值线图”绘制带数值曲线，可选择叠加显示。分级值单位分别为V/m和μT，必须从小到大。\n\n计算\n逐个网格点沿用主程序的电场、磁场有效值公式。网格内采用三角形线性插值描绘边界。导线等效截面内的点不计算、导出留空；与等效截面相交的单元不绘制或插值。黑点为导线位置，不是实际比例的导线图。\n\n输出\nPNG为3000×2000像素、300dpi；CSV包含全部网格点及两种场量。完整结果包含范围、分级值、线路参数和数据。分级边界仅用于绘图，不自动表示适用的评价限值；缩小步长可检查边界稳定性。\n\n展示算例使用合成线路参数，用于演示功能和数值校验。","二维等值线说明");}
        internal void VerifyCapture(AreaResult result,ContourMesh e,ContourMesh b,string folder,float scale){
            ApplySetup(new ContourSetup{SchemaVersion=1,Inputs=result.Inputs,Area=result.Area,ElectricLevels=e.Levels,MagneticLevels=b.Levels,Style=0});bundle=new ContourBundle{Result=result,Electric=e,Magnetic=b};levelsDirty=false;UpdatePlot();UpdateExportState();ClientSize=new Size(1200,800);Arrange();Application.DoEvents();UiVerification.CheckTree(content);GoTo(actions);Application.DoEvents();CapturePreview(Path.Combine(folder,"二维界面_"+(scale*100).ToString("0")+"pct_操作.png"));GoTo(plot);Application.DoEvents();CapturePreview(Path.Combine(folder,"二维界面_"+(scale*100).ToString("0")+"pct_图.png"));
            ClientSize=new Size(760,520);Arrange();Application.DoEvents();UiVerification.CheckTree(content);GoTo(actions);CapturePreview(Path.Combine(folder,"二维界面_"+(scale*100).ToString("0")+"pct_窄窗.png"));
            fields["StepX"].Text="0.75";if(bundle!=null||exportCsv.Enabled)throw new Exception("二维范围改变后仍可导出旧数据。");
            bundle=new ContourBundle{Result=result,Electric=e,Magnetic=b};levelsDirty=false;UpdateExportState();electricLevels.Text="500,1000,2000";if(exportPng.Enabled||plot.Data!=null)throw new Exception("分级值改变后仍显示旧图。");
            // Exercise the same asynchronous compute entry point used by the button.
            var setup=new ContourSetup{SchemaVersion=1,Inputs=Settings.Synthetic(),Area=new AreaSettings{XMin=-2,XMax=2,YMin=0,YMax=2,StepX=1,StepY=1},ElectricLevels=AreaEngine.ReportE,MagneticLevels=AreaEngine.ReportB,Style=2};
            ApplySetup(setup);string saved=Path.Combine(folder,"二维参数往返_"+(scale*100).ToString("0")+"pct.json");Files.Json(saved,ReadSetup());ApplySetup(Files.Serializer().Deserialize<ContourSetup>(File.ReadAllText(saved,Encoding.UTF8)));var restored=ReadSetup();if(restored.Area.StepX!=1||restored.Style!=2||!restored.ElectricLevels.SequenceEqual(AreaEngine.ReportE))throw new Exception("二维参数往返改变输入。");
            BeginCompute();var clock=System.Diagnostics.Stopwatch.StartNew();while(busy&&clock.Elapsed.TotalSeconds<20){Application.DoEvents();System.Threading.Thread.Sleep(10);}if(busy){worker.CancelAsync();throw new Exception("二维后台计算未按时完成。");}if(bundle==null||bundle.Result.Points.Count!=15||!exportPng.Enabled)throw new Exception("二维计算按钮流程失败：points="+(bundle==null?-1:bundle.Result.Points.Count)+"，export="+exportPng.Enabled+"，status="+status.Text);
        }
        void CapturePreview(string path){using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(path,System.Drawing.Imaging.ImageFormat.Png);}}
    }
}
