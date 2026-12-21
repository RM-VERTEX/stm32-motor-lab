using System;
using System.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;

namespace MotorLab {
    // 只启动 ST 官方 CLI，固定 HOTPLUG 热连接和读命令。没有写入、复位、暂停或烧录路径。
    internal sealed class ProbeLink : AngleLink {
        readonly object gate=new object();
        volatile bool stopped;
        Process worker;
        public override void Start(){
            new Thread(Collect){IsBackground=true,Name="ST-Link SWD read"}.Start();
        }
        public override void Stop(){
            stopped=true;
            lock(gate){CloseHelper(worker);}
        }
        static void CloseHelper(Process child) {
            if(child==null)return;
            try{if(!child.HasExited)child.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
        static readonly Regex serial=new Regex(@"^[a-fA-F0-9]{24}\z");
        internal static string Script(string sn){
            if(!serial.IsMatch(sn))throw new InvalidDataException("无法确定 ST-Link 序列号。");
            return "-c port=SWD mode=HOTPLUG sn="+sn+"\r\n"+
                "-r32 0x08000000 0x2E04\r\n"+
                "#Start\r\nfor(#i=0;#i<5000;#i=#i+1)\r\n{\r\n"+
                "-r32 0x2000001C 20\r\n-r32 0x2000001C 20\r\n#Delay(24)\r\n}\r\n#End\r\n";
        }
        void Execute(string tool,string args,string folder,Action<string> parse,Func<bool> timedOut){
            var start=new ProcessStartInfo(tool,args) {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=folder,
                RedirectStandardOutput=true,RedirectStandardError=true
            };
            using(var child=new Process{StartInfo=start}){
                lock(gate){
                    if(stopped)return;
                    child.Start();worker=child;
                }
                int expired=0;
                try {
                    child.BeginErrorReadLine();
                    using(var timeout=new Timer(delegate {
                        lock(gate){
                            if(worker==child && !stopped && timedOut()){
                                Interlocked.Exchange(ref expired,1);CloseHelper(child);
                            }
                        }
                    },null,100,70)) {
                        string line;
                        while(!stopped && (line=child.StandardOutput.ReadLine())!=null)parse(line);
                        if(!child.WaitForExit(500))CloseHelper(child);
                    }
                    if(stopped)return;
                    if(expired!=0)throw new IOException("读取超时或角度帧不再更新，请检查主控、探针和编码器。");
                    if(!child.HasExited || child.ExitCode!=0)throw new IOException("ST 工具无法读取，请检查探针是否被占用及 SWD 接线。");
                } finally {
                    lock(gate){worker=null;CloseHelper(child);}
                }
            }
        }
        void Collect(){
            string path=null;
            try {
                string tool=Probe.FindTool();
                if(Probe.Count()!=1)throw new IOException("请仅连接一只 ST-Link/V2，点击刷新后重新检查。");
                var clock=Stopwatch.StartNew();
                int probes=0;
                string sn=null;
                Execute(tool,"-l stlink",Path.GetDirectoryName(tool),line=>{
                    if(Regex.IsMatch(line,@"^\s*ST-Link Probe \d+\s*:",RegexOptions.IgnoreCase))probes++;
                    var m=Regex.Match(line,@"^\s*ST-LINK SN\s*:\s*([a-fA-F0-9]{24})\s*$",RegexOptions.IgnoreCase);
                    if(m.Success)sn=m.Groups[1].Value;
                    if(line.Contains("DEV_CONNECT_ERR"))throw new IOException("无法打开探针，请关闭 Keil、CubeProgrammer 等占用它的程序。");
                },()=>clock.ElapsedMilliseconds>5000);
                if(stopped)return;
                if(probes!=1 || sn==null)throw new IOException("需要一只可用的 ST-Link/V2。请检查驱动和探针占用。");

                // 使用随机文件名和只读共享，在 CLI 退出前不允许其他进程替换脚本。
                string folder=Path.GetTempPath();
                string filename="MotorLab_"+Guid.NewGuid().ToString("N")+".prg";
                string candidate=Path.Combine(folder,filename);
                using(var script=new FileStream(candidate,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){
                    path=candidate;
                    byte[] contents=Encoding.ASCII.GetBytes(Script(sn));
                    script.Write(contents,0,contents.Length);
                    script.Flush();
                    var data=new ProbeData();
                    long deadline=clock.ElapsedMilliseconds+5000;
                    data.Frame=(ms,count)=>{
                        Interlocked.Exchange(ref deadline,clock.ElapsedMilliseconds+350);
                        if(!stopped)Frame(ms,count);
                    };
                    Execute(tool,"-script "+filename,folder,data.ReadLine,()=>clock.ElapsedMilliseconds>Interlocked.Read(ref deadline));
                    if(!stopped)throw new IOException(data.Verified?"本次 SWD 采集已结束，请重新检查。":"固件校验未完成，未采集角度。");
                }
            }catch(Exception ex){
                if(!stopped)Failure(ex.Message);
            }finally{
                if(path!=null)try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
