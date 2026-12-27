using System;
using System.Diagnostics;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.IO;
using System.Threading;

namespace MotorLab {
    // 刷新只查询 Windows 即插即用列表，不触碰目标板、不启动调试会话。
    internal static class Probe {
        [StructLayout(LayoutKind.Sequential)]
        struct Device {
            public int Size;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr SetupDiGetClassDevs(IntPtr guid,string enumerator,IntPtr owner,int flags);
        [DllImport("setupapi.dll",SetLastError=true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr list,int index,ref Device info);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr list,ref Device info,StringBuilder name,int size,out int required);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);

        public static bool IsV2(string id) {
            return id.StartsWith(@"USB\VID_0483&PID_3748\",StringComparison.OrdinalIgnoreCase);
        }
        public static int Count() {
            IntPtr list=SetupDiGetClassDevs(IntPtr.Zero,"USB",IntPtr.Zero,6);
            if(list==new IntPtr(-1))throw new Win32Exception();
            try {
                int count=0;
                Device dev=new Device{Size=Marshal.SizeOf(typeof(Device))};
                var name=new StringBuilder(512);
                for(int i=0;;i++){
                    if(!SetupDiEnumDeviceInfo(list,i,ref dev)){
                        int error=Marshal.GetLastWin32Error();
                        if(error==259) break;
                        throw new Win32Exception(error);
                    }
                    int size;
                    if(SetupDiGetDeviceInstanceId(list,ref dev,name,name.Capacity,out size) && IsV2(name.ToString()))count++;
                }
                return count;
            } finally { SetupDiDestroyDeviceInfoList(list); }
        }

        public static string FindTool() {
            var dirs=new List<string>();
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    @"STMicroelectronics\STM32Cube\STM32CubeProgrammer\bin");
            // 与本机 PID-research 工程共用已验证可加载器件库的工具路径。
            dirs.Add(@"D:\gpt\STM32Tools\Programmer-2.24.0\bin");
            dirs.Add(root);
            var bundled=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"stm32cube\bundles\programmer");
            if(Directory.Exists(bundled)) {
                string[] paths=Directory.GetDirectories(bundled);
                Array.Sort(paths,StringComparer.OrdinalIgnoreCase);
                for(int i=paths.Length-1;i>=0;i--) dirs.Add(Path.Combine(paths[i],"bin"));
            }
            foreach(string d in dirs){
                string candidate=Path.Combine(d,"STM32_Programmer_CLI.exe");
                if(File.Exists(candidate))return candidate;
            }
            throw new FileNotFoundException("缺少 STM32CubeProgrammer CLI，请安装 ST 官方工具。");
        }
    }

    // 按各版实际长度校验，短版之后的 Flash 可能保留旧数据。固件不同则拒绝解释 SRAM。
    // Keil 只读 0x2000001C 起的 20 字节，依次为采样间隔、角度、累计错误、保留、时间戳。
    internal sealed class ProbeData {
        // 仅描述下述指纹所对应的 PID-research/motor.h，不下发或更改主控限值。
        public const int CompiledPwmLimit=60;
        const string KnownImage="36DE250129F8283A157CF89F8C469BADDA2A3E633A2BF2CBFD43A8A93567D9A7";
        const int LocalSize=0x2D98;
        const string LocalImage="7B7638D27B8CECAA64057FBF10D9E07408CD5EDF6B4D256E152599234409D807";
        const string DebugImage="D60CBB798AD38A406AD90D2D37B7DD5DC67580E09D02F5262213145CF1E579F4";
        const string DriveImage="AE1F7EF53E53F9B030F719495B5FF800D430706492C99B0BC8CC1F07BAF1A3F2";
        readonly byte[] flash;
        readonly bool debug;
        public ProbeData(bool debug=false) {
            this.debug=debug;
            flash=new byte[debug ? 20292 : 0x2E04];
        }
        int written;
        public bool Verified {get;private set;}
        public Action<long,int> Frame;
        static uint Word(string s) {
            uint value;
            if(s.Length!=8 || !uint.TryParse(s,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out value))
                throw new InvalidDataException("ST-Link 的数据格式异常。");
            return value;
        }
        public void ReadLine(string line) {
            line=line.Trim();
            if(line.StartsWith("Error",StringComparison.OrdinalIgnoreCase)){
                if(line.Contains("list supported devices"))throw new IOException("ST 器件库加载失败，检查 CubeProgrammer 安装路径。");
                throw new IOException("SWD 读取失败。请检查探针占用、主控逻辑供电和 SWD 接线。");
            }
            if(!line.StartsWith("0x",StringComparison.OrdinalIgnoreCase))return;
            int split=line.IndexOf(':');
            if(split<10)return;
            uint address=Word(line.Substring(2,8));
            var words=line.Substring(split+1).Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
            if(!Verified){
                if(address!=0x08000000+written || words.Length==0 || written+4*words.Length>flash.Length)
                    throw new InvalidDataException("固件校验数据不完整，拒绝读取角度。");
                foreach(var word in words) {
                    BitConverter.GetBytes(Word(word)).CopyTo(flash,written);
                    written+=4;
                }
                if(written==flash.Length) {
                    using(var sha=SHA256.Create())
                        Verified=debug ? (driveLayout=(pushRun=BitConverter.ToString(sha.ComputeHash(flash,0,19844)).Replace("-","")=="DF336569EAC0D0FD04F462BC965485ACC87EE4B2BE666BA7543A4F0D20EA5EE2") ||
                            (pushTest=BitConverter.ToString(sha.ComputeHash(flash,0,19628)).Replace("-","")=="70C106A273E044E05F154BBD45A25F6BAE47F4A2670E9FE98606A0BE01AB3795") || BitConverter.ToString(sha.ComputeHash(flash)).Replace("-","")=="1971E0EDC6598B278F8A07428BA21D3387C960144D53CF1EEC9D6BC5765E6909" ||
                            BitConverter.ToString(sha.ComputeHash(flash,0,20044)).Replace("-","")==DriveImage) ||
                            BitConverter.ToString(sha.ComputeHash(flash,0,19884)).Replace("-","")==DebugImage :
                            BitConverter.ToString(sha.ComputeHash(flash)).Replace("-","")==KnownImage ||
                            BitConverter.ToString(sha.ComputeHash(flash,0,LocalSize)).Replace("-","")==LocalImage;
                    Array.Clear(flash,0,flash.Length);
                    if(!Verified)throw new InvalidDataException("与已验证的 PID-research 固件不匹配，已停止，未烧录。");
                }
                return;
            }
            if(Telemetry!=null || Diagnostic!=null){ ReadSpeed(address,words);return; }
            if(debug && part!=null && address==nextDebug){
                if(address==0x2000012C && words.Length==3){
                    var block=part;part=null;
                    Sample(block[0],block[1],block[2],Word(words[2]));return;
                }
                if(words.Length!=4 || address>=0x2000012C)throw new InvalidDataException("编码器变量读取不完整。");
                nextDebug+=16;return;
            }
            if(address==(debug ? 0x200000EC : 0x2000001C) && words.Length==4 && part==null){
                nextDebug=address+16;part=new uint[]{Word(words[0]),Word(words[1]),Word(words[2])};return;
            }
            if(debug || address!=0x2000002C || words.Length!=1 || part==null)
                throw new InvalidDataException("编码器变量读取不完整。");
            uint[] p=part; part=null;
            Sample(p[0],p[1],p[2],Word(words[0]));
        }
        // Debug 连续读取 76 字节，时间戳位于末行第三个字。
                internal Action<long,int,bool,int> Telemetry;
                // Extended layout verified against both drive Debug ELF maps.
        internal Action<long,int,bool,int,uint,uint,uint,uint,uint?,int?> Diagnostic {get;set;}
        int emptyReads;
        bool driveLayout, pushTest, pushRun;
        bool ValidGap(uint gap){return (pushTest || pushRun) ? gap>=8 && gap<=12 : gap>=23 && gap<=32;}
        readonly uint[] snapshot=new uint[66];
        int index;
        uint? lastTick;
        long time;
        void ReadSpeed(uint address,string[] words){
            int length=Diagnostic==null?26:66;
            if(!debug || address!=0x200000D0+4*index || words.Length!=Math.Min(4,length-index))
                throw new InvalidDataException("测速数据不完整，请重新连接。");
            foreach(string word in words)snapshot[index++]=Word(word);
            if(index!=length)return;
            index=0;
            uint tick=snapshot[25], duty=snapshot[0];
            if(duty>60)throw new InvalidDataException("PWM 数据异常。");
            if((pushTest || pushRun) && snapshot[7]==0 && time==0 && Diagnostic!=null){
                
                if(++emptyReads>50)throw new InvalidDataException(pushRun?"运行版未收到连续 10 ms 角度帧，请检查编码器配置。":snapshot[62]==0?"115200 未收到数据，请检查模块主动输出设置。":"已收到串口字节，未识别连续 10 ms 角度帧，请核对协议。");
                return;
            }
            if(lastTick.HasValue){
                uint delta=unchecked(tick-lastTick.Value);
                if(delta==0)return;
                if(delta>2000)throw new InvalidDataException("主控时间戳中断。");
                time+=delta;
            }
            lastTick=tick;
            bool valid=(snapshot[6]&255)==1 && ValidGap(snapshot[7]);
            if(Diagnostic==null){Telemetry(time,(int)snapshot[5],valid,(int)duty);return;}
            uint state=(snapshot[6]>>8)&255;
            uint? seq=null;
            int? raw=null;
            if(driveLayout){
                // version advances both on new angles and on loseSample().
                seq=unchecked(snapshot[37]-snapshot[9]);
                uint step=snapshot[pushTest?65:40];
                if(valid && snapshot[37]==snapshot[pushTest?63:38] && step<=262144*9/10 && snapshot[32]==snapshot[8]){
                    const ulong denom=262144UL*68;
                    raw=(int)((step*6000UL*30+denom/2)/denom);
                }
            }
            Diagnostic(time,(int)snapshot[5],valid,(int)duty,state,snapshot[7],snapshot[8],snapshot[9],seq,raw);
        }
        uint nextDebug;
        uint[] part;
        uint? baseline, previous;
        uint firstCount,firstStamp,firstGap;
        bool paired;
        long elapsed;
        internal void Sample(uint gap,uint count,uint errors,uint stamp){
            if(count>=Motion.Turn)throw new InvalidDataException("编码器角度超出 18 位范围。");
            if(baseline.HasValue && baseline.Value!=errors)throw new InvalidDataException("主控报告编码器通信错误，请检查模块及接线。");
            baseline=errors;
            if(!paired){
                firstGap=gap;firstCount=count;firstStamp=stamp;paired=true;return;
            }
            paired=false;
            // 两次读取之间有中断更新时跳过这一对，不能拼接不同时刻的字段。
            if(firstCount!=count || firstStamp!=stamp || firstGap!=gap || gap==0)return;
            if(!ValidGap(gap))throw new InvalidDataException("编码器实际采样周期不符合此版固件。");
            if(previous.HasValue) {
                uint dt=unchecked(stamp-previous.Value);
                if(dt==0)return;
                if(dt>200)throw new InvalidDataException("主控采样中断或时间戳异常，请重新自检。");
                elapsed+=dt;
            }
            previous=stamp;
            Frame(elapsed,(int)count);
        }
    }
}

