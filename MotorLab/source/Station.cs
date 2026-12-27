using Line=System.Windows.Shapes.Line;
using Ellipse=System.Windows.Shapes.Ellipse;
using System;
using System.Linq;
using System.IO;
using System.IO.Ports;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Markup;
using Microsoft.Win32;

namespace MotorLab {
    enum Mode {Demo, SpeedView, Live, File}
    enum Phase {Ready, Hand, Review, Scan, Paused, Done, Fault}

    sealed partial class Station {
        public readonly Grid Root;
        readonly Window window;
        readonly Scope scope=new Scope();
        readonly DispatcherTimer timer=new DispatcherTimer();
        long latest;
        static bool Expired(long tick) {
            return tick==0 || (Stopwatch.GetTimestamp()-tick)>Stopwatch.Frequency*0.22;
        }
        Mode mode;
        Phase phase;
        AngleLink link;
        const string ProbeLabel="ST-Link/V2  ·  SWD";
        bool ViaProbe {get{return IsLive && (string)C<ComboBox>("Port").SelectedItem==ProbeLabel;}}
        HandCheck hand;
        Simulation simulation;
        Sweep forward,reverse;
        bool? demoFile;
        int handFrame,dir,scene;
        bool updating;
        decimal first,second,step;
        PwmEstimate estimate;
        bool inputError;
        int Sign {get{return C<ComboBox>("Sign").SelectedIndex==0?-1:1;}}
        bool IsDemo {get{return mode==Mode.Demo;}}
        bool IsLive {get{return mode==Mode.Live;}}
        bool CanEdit {get{return phase==Phase.Ready && forward==null && reverse==null;}}
        bool Busy {get{return link!=null || timer.IsEnabled;}}
        T C<T>(string key) where T:FrameworkElement {return (T)Root.FindName(key);}
        TextBlock T(string name){return C<TextBlock>(name);}
        TextBox Input(string name){return C<TextBox>(name);}
        Button B(string name){return C<Button>(name);}
        CheckBox Box(string name){return C<CheckBox>(name);}
        void Show(string key,bool value){C<FrameworkElement>(key).Visibility=value?Visibility.Visible:Visibility.Collapsed;}
        static Brush Ink(string hex){return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+hex));}
        static string Number(decimal d){return d.ToString("0.##",CultureInfo.InvariantCulture);}
        static string Dir(int d){return d>0?"正转":"反转";}
        string Source {get{return IsDemo?"模拟演练":IsLive?(ViaProbe?"SWD 自检":"串口自检"):demoFile==true?"示例文件":"记录分析";}}
        static readonly UTF8Encoding Utf8=new UTF8Encoding(true);
        List<Sample> forwardSamples, reverseSamples;
        readonly List<string> notes=new List<string>();

        readonly SpeedMonitor speedPage;
        public Station(Window owner) {
            window=owner;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Panel.xaml"))
                Root=(Grid)XamlReader.Load(stream);
            C<Grid>("Scope").Children.Add(scope);
            timer.Interval=TimeSpan.FromMilliseconds(40);
            timer.Tick+=delegate {Tick();};
            foreach(Mode item in Enum.GetValues(typeof(Mode))) {
                var target=item;
                B(item.ToString()).Click+=delegate {if(target!=mode && AllowReset()) Reset(target);};
            }
            B("Reset").Click+=delegate{if(AllowReset())Reset(mode);};
            speedPage=new SpeedMonitor(window,Root);
            B("Refresh").Click+=delegate{Ports();};
            B("Go").Click+=delegate{Run(Next);};
            B("Stop").Click+=delegate{Cancel();};
            B("Help").Click+=delegate{Help();};
            B("Export").Click+=delegate{Run(Report);};
            B("Raw").Click+=delegate{Run(Raw);};
            B("Example").Click+=delegate{Run(Example);};
            foreach(string key in new[]{"Rating","Supply","First","Second"})
                Input(key).TextChanged+=delegate{Voltage();};
            C<ComboBox>("Protocol").SelectionChanged+=delegate{if(!updating) {Box("Isolated").IsChecked=false;Hint();}};
            C<ComboBox>("Port").SelectionChanged+=delegate{if(!updating)DeviceChanged();};
            foreach(string key in new[]{"Baud","Sign"})
                C<ComboBox>(key).SelectionChanged+=delegate{if(!updating)Box("Isolated").IsChecked=false;};
            Input("Address").TextChanged+=delegate{Box("Isolated").IsChecked=false;};
            Box("Smooth").Checked+=delegate{if(!updating) Refresh();};
            Box("Smooth").Unchecked+=delegate{if(!updating) Refresh();};
            Reset(Mode.Demo);
        }
        void Run(Action action) {
            try {action();}
            catch(Exception ex) {
                if(Busy) Abort(ex.Message);
                else {
                    inputError=CanEdit;
                    Log("操作未完成",ex.Message,true);
                    T("Prompt").Text=ex.Message;
                    T("Prompt").ToolTip=ex.Message;
                    T("Prompt").Foreground=Ink("B43838");
                }
            }
        }
        void Hint() {
            T("ModeHint").Text=IsDemo?"本地演练不连接设备。所有电压、PWM 和运动轨迹均为示例，不能作为上电参数。":
                ViaProbe?"先断开电机动力，保留逻辑供电。旧固件可能自动试转。只读热连接，不复位、不烧录。":
                IsLive?(C<ComboBox>("Protocol").SelectedIndex==0?
                "只接收 03 角度应答。确认电平匹配，适配器 TX 悬空。原主控可能上电自转，务必断开动力。":
                "只读查询 D5 / D6。编码器须独占直连，断开其他主机 TX，核对电平与地址。动力保持断开。"):
                "仅分析低速记录。不能区分堵转、编码器异常和未起转。导入示例时会单独标记。";
        }
        decimal Value(string key) {
            decimal v;
            string raw=Input(key).Text.Trim();
            if(raw.Length>8 || (raw.Contains(".") && raw.Length-raw.IndexOf('.')>3) ||
               !decimal.TryParse(raw,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out v) || v<=0)return 0;
            return v;
        }
        void Voltage(){
            if(updating)return;
            decimal a=Value("Rating"),b=Value("Supply");
            estimate=a>0 && b>0?new PwmEstimate(a,b):null;
            T("Theoretical").Text=estimate==null?"—":estimate.RatioText;
            T("WholeLimit").Text=estimate==null?"—":Number(estimate.WholePercent)+"%";
            T("MeanAtLimit").Text=estimate==null?"—":estimate.Volts(estimate.WholePercent);
            bool limited=IsDemo && estimate!=null && (Value("First")>estimate.WholePercent || Value("Second")>estimate.WholePercent);
            T("VoltageNote").Text=estimate==null?"请填正电压，最多两位小数。":
                estimate.WholePercent==0?"当前没有可用的非零整数档。":
                (limited?"模拟将限至 "+Number(estimate.WholePercent)+"%。":"仅估算，不下发。")+
                (b>a?"脉冲可接近 "+Number(b)+" V。":"未校验电流。");
            T("VoltageNote").Foreground=Ink(estimate!=null && (b>a || limited)?"92600C":"526B89");
            if(inputError && CanEdit){inputError=false;Refresh();}
            UpdateFirmwareLimit();
        }
        void UpdateFirmwareLimit(){
            if(!ViaProbe)return;
            string state=latest==0?"匹配后适用":"已匹配";
            T("FirmwareName").Text="PID-research 固件上限 "+ProbeData.CompiledPwmLimit+"% · "+state;
            if(estimate==null){
                T("FirmwareLimit").Text="只读角度，无需设置串口。";return;
            }
            decimal lower=Math.Min(estimate.WholePercent,ProbeData.CompiledPwmLimit);
            T("FirmwareLimit").Text="取较低值估算  "+Number(lower)+"%  ·  "+estimate.Volts(lower);
        }
        void DeviceChanged(){
            Box("Isolated").IsChecked=false;
            Box("Isolated").Content=ViaProbe?"已物理断开电机动力，保留逻辑供电":"已断开电机动力，核对串口接线";
            Show("ComPanel",!ViaProbe);Show("ProbePanel",ViaProbe);
            Hint();Refresh();UpdateFirmwareLimit();
        }
        void Ports(){
            var port=C<ComboBox>("Port");
            string old=port.SelectedItem as string;
            bool previousUpdate=updating;
            updating=true;
            port.Items.Clear();
            int probes=0;
            try {probes=Probe.Count();}
            catch(Exception ex){Log("探针检测",ex.Message,true);}
            if(probes>0)port.Items.Add(ProbeLabel);
            try {foreach(string name in SerialPort.GetPortNames().OrderBy(x=>x)) port.Items.Add(name);}
            catch(Exception ex){Log("串口",ex.Message,true);}
            port.Items.Insert(0,port.Items.Count==0?"未发现串口或探针":"请选择设备");
            port.SelectedIndex=old!=null && port.Items.IndexOf(old)>0?port.Items.IndexOf(old):probes>0?1:0;
            updating=previousUpdate;
            DeviceChanged();
            if(probes>0)Log("USB 识别",probes==1?"已发现 ST-Link/V2。选择 SWD 即可读取主控，无需虚拟串口。":"检测到多个探针，请只保留目标探针。",probes>1);
        }
        void Validate(){
            if(estimate==null)
                throw new InvalidDataException("请先填写电机平均电压上限和驱动输入电压，均为正数，最多两位小数。");
            if(IsDemo) {
                first=Value("First"); second=Value("Second");
                if(first==0 || second==0 || first>100 || second>100)
                    throw new InvalidDataException("起始 PWM 需大于 0 且不超过 100%，最多两位小数。");
                if(estimate.WholePercent==0)
                    throw new InvalidDataException("平均电压上限不足以使用 1% 占空比，已阻止演练。");
                if(first>estimate.WholePercent || second>estimate.WholePercent){
                    first=Math.Min(first,estimate.WholePercent);
                    second=Math.Min(second,estimate.WholePercent);
                    Log("模拟限幅","按整数上限限制起始 PWM，正转 "+Number(first)+"%，反转 "+Number(second)+"%。");
                }
                step=new[]{0.5m,1m,2m}[C<ComboBox>("Step").SelectedIndex];
                scene=C<ComboBox>("Scenario").SelectedIndex;
            }
        }

        bool AllowReset(){
            if(mode==Mode.SpeedView)return true;
            if(Busy)return false;
            return CanEdit || MessageBox.Show(window,"本次检查和记录将清空。需要保留时请先导出。","清空当前记录？",
                MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;
        }
        public void Disconnect(){
            if(speedPage!=null)speedPage.StopReading();
            timer.Stop();
            var current=link;
            link=null;
            if(current!=null) current.Stop();
            latest=0;
        }
        void Reset(Mode target){
            updating=true;
            Disconnect();
            Show("SpeedPanel",target==Mode.SpeedView);
            Show("MainPanel",target!=Mode.SpeedView);
            mode=target; phase=Phase.Ready; dir=1;inputError=false;
            if(mode==Mode.SpeedView){
                updating=false;
                Refresh();
                return;
            }
            hand=null; simulation=null; forwardSamples=reverseSamples=null;forward=reverse=null; demoFile=null;
            Box("Smooth").IsChecked=Box("Isolated").IsChecked=false;
            Input("Rating").Text=IsDemo?"12":"";
            Input("Supply").Text=IsDemo?"9":"";
            Input("First").Text="12"; Input("Second").Text="12";
            C<ComboBox>("Scenario").SelectedIndex=0;
            C<ComboBox>("Step").SelectedIndex=1;
            C<ComboBox>("Sign").SelectedIndex=0;
            C<ComboBox>("Protocol").SelectedIndex=0;
            Show("SimSettings",IsDemo); Show("PortSettings",IsLive);
            Show("Isolated",IsLive); Show("FileSettings",mode==Mode.File);
            Show("HandArea",mode!=Mode.File);
            T("HandTitle").Text=IsDemo?"手动转轮检查 · 模拟":"手动转轮检查";
            Box("Smooth").Content=IsDemo?"模拟确认双向转动顺畅，无卡滞":"已手转确认双向顺畅，无卡滞";
            T("DutyLabel").Text=IsDemo?"模拟 PWM":IsLive?"有效帧数":"记录 PWM";
            T("FTitle").Text=IsLive?"正向手转":"正转 · 最低已起转 PWM";
            T("RTitle").Text=IsLive?"反向手转":"反转 · 最低已起转 PWM";
            T("ResultHeading").Text=IsLive?"自检记录":"测量记录";
            notes.Clear(); C<StackPanel>("Events").Children.Clear();
            if(IsLive) Ports();
            NewScope();
            if(IsDemo) {
                var preview=new Motion(Sign);
                preview.Add(0,101000);preview.Add(80,101000);
                for(int i=0;i<=80;i++)scope.Points.Add(new Sample(i*40,101000,0,0));
                Display(preview,0);
            }
            updating=false;
            Voltage();Hint();
            Log("就绪",IsDemo?"本地模拟已就绪。先演练手转，再分别测量正反转。":
                IsLive?"只采集编码器角度。请确认电机动力已物理断开。":"导入单方向低速 CSV，分别保留正转与反转结果。");
            Refresh();
        }
        void NewScope(){
            scope.Points=new List<Sample>();
            scope.Reading=null;
            scope.Full=mode==Mode.File;
            scope.InvalidateVisual();
            T("Count").Text=T("Speed").Text=T("Duty").Text="—";
        }
        void Display(Motion m,decimal pwm){
            scope.Reading=m;
            scope.InvalidateVisual();
            T("Count").Text=m.Count.ToString();
            T("Speed").Text=m.Frames>1?m.Rpm.ToString("0.0"):"—";
            T("Duty").Text=IsLive?m.Frames.ToString():Number(pwm)+" %";
        }
        void Capture(Motion m,decimal pwm){
            scope.Points.Add(new Sample(m.Ms,m.Count,pwm,m.Degrees));
            Display(m,pwm);
        }

        void Log(string stage,string info,bool warn=false){
            string stamp=DateTime.Now.ToString("HH:mm:ss");
            notes.Add(stamp+"  "+stage+"  "+info);
            var row=new DockPanel{Margin=new Thickness(0,5,4,5)};
            row.Children.Add(new TextBlock{Text=stamp,FontSize=13,Width=82,Foreground=Ink("71859C"),FontFamily=new FontFamily("Segoe UI")});
            row.Children.Add(new TextBlock{Text=stage,Width=104,FontSize=13,FontWeight=FontWeights.DemiBold,Foreground=Ink(warn?"B24132":"305B9F")});
            row.Children.Add(new TextBlock{Text=info,TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=Ink(warn?"B24132":"405770")});
            var rows=C<StackPanel>("Events").Children;
            rows.Insert(0,row);
            if(rows.Count>200) rows.RemoveAt(rows.Count-1);
            C<ScrollViewer>("Scroll").ScrollToTop();
        }
        void Steps(int current){
            string[] labels=IsDemo?new[]{"手转自检","正转测量","反转测量","结果汇总"}:
                IsLive?new[]{"接收角度","双向手转","确认顺畅","自检记录"}:
                new[]{"填写参数","导入记录","识别起转","结果汇总"};
            var cells=C<System.Windows.Controls.Primitives.UniformGrid>("Steps").Children;
            cells.Clear();
            for(int i=0;i<4;i++){
                var row=new DockPanel{LastChildFill=true,VerticalAlignment=VerticalAlignment.Center};
                var disc=new Border{Height=23,Width=23,CornerRadius=new CornerRadius(12),
                    Background=Ink(i==current?"2260ED":i<current?"DEFAF2":"EDF1F7")};
                disc.Child=new TextBlock{Text=i<current?"✓":(i+1).ToString(),FontFamily=new FontFamily("Segoe UI"),
                    Foreground=Ink(i==current?"FFFFFF":i<current?"087564":"607893"),FontSize=13,
                    FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                row.Children.Add(disc);
                row.Children.Add(new TextBlock{Text=labels[i],Margin=new Thickness(7,0,7,0),
                    VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.DemiBold,FontSize=13,
                    Foreground=Ink(i==current?"1A55DD":i<current?"057660":"74879E")});
                row.Children.Add(new Border{Height=1,Background=i<3?Ink("D7E1EF"):Brushes.Transparent,Margin=new Thickness(3,0,10,0)});
                cells.Add(row);
            }
        }
        void Summary(string prefix,Sweep scan,bool passed){
            T(prefix+"Value").Text= IsLive?(passed?"✓":"—"):
                scan==null || !scan.Minimum.HasValue?"—":Number(scan.Minimum.Value)+" %";
            T(prefix+"Note").Text=IsLive?(passed?"已观察到连续位移":"需同向转动编码器至少 30°"):
                scan==null?"等待数据":scan.Unconfirmed.HasValue?
                Number(scan.Unconfirmed.Value)+"% 未确认起转 · 需复核":
                scan.Trials.Count+" 档已验证 · 边界未定";
        }
        void Message(int position,string title,string prompt,string button,bool enabled=true){
            Steps(position);
            T("Title").Text=title;
            T("Title").Foreground=Ink(phase==Phase.Fault?"B93636":phase==Phase.Paused?"9B5B0B":"152E50");
            T("Prompt").Text=prompt; T("Prompt").ToolTip=prompt;
            T("Prompt").Foreground=Ink("556B85");
            B("Go").Content=button; B("Go").IsEnabled=enabled;
        }
        string fault="";
        void Refresh(){
            UpdateFirmwareLimit();
            foreach(Mode id in Enum.GetValues(typeof(Mode))) {
                var b=B(id.ToString());
                b.IsEnabled=!Busy || mode==id;
                b.Background=mode==id?Brushes.White:Brushes.Transparent;
                b.Foreground=Ink(mode==id?"1858DC":"52677F");
            }
            if(mode==Mode.SpeedView){
                T("Status").Text="实时测速    /    ST-Link · SWD 只读";
                return;
            }
            bool plus=hand!=null && hand.Forward, minus=hand!=null && hand.Reverse;
            T("Plus").Text=plus?"●  正转已识别":"○  正转待检测";
            T("Minus").Text=minus?"●  反转已识别":"○  反转待检测";
            T("Plus").Foreground=Ink(plus?"087D6F":"637991");
            T("Minus").Foreground=Ink(minus?"087D6F":"637991");
            Box("Smooth").IsEnabled=phase==Phase.Review && plus && minus;
            Summary("F",forward,plus); Summary("R",reverse,minus);

            B("Stop").IsEnabled=Busy || phase==Phase.Review || phase==Phase.Paused;
            B("Reset").IsEnabled=!Busy;
            B("Export").IsEnabled=!Busy && !CanEdit;
            B("Raw").Content=HasPair?"导出双向采样":"导出采样";
            B("Raw").IsEnabled=!Busy && !CanEdit && scope.Points.Count>0;
            C<StackPanel>("Form").IsEnabled=CanEdit;
            T("ModeBadge").Text=IsLive?(link!=null?(latest==0?"正在连接":ViaProbe?"SWD 采集中":"串口采集中"):
                phase==Phase.Ready?(ViaProbe?"已发现探针":"设备未连接"):"采集已关闭"):Source;
            T("Status").Text=IsDemo?"本地模拟   ·   不访问串口   ·   数据仅供演练":
                IsLive?"JY-ME01    /    18 位角度   ·   仅用于慢速手转   ·   不具备电流与堵转检测":"离线分析   ·   仅反映导入记录   ·   不生成控制参数";
            if(phase==Phase.Fault) {
                Message(0,"已中止，检查后重新开始",fault,"重新检查");return;
            }
            if(mode==Mode.File) {
                bool any=forward!=null||reverse!=null;
                Message(any?3:0,any?"记录分析完成":"分析历史起转记录",any?
                    "两方向独立分析。未起转档仅作提示，不能据此确认死区。":"先填写当次测试电压，再导入带时间、角度与有符号 PWM 的 CSV。","导入 CSV");
                return;
            }
            switch(phase) {
                case Phase.Ready:
                    if(IsDemo) Message(0,"先检查正反转是否顺畅","模拟慢转车轮，观察两个方向的角度变化，再确认机械状态。","模拟手转");
                    else if(ViaProbe) Message(0,"已识别 ST-Link/V2","确认已物理断开电机动力，保留主控和编码器供电。","连接 ST-Link");
                    else Message(0,"断开电机动力后再连接","核对串口与接线，只给检测所需的逻辑电路供电。","连接编码器");
                    break;
                case Phase.Hand:
                    if(ViaProbe && latest==0){
                        Message(0,"正在校验主控固件","只读热连接，等收到有效角度帧再转动车轮。","连接中…",false);break;
                    }
                    Message(IsLive?1:0,"等待双向角度变化",IsLive?
                        (plus?"正转已识别。现在慢慢向后转动，让编码器反向转过 30°。":"先向前慢转车轮，让编码器连续转过 30°。看到正转已识别后再反转。"):
                        "正在模拟手动转轮，检查两个方向的连续位移。","检测中…",false);break;
                case Phase.Review:
                    Message(IsLive?2:0,"双向位移已识别",IsDemo?"勾选左侧手转确认后，从静止开始逐档降低模拟 PWM。":
                        "手感顺畅才可勾选左侧确认。有卡滞请点停止，保持动力断开。",IsDemo?"开始"+Dir(dir):"完成自检",Box("Smooth").IsChecked==true);
                    break;
                case Phase.Scan:
                    Message(dir>0?1:2,Dir(dir)+"测量中","每档从静止起转。无反馈、反馈停滞或方向异常时将退出本轮。","演练中…",false);break;
                case Phase.Paused:
                    Message(dir>0?1:2,Dir(dir)+"未确认起转，已暂停",dir>0?
                        "原因可能是死区、卡滞或反馈故障。请先重新演练手转检查，再单独开始反转。":
                        "保留最后能起转的一档。未响应档无法判定为死区。",""+(dir>0?"重新模拟手转":"查看汇总"));break;
                case Phase.Done:
                    Message(3,IsLive?"双向手转检查完成":"演练已结束",IsLive?
                        "已结束采集。自检只反映这次手转，无法证明上电安全。":"可导出本次记录。数值仅代表模拟起转表现，不能直接用于实车。","导出报告");break;
            }
        }

        void Next(){
            if(phase==Phase.Fault){
                if(!AllowReset())return;
                // 复查时保留当前配置，断电、转动和机械确认必须重新完成。
                phase=Phase.Ready;dir=1;hand=null;simulation=null;
                forwardSamples=reverseSamples=null;forward=reverse=null;demoFile=null;
                notes.Clear();C<StackPanel>("Events").Children.Clear();
                NewScope();Log("复查","保留本次配置。请检查故障原因并重新自检。");Refresh();
                return;
            }
            if(phase==Phase.Done) {Report();return;}
            if(phase==Phase.Ready) {
                Validate();
                if(mode==Mode.File) {Import();return;}
                if(IsLive) StartPort(); else StartHand();
                return;
            }
            if(phase==Phase.Paused) {
                if(dir<0) phase=Phase.Done;
                else {dir=-1; StartHand();}
                Refresh();return;
            }
            if(phase!=Phase.Review || hand==null || !hand.Both || Box("Smooth").IsChecked!=true)return;
            if(IsLive){
                if(link==null || Expired(latest)) {
                    Abort("应答已过期，请重做检查");return;
                }
                Disconnect();
                Log("手转完成","双向角度变化已记录，用户确认机械顺畅。已停止采集。");
                phase=Phase.Done;
            } else {
                Log("模拟确认",Dir(dir)+"前已模拟确认手转顺畅。");
                phase=Phase.Scan;
                simulation=new Simulation(dir,Sign,dir>0?first:second,step,scene);
                NewScope(); timer.Start();
            }
            Refresh();
        }

        void StartHand(){
            phase=Phase.Hand;
            hand=new HandCheck(Sign);
            handFrame=0;
            Box("Smooth").IsChecked=false;
            NewScope();
            if(IsDemo)timer.Start();
            Log("手转检查",IsDemo?"生成双向手转样本。":ViaProbe?"等待连接与固件校验。":"先向前慢转，待识别后再向后慢转。");
            Refresh();
        }
        void StartPort(){
            var ports=C<ComboBox>("Port");
            byte address;
            if(ports.SelectedIndex<=0)throw new InvalidDataException("请选择 USB 串口或 ST-Link/V2，插入后可点刷新。");
            if(Box("Isolated").IsChecked!=true)throw new InvalidDataException("须物理断开电机动力，核对接线并勾选确认。");
            if(ViaProbe){
                BeginCapture(new ProbeLink(),"ST-Link/V2 · SWD 只读");
                return;
            }
            if(!byte.TryParse(Input("Address").Text,out address)||address==255)throw new InvalidDataException("地址应在 0 到 254 之间。");
            bool passive=C<ComboBox>("Protocol").SelectedIndex==0;
            string name=(string)ports.SelectedItem;
            int baud=C<ComboBox>("Baud").SelectedIndex==0?9600:115200;
            BeginCapture(new SensorLink(name,baud,address,passive),name+" · "+baud+" · 地址 "+address+(passive?" · 只接收":" · 只读 03"));
        }
        void BeginCapture(AngleLink sensor,string description){
            sensor.Frame=(ms,count)=>{
                long timestamp=Stopwatch.GetTimestamp();
                Root.Dispatcher.BeginInvoke(new Action(()=>{
                    if(link!=sensor)return;
                    if(Expired(timestamp)){Abort("采样积压，数据已过期。");return;}
                    bool firstFrame=latest==0;
                    latest=timestamp;
                    if(firstFrame){
                        if(ViaProbe)Log("校验通过","PID-research 固件匹配，已收到编码器角度帧。");
                        Refresh();
                    }
                    Run(()=>HandSample(ms,count));
                }));
            };
            sensor.Failure=error=>Root.Dispatcher.BeginInvoke(new Action(()=>{if(link==sensor)Abort(error);}));
            link=sensor;
            StartHand();
            Log("连接方式",description);
            sensor.Start();
        }
        void HandSample(long ms,int count) {
            bool plus=hand.Forward,minus=hand.Reverse;
            hand.Add(ms,count);
            if(hand.OrderMismatch)throw new InvalidDataException("首先检测到反转，请核对手转顺序和正转计数方向。");
            if(hand.Track.Frames>60000)throw new InvalidDataException("采集已达 60000 帧，结束本次检查");
            Capture(hand.Track,0);
            if(plus!=hand.Forward || minus!=hand.Reverse){
                Log("手转检查",(plus!=hand.Forward?"正向":"反向")+"连续位移达到 30°。");
                if(hand.Both && IsLive)phase=Phase.Review;
                Refresh();
            }
            B("Go").IsEnabled=phase==Phase.Review && Box("Smooth").IsChecked==true;
        }
        void Tick(){
            try {
                if(phase==Phase.Hand){
                    int k=handFrame++;
                    if(k==23 && scene==1)throw new InvalidDataException("模拟串口超时，未完成双向检查。");
                    int offset=k<8?0:k<30?k-8:k<39?22:k<61?61-k:0;
                    HandSample(k*40,101000+Sign*offset*2600);
                    if(k>=67){
                        timer.Stop();
                        if(!hand.Both)throw new InvalidDataException("双向手转未通过");
                        phase=Phase.Review; Refresh();
                    }
                    return;
                }
                if(phase!=Phase.Scan)return;
                var scan=simulation.Scan;
                int previous=scan.Trials.Count;
                bool more=simulation.Tick();
                Capture(scan.Track,simulation.Pwm);
                if(scan.Trials.Count!=previous) {
                    if(dir>0)forward=scan;else reverse=scan;
                    TrialLog(scan.Trials.Last());
                    Refresh();
                }
                if(!more) {
                    timer.Stop();
                    if(!scan.Minimum.HasValue){Abort("首档未确认起转。请检查反馈和机械状态，禁止自动重试。");return;}
                    if(dir>0)forwardSamples=scope.Points;else reverseSamples=scope.Points;
                    phase=Phase.Paused;Refresh();
                }
            }catch(Exception ex){Abort(ex.Message);}
        }
        void TrialLog(Trial r){
            bool over=estimate.Mean(r.Duty)>estimate.LimitVolts;
            Log(Dir(r.Direction)+"  "+Number(r.Duty)+"%",r.Reason+"   ·   估算 "+estimate.Volts(r.Duty)+
                (over?"（超平均上限）":"")+"   ·   "+r.Degrees.ToString("0.0")+"°   ·   "+r.Ms+" ms",!r.Started||over);
        }
        public void Cancel(){
            if(mode==Mode.SpeedView){speedPage.StopReading();return;}
            if(B("Stop").IsEnabled)Abort(IsLive?"用户已停止采集。":"用户停止演练，未自动重试。");
        }
        void Abort(string reason){
            Disconnect();
            phase=Phase.Fault;
            hand=null;
            Box("Smooth").IsChecked=false;
            Box("Isolated").IsChecked=false;
            T("Speed").Text=T("Duty").Text="—";
            fault=reason;
            Log("中止",reason,true);
            Refresh();
        }
    }

    internal sealed class SpeedMonitor {
        sealed class Calibration {
            public int pinion=30,wheel=68;
            public double mm;
            // The board already reports wheel RPM for a 30:68 gear pair.
            public double Factor {get{return 68.0*pinion/(30.0*wheel);}}
        }
        readonly Calibration cal=new Calibration();
        readonly Queue<string> events=new Queue<string>();
        long nextReport;
        void Note(string kind,string detail){
            string entry=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")+"  ["+kind+"]  "+detail;
            events.Enqueue(entry);
            bool trim=events.Count>2000;
            if(trim)events.Dequeue();
            var box=Get<TextBox>("EventText");
            bool follow=box.Visibility!=Visibility.Visible || box.VerticalOffset>=box.ExtentHeight-box.ViewportHeight-2;
            if(trim)box.Text=String.Join(Environment.NewLine,events)+Environment.NewLine;
            else box.AppendText(entry+Environment.NewLine);
            if(follow && box.Visibility==Visibility.Visible)box.ScrollToEnd();
            T("Recent").Text=detail;T("Recent").ToolTip=entry;
            T("Recent").Foreground=kind=="异常"?Brushes.Firebrick:Blue;
            B("SaveEvents").IsEnabled=B("ClearEvents").IsEnabled=true;
        }
        void SetupEvents(){
            var box=Get<TextBox>("EventText");
            B("Events").ToolTip="本次运行最近 2000 条，退出前可导出 TXT";
            B("Events").Click+=delegate{
                bool show=box.Visibility!=Visibility.Visible;
                box.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                B("Events").Content=show?"▾  运行日志":"▸  运行日志";
                if(show)box.Dispatcher.BeginInvoke(new Action(box.ScrollToEnd));
            };
            B("ClearEvents").Click+=delegate{
                if(MessageBox.Show(owner,"清空运行日志？采样记录将保留。","运行日志",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                events.Clear();box.Clear();T("Recent").Text="暂无日志";T("Recent").ToolTip=null;
                B("SaveEvents").IsEnabled=B("ClearEvents").IsEnabled=false;
            };
            B("SaveEvents").Click+=delegate{
                var d=new SaveFileDialog{Filter="文本日志|*.txt",FileName="MotorLab-log-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"};
                if(d.ShowDialog(owner)!=true)return;
                try{File.WriteAllLines(d.FileName,events.ToArray(),Encoding.UTF8);Note("导出","运行日志已保存");}
                catch(Exception ex){Note("异常","日志保存失败："+ex.Message);}
            };
        }
        void Configure(){
            int a,b;double c=0;
            string s=Get<TextBox>("Circ").Text.Trim();
            var hint=T("Gear");
            hint.Foreground=Brushes.Firebrick;
            if(!Int32.TryParse(Get<TextBox>("Pinion").Text,out a)||!Int32.TryParse(Get<TextBox>("Wheel").Text,out b)||a<1||a>255||b<1||b>255){
                hint.Text="齿数需为 1–255 的整数，沿用上次参数。";return;
            }
            if(s!="" && (!Double.TryParse(s,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out c)||!(c>0))){
                hint.Text="周长须为正数，沿用上次参数。";return;
            }
            cal.pinion=a;cal.wheel=b;cal.mm=c;
            Note("换算","编码器 "+a+" 齿，车轮 "+b+" 齿，轮周长 "+(c>0?c+" mm":"未设置"));
            hint.Foreground=Blue;
            hint.Text="传动比  "+((double)b/a).ToString("0.###")+" : 1"+(c==0?"\n填入周长显示车速":"");
            if(rows.Count>0)RefreshSpeed(link!=null && !waiting);
            table.Items.Refresh();Draw();
        }
        void RefreshSpeed(bool current){
            var r=rows[rows.Count-1];
            if(current){
                T("Speed").Text=r.Speed+" RPM";
                T("Stats").Text=!r.valid?"测速无效":cal.mm==0?"待填写车轮周长":r.Mps+" m/s · "+r.Kph+" km/h";
            }
            double f=cal.Factor;
            if(validCount>0)T("Summary").Text=String.Format("最小值    {0:0.##} RPM\n平均值    {1:0.##} RPM\n最大值    {2:0.##} RPM",lo*f,sum*f/validCount,hi*f);
        }
        class Row {
            public Calibration cal;
            public double WheelRpm {get{return rpm*cal.Factor;}}
            public double Velocity {get{return WheelRpm*cal.mm/60000.0;}}
            public string Mps {get{return valid && cal.mm>0?Velocity.ToString("F3"):"—";}}
            public string Kph {get{return valid && cal.mm>0?(Velocity*3.6).ToString("F2"):"—";}}
            public long ms; public int rpm,pwm; public bool valid;
            public long Millis {get{return ms;}}
            public string Speed {get{return valid?WheelRpm.ToString("0.##"):"—";}}
            public int Duty {get{return pwm;}}
            public string State {get{return valid?"有效":"无效";}}
        }
        readonly System.Collections.ObjectModel.ObservableCollection<Row> rows=new System.Collections.ObjectModel.ObservableCollection<Row>();
        readonly Grid root;
        T Get<T>(string key) where T:FrameworkElement{return (T)root.FindName("Meter_"+key);}
        Button B(string key){return Get<Button>(key);}
        TextBlock T(string key){return Get<TextBlock>(key);}
        readonly Canvas chart;
        readonly DataGrid table;
        readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
        ProbeLink link;
        int validCount,lo,hi,visible,span=30000;
        long sum,origin;
        bool paused,records,waiting;
        double cursor=-1;
        static readonly Brush Blue=BrushOf("#235CE2"),Orange=BrushOf("#E59918"),GridLine=BrushOf("#E8EDF4");
        static Brush BrushOf(string color){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(color);b.Freeze();return b;}
        readonly Window owner;
        public SpeedMonitor(Window owner,Grid root){
            this.owner=owner;
            this.root=root;
            chart=Get<Canvas>("Chart");table=Get<DataGrid>("Table");table.ItemsSource=rows;

            B("Connect").Click+=Toggle;B("Action").Click+=Toggle;
            B("Save").Click+=delegate{Export();};
            B("Pause").Click+=delegate{Pause(!paused);Note("显示",paused?"暂停波形，后台继续采集":"恢复实时显示");};
            B("Clear").Click+=delegate{if(Confirm()){Note("采集","清空采样记录，共 "+rows.Count+" 帧");Reset();}};
            B("Wave").Click+=delegate{Navigate(false);};B("Records").Click+=delegate{Navigate(true);};
            Get<ComboBox>("Range").SelectionChanged+=delegate{span=new[]{10000,30000,60000}[Get<ComboBox>("Range").SelectedIndex];Draw();};
            foreach(string key in new[]{"RpmOn","PwmOn","SmoothCurve"})Get<CheckBox>(key).Click+=delegate{Draw();};
            chart.MouseMove+=(s,e)=>{cursor=e.GetPosition(chart).X;UpdateCursor();};
            chart.MouseLeave+=delegate{cursor=-1;UpdateCursor();};
            chart.SizeChanged+=delegate{Draw();};
            timer.Tick+=delegate{if(!paused && visible!=rows.Count){visible=rows.Count;Draw();if(records && visible>0)table.ScrollIntoView(rows[visible-1]);}};
            
            SetupEvents();Navigate(false);Reset();
            foreach(var key in new[]{"Pinion","Wheel","Circ"})Get<TextBox>(key).TextChanged+=delegate{Configure();};
            Configure();
        }
        void Navigate(bool log){
            records=log;
            foreach(string key in new[]{"Wave","Records"}){
                bool active=(key=="Records")==log;
                B(key).Background=active?BrushOf("#EAF1FF"):Brushes.White;
                B(key).Foreground=active?Blue:BrushOf("#53647A");
                B(key).BorderBrush=Brushes.Transparent;
            }
            Get<DockPanel>("Plot").Visibility=log?Visibility.Collapsed:Visibility.Visible;
            Get<DockPanel>("Log").Visibility=log?Visibility.Visible:Visibility.Collapsed;
            Get<ComboBox>("Range").IsEnabled=!log;Draw();
        }
        bool Confirm(){return rows.Count==0 || MessageBox.Show(owner,"清空本轮采样记录？未导出的数据将丢失。","实时测速",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;}
        void Pause(bool value){
            paused=value;if(link!=null && rows.Count>0)T("Status").Text=value?"后台采集中":"采集中";B("Pause").Content=value?"继续显示":"暂停显示";
            table.ItemsSource=value?(System.Collections.IEnumerable)new List<Row>(rows):rows;
            visible=rows.Count;Draw();
        }
        void Reset(){
            nextReport=0;rows.Clear();sum=validCount=hi=lo=0;Pause(false);
            foreach(var key in new[]{"Speed","Duty","Ratio","Time"})T(key).Text="—";
            T("DutyStats").Text="等待采样";T("Count").Text="0 帧";T("Stats").Text="等待有效读数";T("Rate").Text="平均采样率 —";
            T("Summary").Text="最小值    —\n平均值    —\n最大值    —";
            B("Clear").IsEnabled=B("Save").IsEnabled=B("Pause").IsEnabled=false;
            T("Status").Text=link==null?"等待连接":"等待采样";
        }
        void Toggle(object sender,RoutedEventArgs args){
            if(link!=null){End("已断开");return;}
            if(!Confirm())return;
            Note("连接","正在连接 ST-Link 并校验固件");waiting=true;B("Connect").Content="●   正在连接";B("Action").Content="取消连接";
            T("Device").Text="正在校验板上固件…";T("Status").Text="连接中";
            B("Clear").IsEnabled=false;
            var current=new ProbeLink();link=current;
            current.Telemetry=(ms,rpm,valid,pwm)=>root.Dispatcher.BeginInvoke(new Action(delegate{
                if(link!=current)return;
                if(waiting){
                    waiting=false;Reset();timer.Start();Note("连接","固件校验通过，开始只读采集");
                    B("Connect").Content="●   已连接 · ST-Link";B("Action").Content="断开连接";
                    T("Device").Text="ST-Link/V2   ·   SWD 只读";
                }
                Add(ms,rpm,valid,pwm);
            }));
            current.Failure=message=>root.Dispatcher.BeginInvoke(new Action(delegate{if(link==current)End(message);}));
            current.Start();
        }
        void Add(long ms,int rpm,bool valid,int pwm){
            if(rows.Count==0)origin=ms;
            ms-=origin;
            rows.Add(new Row{cal=cal,ms=ms,rpm=rpm,valid=valid,pwm=pwm});
            if(valid){lo=validCount==0?rpm:Math.Min(lo,rpm);hi=Math.Max(hi,rpm);sum+=rpm;validCount++;}
            if(rows.Count==1 || rows[rows.Count-2].valid!=valid)
                Note(valid?"测速":"异常",valid?"转速读数有效":"转速读数无效，曲线留空");
            if(ms>=nextReport){
                Row r=rows[rows.Count-1];
                Note("采样",String.Format("{0:F1} s   {1} RPM   {2} m/s   {3} km/h   PWM {4}%   有效 {5}/{6}",ms/1000.0,r.Speed,r.Mps,r.Kph,pwm,validCount,rows.Count));
                nextReport=ms+5000;
            }
            RefreshSpeed(true);
            T("Duty").Text=pwm+" %";T("DutyStats").Text="主控实时输出";
            T("Ratio").Text=(100.0*validCount/rows.Count).ToString("F1")+" %";
            T("Count").Text=validCount+" / "+rows.Count+" 帧有效";
            T("Time").Text=TimeSpan.FromMilliseconds(ms).ToString(@"hh\:mm\:ss");
            if(ms>0)T("Rate").Text="平均 "+(1000.0*(rows.Count-1)/ms).ToString("F1")+" Hz";


            T("Status").Text=paused?"后台采集中":"采集中";
            B("Save").IsEnabled=B("Pause").IsEnabled=B("Clear").IsEnabled=true;
        }
        public void StopReading(){if(link!=null)End("已断开");}
        void End(string message){
            Note(message=="已断开"?"连接":"异常",message+(waiting?"":" · 有效 "+validCount+"/"+rows.Count+" 帧"));
            var old=link;link=null;timer.Stop();if(old!=null)old.Stop();
            Pause(false);B("Pause").IsEnabled=false;B("Clear").IsEnabled=rows.Count>0;
            B("Connect").Content="●   未连接 · 点击连接 ST-Link";B("Action").Content="连接并采集";
            T("Status").Text="已停止采集";T("Device").Text=message;
            T("Speed").Text=T("Duty").Text="—";T("Stats").Text=T("DutyStats").Text="已断开";
        }
        void Export(){
            var snapshot=new List<Row>(rows);
            var dialog=new SaveFileDialog{Filter="CSV 文件|*.csv",FileName="MotorLab-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv"};
            if(dialog.ShowDialog(owner)!=true)return;
            try{
                using(var file=new StreamWriter(dialog.FileName,false,Encoding.UTF8)){
                    file.WriteLine("elapsed_ms,wheel_rpm,speed_valid,pwm_percent,m_s,km_h,board_rpm,encoder_teeth,wheel_teeth,circumference_mm");
                    foreach(var r in snapshot)file.WriteLine("{0},{1},{2},{3},{4},{5},{6},{7},{8},{9}",r.ms,r.valid?r.Speed:"",r.valid?1:0,r.pwm,
                        r.valid && cal.mm>0?r.Mps:"",r.valid && cal.mm>0?r.Kph:"",r.valid?r.rpm.ToString():"",cal.pinion,cal.wheel,cal.mm>0?cal.mm.ToString():"");
                }
                T("Status").Text="已导出 "+snapshot.Count+" 帧";Note("导出",T("Status").Text);
            }catch(Exception ex){Note("异常",ex.Message);MessageBox.Show(owner,ex.Message,"导出失败");}
        }

        void Put(UIElement e,double x,double y){e.IsHitTestVisible=false;Canvas.SetLeft(e,x);Canvas.SetTop(e,y);chart.Children.Add(e);}
        void Label(string s,double x,double y,Brush b){Put(new TextBlock{Text=s,FontSize=11,Foreground=b},x,y);}
        readonly Line guide=new Line{Stroke=Brushes.SlateGray,StrokeDashArray=new DoubleCollection{3,3}};
        readonly Ellipse dot=new Ellipse{Width=9,Height=9,Stroke=Brushes.White,StrokeThickness=2,Fill=Blue};
        double scale;
        void UpdateCursor(){
            double w=chart.ActualWidth-94,h=chart.ActualHeight-48;
            guide.Visibility=dot.Visibility=Visibility.Hidden;
            var info=T("CursorInfo");
            info.Text="悬停查看采样值，转速无效时曲线留空。";
            if(cursor<46 || cursor>46+w || visible==0 || w<=0)return;
            long end=rows[visible-1].ms;
            double target=end-span*(1-(cursor-46)/w);
            int left=0,right=visible-1;
            while(left<right){
                int mid=(left+right)/2;
                if(rows[mid].ms<target)left=mid+1;else right=mid;
            }
            if(left>0 && target-rows[left-1].ms<rows[left].ms-target)left--;
            Row r=rows[left];
            if(Math.Abs(r.ms-target)>150){info.Text="此处没有采样数据";return;}
            double x=46+w*(1+(double)(r.ms-end)/span);
            guide.Visibility=Visibility.Visible;Canvas.SetLeft(guide,x);
            if(r.valid && Get<CheckBox>("RpmOn").IsChecked==true && scale>0){
                dot.Visibility=Visibility.Visible;
                Canvas.SetLeft(dot,x-4.5);Canvas.SetTop(dot,14+h*(1-DisplayRpm(left)/scale)-4.5);
            }
            info.Text=String.Format("{0:F3} s      {1} RPM    {2} m/s    {3} km/h    PWM {4}%",r.ms/1000.0,r.Speed,r.Mps,r.Kph,r.pwm);
        }
        bool smooth;
        // 五点三角加权，遇到无效读数或时间断层就截断。
        double DisplayRpm(int i){
            if(!smooth)return rows[i].WheelRpm;
            double total=3.0*rows[i].rpm,weight=3;
            for(int d=-1;d<=1;d+=2){
                for(int k=1;k<=2;k++){
                    int j=i+k*d;
                    if(j<0 || j>=visible || !rows[j].valid || Math.Abs(rows[j].ms-rows[j-d].ms)>300)break;
                    total+=(3-k)*rows[j].rpm;weight+=3-k;
                }
            }
            return total/weight*cal.Factor;
        }
        void Curve(int first,long end,double w,double h,bool rpm){
            var geometry=new StreamGeometry();
            using(var pen=geometry.Open()){
                bool drawing=false;
                Point prev=new Point();
                for(int i=first;i<visible;i++){
                    Row r=rows[i];
                    if(rpm && !r.valid){drawing=false;continue;}
                    double x=46+w*(1+(double)(r.ms-end)/span);
                    Point pt=new Point(x,14+h*(1-(rpm?DisplayRpm(i)/scale:r.pwm/100.0)));
                    if(!drawing || r.ms-rows[i-1].ms>300){
                        pen.BeginFigure(pt,false,false);
                        pen.LineTo(new Point(x+0.1,pt.Y),true,false);
                    }else if(rpm && smooth){
                        double dx=(x-prev.X)/3;
                        double dy=pt.Y-prev.Y;
                        double m0=dy,m1=dy;
                        if(i>first+1 && rows[i-2].valid && rows[i-1].ms-rows[i-2].ms<=300)
                            m0=Slope(dy,h*(DisplayRpm(i-2)-DisplayRpm(i-1))/scale*(r.ms-rows[i-1].ms)/Math.Max(1,rows[i-1].ms-rows[i-2].ms));
                        if(i+1<visible && rows[i+1].valid && rows[i+1].ms-r.ms<=300)
                            m1=Slope(dy,h*(DisplayRpm(i)-DisplayRpm(i+1))/scale*(r.ms-rows[i-1].ms)/Math.Max(1,rows[i+1].ms-r.ms));
                        pen.BezierTo(new Point(prev.X+dx,prev.Y+m0/3),new Point(x-dx,pt.Y-m1/3),pt,true,true);
                    }else{
                        if(!rpm && prev.Y!=pt.Y)pen.LineTo(new Point(x,prev.Y),true,false);
                        pen.LineTo(pt,true,true);
                    }
                    drawing=true;prev=pt;
                }
            }
            geometry.Freeze();
            Brush color=rpm?Blue:Orange;
            Put(new System.Windows.Shapes.Path{Data=geometry,Stroke=color,StrokeThickness=rpm?2.2:1.6,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round},0,0);
        }
        static double Slope(double a,double b){return a*b<=0?0:2*a*b/(a+b);}
        void Draw(){
            if(records)return;
            chart.Children.Clear();
            double w=chart.ActualWidth-94,h=chart.ActualHeight-48;
            if(w<50||h<40)return;
            long end=visible==0?0:rows[visible-1].ms;
            int i=visible,max=0;
            while(i>0&&rows[i-1].ms>=end-span){var r=rows[--i];if(r.valid)max=Math.Max(max,r.rpm);}
            scale=Math.Max(20,Math.Ceiling(max*cal.Factor*1.08/20)*20);
            smooth=Get<CheckBox>("SmoothCurve").IsChecked==true;
            bool rpm=Get<CheckBox>("RpmOn").IsChecked==true,pwm=Get<CheckBox>("PwmOn").IsChecked==true;
            for(int k=0;k<=4;k++){
                double y=14+h*(4-k)/4;
                Put(new Line{X2=w,Stroke=GridLine},46,y);
                if(rpm)Label((scale*k/4).ToString(),3,y-8,Blue);
                if(pwm)Label(k*25+"%",52+w,y-8,Orange);
                Label(k==4?(link!=null&&!paused?"现在":"末帧"):((k-4)*span/4000.0)+"s",34+w*k/4,22+h,Brushes.SlateGray);
            }
            if(visible==0)Label(link==null?"点击「连接并采集」查看波形":"等待采样…",w/2-24,h/2,Brushes.SlateGray);
            if(pwm)Curve(i,end,w,h,false);
            if(rpm)Curve(i,end,w,h,true);
            guide.Y2=h;Put(guide,0,14);Put(dot,0,0);UpdateCursor();
        }
    }
}





