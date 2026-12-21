using System;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Threading;

namespace MotorLab {
    // JY-ME01 的 18 位 Modbus 角度应答。无通用写口、无参数写入、无电机命令。
    public static class Encoder {
        static int Crc(byte[] bytes,int length) {
            int crc=65535;
            for(int i=0;i<length;i++) {
                crc^=bytes[i];
                for(int bit=0;bit<8;bit++)
                    crc=(crc&1)==0?crc>>1:(crc>>1)^0xA001;
            }
            return crc;
        }
        public static byte[] Query(byte id) {
            byte[] bytes={id,3,0,0xD5,0,2,0,0};
            int crc=Crc(bytes,6);
            bytes[6]=(byte)crc;
            bytes[7]=(byte)(crc>>8);
            return bytes;
        }
        public static int Decode(byte[] frame,byte id) {
            if(frame.Length!=9 || frame[0]!=id || frame[1]!=3 || frame[2]!=4)
                throw new InvalidDataException("应答格式或设备地址不符");
            if(Crc(frame,7)!=(frame[7]|frame[8]<<8))
                throw new InvalidDataException("CRC 校验失败");
            if(frame[3]!=0 || frame[4]>=4)
                throw new InvalidDataException("非 18 位角度数据");
            return frame[4]<<16|frame[5]<<8|frame[6];
        }
    }

    internal abstract class AngleLink {
        public Action<long,int> Frame;
        public Action<string> Failure;
        public abstract void Start();
        public abstract void Stop();
    }

    // 专用 USB 串口。默认旁听正在应答的模块，独占直连时才允许轮询。
    internal sealed class SensorLink : AngleLink {
        readonly string name;
        readonly int baud;
        readonly byte id;
        readonly bool listen;
        volatile bool cancelled;

        public SensorLink(string name,int baud,byte id,bool listen) {
            this.name=name; this.baud=baud; this.id=id; this.listen=listen;
        }
        public override void Start() {
            new Thread(ReadLoop){IsBackground=true,Name="JY-ME01"}.Start();
        }
        public override void Stop(){cancelled=true;}

        void ReadLoop(){
            try {
                using(var port=new SerialPort(name,baud,Parity.None,8,StopBits.One)){
                    port.ReadTimeout=180;
                    port.WriteTimeout=150;
                    port.DtrEnable=false; port.RtsEnable=false;
                    port.Open();
                    port.DiscardInBuffer();
                    var timer=Stopwatch.StartNew();
                    byte[] ask=Encoder.Query(id);
                    byte[] frame=new byte[9];
                    bool initial=true;
                    while(!cancelled) {
                        long start=timer.ElapsedMilliseconds;
                        if(!listen) port.Write(ask,0,ask.Length);
                        int n=0;
                        while(n<9 && !cancelled) {
                            int b=port.ReadByte();
                            if(timer.ElapsedMilliseconds-start>(initial?1000:200)) throw new TimeoutException();
                            // 旁听可能从一个应答帧中间开始，首帧按帧头同步。
                            if(initial && listen && n<3) {
                                if (b!=(n==0?id:n==1?3:4)) {
                                    n=b==id?1:0;
                                    frame[0]=id;
                                    continue;
                                }
                            }
                            frame[n++]=(byte)b;
                        }
                        if(cancelled) return;
                        int count=Encoder.Decode(frame,id);
                        Frame(timer.ElapsedMilliseconds,count);
                        initial=false;
                        if(!listen) {
                            int remaining=40-(int)(timer.ElapsedMilliseconds-start);
                            Thread.Sleep(Math.Max(5,remaining));
                        }
                    }
                }
            } catch(Exception ex) {
                if(!cancelled) Failure(ex is TimeoutException ?
                    "未收到连续应答，请核对模式、地址、接线和波特率" : ex.Message);
            }
        }
    }
}
