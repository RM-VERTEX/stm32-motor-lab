using System.IO.Compression;
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MotorLab {
    sealed partial class Station {
        void Import() {
            var picker=new OpenFileDialog{Title="导入单方向的低速起转记录",Filter="CSV 记录|*.csv"};
            if(picker.ShowDialog(window)!=true)return;
            if(new FileInfo(picker.FileName).Length>12000000)throw new InvalidDataException("记录不能超过 12 MB");
            Recording log;
            using(var f=new StreamReader(picker.FileName,Encoding.UTF8,true))log=Recording.Read(f,Sign);
            LoadRecord(log,Path.GetFileName(picker.FileName));
        }

        void LoadRecord(Recording log,string name) {
            if(demoFile.HasValue && demoFile.Value!=log.IsDemo)throw new InvalidDataException("示例与其他记录不能合并，请重新开始。");
            var scan=log.Result;
            if((scan.Direction>0?forward:reverse)!=null)
                throw new InvalidDataException("当前方向已有记录。请导入另一个方向，或重新开始。");
            demoFile=log.IsDemo;
            if(scan.Direction>0)forward=scan;else reverse=scan;
            scope.Points=log.Samples;
            Display(scan.Track,0);
            Log("导入",Source+" · "+name+" · "+log.Samples.Count+" 帧");
            foreach(var trial in scan.Trials.Take(200))TrialLog(trial);
            int over=scan.Trials.Count(t=>estimate.Mean(t.Duty)>estimate.LimitVolts);
            if(over>0)Log("电压复核",Dir(scan.Direction)+"有 "+over+" 档估算平均电压超出输入上限，保留原始记录。",true);
            Refresh();
            if(!scan.Minimum.HasValue) {
                T("Title").Text="首档未确认起转";
                T("Prompt").Text="无有效起转记录，不能给出死区。请核对原始记录和机械状态。";
            }
        }
        void Example() {
            var save=new SaveFileDialog {Title="保存示例文件前缀（将生成正反转两份 CSV）",
                FileName="演练-"+DateTime.Now.ToString("HHmmss"),Filter="CSV |*.csv"};
            if(save.ShowDialog(window)!=true)return;
            var prefix=Path.Combine(Path.GetDirectoryName(save.FileName),Path.GetFileNameWithoutExtension(save.FileName));
            if(File.Exists(prefix+"-正转.csv") || File.Exists(prefix+"-反转.csv"))throw new IOException("已存在同名示例，请更换名称");
            foreach(int d in new[]{1,-1})
                using(var f=new StreamWriter(new FileStream(prefix+"-"+Dir(d)+".csv",FileMode.CreateNew),Utf8))
                    f.Write(Simulation.Example(d,Sign));
            Log("已保存","同目录下已生成正转、反转示例各一份，采用当前正转计数方向。");
        }
        void Save(string kind,string ext,string text) {
            var save=new SaveFileDialog{Title="保存"+kind,Filter=ext.ToUpper()+" 文件|*."+ext,
                FileName=Source+"-"+kind+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+ext};
            if(save.ShowDialog(window)!=true)return;
            File.WriteAllText(save.FileName,text,Utf8);
            Log("已保存",Path.GetFileName(save.FileName));
        }
        string BuildReport(){
            var sb=new StringBuilder();
            sb.AppendLine("电机标定台  /  "+Source+"  /  "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if(IsDemo || demoFile==true)sb.AppendLine("模拟数据。请勿作为实车参数。");
            sb.AppendLine("电机平均电压上限 "+Number(estimate.LimitVolts)+" V    驱动输入 "+Number(estimate.BusVolts)+" V    正转计数"+(Sign<0?"递减":"递增"));
            sb.AppendLine("理论 PWM 上限 "+estimate.RatioText+"    整数上限 "+Number(estimate.WholePercent)+
                "%    对应平均电压 "+estimate.Volts(estimate.WholePercent));
            sb.AppendLine("以上均为估算，未写入主控。导通脉冲可接近 "+Number(estimate.BusVolts)+" V，须独立核实脉冲耐受能力与限流。");
            if(ViaProbe)sb.AppendLine(T("FirmwareName").Text+"    "+T("FirmwareLimit").Text);
            if(IsDemo)sb.AppendLine("正转起始 "+Number(first)+"%    反转起始 "+Number(second)+"%    步长 "+Number(step)+" 个百分点");
            if(phase==Phase.Fault)sb.AppendLine("中止 · "+fault);
            if(IsLive)sb.AppendLine(phase==Phase.Done?"双向位移通过，用户已确认本次手转顺畅。":"手转检查无效。");
            else foreach(int d in new[]{1,-1}) {
                Sweep scan=d>0?forward:reverse;
                sb.AppendLine();
                sb.AppendLine(Dir(d)+"最低已观察到起转的占空比    "+
                    (scan!=null && scan.Minimum.HasValue ? Number(scan.Minimum.Value)+"%" : "无有效结果"));
                if(scan==null) continue;
                if(scan.Unconfirmed.HasValue)sb.AppendLine("未确认起转    "+Number(scan.Unconfirmed.Value)+"%    原因未明");
                sb.AppendLine("占空比 (%)    估算平均电压    编码器沿指令位移 (°)    档位时长 (ms)    观察结果");
                foreach(var row in scan.Trials)
                    sb.AppendFormat("{0,-13}{1,-16}{2,-24:0.00}{3,-18}{4}{5}\r\n",Number(row.Duty),estimate.Volts(row.Duty),row.Degrees,row.Ms,row.Reason,
                        estimate.Mean(row.Duty)>estimate.LimitVolts?" · 超平均上限":"");
            }
            sb.AppendLine("\r\n本工具没有驱动输出，未测电流和温度。无运动不能区分死区、堵转与编码器故障。");
            sb.AppendLine("本结果只描述本次样本，不构成通电许可、可靠启动保证或自动补偿参数。");
            sb.AppendLine("\r\n操作记录");
            foreach(string s in notes)sb.AppendLine(s);
            return sb.ToString();
        }
        void Report(){Save("检查报告","txt",BuildReport());}
        string SampleText(){return SampleText(scope.Points);}
        string SampleText(System.Collections.Generic.List<Sample> points){
            var sb=new StringBuilder(IsLive?"ms,angleCount,relativeDegrees,source\r\n":
                "ms,angleCount,pwmPercent,relativeDegrees,source\r\n");
            string tag=(IsDemo||demoFile==true)?"DEMO":IsLive?"HAND":"OFFLINE";
            foreach(var s in points)
                sb.AppendFormat(CultureInfo.InvariantCulture,"{0},{1},{2}{3:0.000},{4}\r\n",
                    s.Ms,s.Count,IsLive?"":Number(s.Pwm)+",",s.Position,tag);
            return sb.ToString();
        }
        bool HasPair {get{return IsDemo && forwardSamples!=null && reverseSamples!=null;}}
        static void WriteEntry(ZipArchive zip,string name,string content){
            using(var writer=new StreamWriter(zip.CreateEntry(name).Open(),Utf8))writer.Write(content);
        }
        void WritePair(Stream output){
            using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true)){
                WriteEntry(zip,"forward.csv",SampleText(forwardSamples));
                WriteEntry(zip,"reverse.csv",SampleText(reverseSamples));
                WriteEntry(zip,"report.txt",BuildReport());
            }
        }
        void Raw(){
            if(!HasPair){Save("当前图表采样","csv",SampleText());return;}
            var save=new SaveFileDialog{Title="导出演练采样",Filter="双向采样及报告|*.zip|当前图表采样|*.csv",
                FileName="演练-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")};
            if(save.ShowDialog(window)!=true)return;
            bool pair=save.FilterIndex==1;
            if(!String.Equals(Path.GetExtension(save.FileName),pair?".zip":".csv",StringComparison.OrdinalIgnoreCase))
                throw new IOException("文件扩展名与保存类型不符，请重新选择。");
            if(pair){
                using(var output=File.Create(save.FileName))WritePair(output);
            }else File.WriteAllText(save.FileName,SampleText(),Utf8);
            Log("已保存",Path.GetFileName(save.FileName));
        }
        void Help(){
            const string text=
                "PWM 换算\n填写允许的平均工作电压和驱动输入电压。整数上限向下取整，对应平均电压按该整数计算。模拟起始值受限，真实主控保持只读。PWM 无法限制脉冲峰值和堵转电流。\n\n"+
                "模拟演练\n点击模拟手转，等正反转都被识别，再勾选模拟确认并开始正转。首个未响应档会暂停，重新自检后可独立开始反转。示例不连接设备。\n\n"+
                "设备自检  ·  保持电机动力物理断开\n旧固件可能上电即试转。使用 ST-Link/V2 时点击刷新，选择 SWD，保留主控和编码器逻辑供电。程序通过 STM32CubeProgrammer 热连接读取已匹配的 PID-research 固件，不复位或烧录。\n"+
                "使用 USB 串口时，旁听只接收 JY-ME01 Modbus 角度应答，不接适配器 TX。独占直连才可选只读轮询。\n"+
                "分别向前、向后慢转，核对显示方向，每向至少连续四次有效变化、累计 30°。确认双向顺畅后点完成自检。角度与估算转速均指编码器轴。\n\n"+
                "记录分析\n单方向一份 CSV，表头 ms,angleCount,pwmPercent 。正转 PWM 为正，反转为负，计数 0 至 262143。每档从静止开始并归零，按档递减。示例文件可在此页保存。\n\n"+
                "导出报告包含两方向及事件，双向演练完成后可打包导出两份 CSV 和报告，其余情况仅导出当前图表。重新开始和切换页面会清空记录。Esc 停止演练或采集，不能切断电机动力。";
            MessageBox.Show(window,text,"电机标定台  ·  使用说明",MessageBoxButton.OK,MessageBoxImage.Information);
        }
    }
}
