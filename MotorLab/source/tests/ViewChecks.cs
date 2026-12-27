using System.IO.Compression;
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MotorLab {
    sealed partial class Station {
        void SaveView(string name,int width=1170,int height=784){
            var view=(FrameworkElement)window.Content;
            view.Measure(new Size(width,height));view.Arrange(new Rect(0,0,width,height));
            view.UpdateLayout();
            var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            image.Render(view);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using(var output=File.Create("tests/"+name+".png"))png.Save(output);
        }
        void Click(string name){
            Button b=(Button)Root.FindName(name);
            if(!b.IsEnabled)throw new Exception("Button disabled: "+name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void Assert(bool ok,string msg){
            if(!ok)throw new Exception(msg);
            Console.WriteLine("PASS "+msg);
        }
        void PumpUntil(Func<bool> ready){
            var stop=DateTime.Now.AddSeconds(12);
            var f=new DispatcherFrame();
            var wait=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(10)};
            wait.Tick+=delegate{if(ready()||DateTime.Now>stop) f.Continue=false;};
            wait.Start();Dispatcher.PushFrame(f);wait.Stop();
            if(!ready())throw new Exception("Timed out at "+T("Title").Text);
        }
        public int QuickCheck(string[] args){
            try{
                SaveView("preview");
                Click("Live");SaveView("serial");
                var ports=C<ComboBox>("Port");
                if(!ports.Items.Contains("ST-Link/V2  ·  SWD"))ports.Items.Add("ST-Link/V2  ·  SWD");
                ports.SelectedItem="ST-Link/V2  ·  SWD";
                Assert(B("Go").Content.ToString()=="连接 ST-Link" && C<StackPanel>("ComPanel").Visibility==Visibility.Collapsed,
                    "SWD 独立显示，隐藏波特率和从站地址");
                Input("Rating").Text="7.4";Input("Supply").Text="12";
                Assert(T("Theoretical")!=null && T("Theoretical").Text=="61.67%" &&
                    T("WholeLimit").Text=="61%" && T("MeanAtLimit").Text=="7.32 V",
                    "设备自检实时显示 7.4 V / 12 V 的理论值、向下取整值及对应平均电压");
                Assert(T("FirmwareLimit").Text.Contains("60%") && T("FirmwareLimit").Text.Contains("7.20 V"),
                    "设备自检单独显示已知固件的限制");
                SaveView("voltage");
                Assert(BuildReport().Contains("61.67%") && BuildReport().Contains("7.32 V") && BuildReport().Contains("未写入主控"),"报告同步换算和只读状态");
                Input("Rating").Text="6";
                Assert(T("WholeLimit").Text=="50%" && T("FirmwareLimit").Text.Contains("50%"),"固件对照采用两者较低值");
                foreach(string invalid in new[]{"","0","-1","12.345","abc"}){
                    Input("Supply").Text=invalid;
                    Assert(T("Theoretical").Text=="—" && T("WholeLimit").Text=="—" && T("MeanAtLimit").Text=="—" &&
                           !T("FirmwareLimit").Text.Contains("50%"),"无效输入清除旧结果 ["+invalid+"]");
                }
                Click("Go");
                Assert(T("Prompt").Text.Contains("电压"),"缺少电压禁止连接");
                Input("Rating").Text="7.4";Input("Supply").Text="12";
                Click("Go");
                Assert(T("Prompt").Text.Contains("物理断开") && !B("Stop").IsEnabled,"无断电确认不连接 ST-Link");
                ports.Items.Add("COM_TEST");ports.SelectedItem="COM_TEST";
                Assert(B("Go").Content.ToString()=="连接编码器" && C<StackPanel>("ComPanel").Visibility==Visibility.Visible,
                    "选择普通端口后保留原串口自检");
                Click("File");SaveView("record");
                Click("Demo");
                Input("Rating").Text="0.01";Input("Supply").Text="12";
                Click("Go");
                Assert(T("WholeLimit").Text=="0%" && !B("Stop").IsEnabled && !Box("Smooth").IsEnabled,
                    "无可用整数档时不开始演练");
                Input("Rating").Text="1.2";Input("Second").Text="17";
                Click("Go");PumpUntil(()=>Box("Smooth").IsEnabled);
                Assert(!B("Go").IsEnabled,"手转后仍需单独确认顺畅");
                Box("Smooth").IsChecked=true;
                Click("Go");PumpUntil(()=>B("Go").IsEnabled);
                SaveView("pause");
                Assert(T("FValue").Text=="8 %" && T("RValue").Text=="—","首个未响应档后暂停，不自动换向");
                Click("Go");
                Assert(!Box("Smooth").IsEnabled && Box("Smooth").IsChecked==false,"反转前需重新自检");
                PumpUntil(()=>Box("Smooth").IsEnabled); Box("Smooth").IsChecked=true;
                Click("Go");PumpUntil(()=>B("Go").IsEnabled);
                Click("Go");
                Assert(T("RValue").Text=="9 %" && B("Export").IsEnabled, "完成双向演练及报告");
                SaveView("summary");
                Assert(HasPair,"双向采样可用");
                using(var buffer=new MemoryStream()){
                    WritePair(buffer);
                    buffer.Position=0;
                    using(var zip=new ZipArchive(buffer,ZipArchiveMode.Read)){
                        foreach(int d in new[]{1,-1})
                            using(var reader=new StreamReader(zip.GetEntry(d>0?"forward.csv":"reverse.csv").Open())){
                                var record=Recording.Read(reader,-1);
                                Assert(record.IsDemo && record.Result.Direction==d && record.Result.Minimum==(d>0?8:9),"双向压缩包回读 "+d);
                            }
                        using(var reader=new StreamReader(zip.GetEntry("report.txt").Open()))
                            Assert(reader.ReadToEnd().Contains("模拟数据"),"压缩包报告");
                    }
                }
                string report=BuildReport();
                Assert(report.Contains("正转起始 10%") && report.Contains("反转起始 10%") &&
                    forward.Trials[0].Duty==10 && reverse.Trials[0].Duty==10,
                    "正反转起始值都按平均电压整数上限限制");
                Assert(report.Contains("正转最低已观察到起转的占空比    8%") && report.Contains("反转最低已观察到起转的占空比    9%") && report.Contains("模拟数据"),"双方向报告标记为演练数据");
                File.WriteAllText("tests/report.txt",report,Utf8);
                Directory.CreateDirectory("samples");
                foreach(int direction in new[]{1,-1}) {
                    string csv=Simulation.Example(direction,-1);
                    File.WriteAllText("samples/"+(direction==1?"forward":"reverse")+".csv", csv,Utf8);
                }
                var reloaded=Recording.Read(new StringReader(SampleText()),-1);
                Assert(reloaded.IsDemo && reloaded.Result.Direction==-1 && reloaded.Result.Minimum==9,"导出 CSV 再分析保留方向、读数及演练标记");
                var offline=new Station(new Window());
                offline.Reset(Mode.File);
                offline.Input("Rating").Text="1.2";offline.Input("Supply").Text="12";
                offline.LoadRecord(Recording.Read(new StringReader(Simulation.Example(1,-1)),-1),"forward.csv");
                offline.LoadRecord(reloaded,"reverse.csv");
                offline.Root.Width=1170;offline.Root.Height=784;
                offline.window.Content=new Viewbox{Child=offline.Root};
                offline.SaveView("imported",980,660);
                Assert(offline.T("FValue").Text=="8 %" && offline.T("RValue").Text=="9 %","两份记录能分别分析并显示");
                Assert(offline.BuildReport().Contains("超平均上限") && offline.forward.Trials[0].Duty==12,
                    "导入超限档只标记，保留历史记录");
                var broken=new Station(new Window());
                broken.C<ComboBox>("Scenario").SelectedIndex=1;
                broken.Click("Go");broken.PumpUntil(()=>broken.B("Go").IsEnabled);
                Assert(!broken.Box("Smooth").IsEnabled && broken.T("Title").Text.Contains("中止"),"断线后机械确认失效");
                var cancelled=new Station(new Window());
                cancelled.Click("Go");cancelled.Click("Stop");
                Assert(!cancelled.Box("Smooth").IsEnabled && cancelled.B("Go").Content.ToString()=="重新检查","停止后未自动重试");
                return 0;
            } catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
