using System;
using System.IO;
using System.Text;
using System.Globalization;

namespace MotorLab {
    // 只生成内存样本。所有数值都是为界面演练构造的，无硬件输出通道。
    public sealed class Simulation {
        public readonly Sweep Scan;
        readonly int dir, scenario;
        readonly decimal step;
        decimal next;
        public decimal Pwm {get;private set;}
        public int Angle=101000;
        int frame;

        public Simulation(int direction,int sign,decimal first,decimal decrement,int scene) {
            if(Math.Abs(direction)!=1 || decrement<=0 || first<=0 || first>100)
                throw new ArgumentException("演练参数无效");
            dir=direction; step=decrement; next=first; scenario=scene;
            Scan=new Sweep(sign);
        }
        public bool Tick(){
            if(Scan.Locked || next<=0)return false;
            int k=frame%22;
            Pwm=k>=8 && k<21 ? next*dir : 0;
            bool turning=next>=(dir>0?8m:9m) && scenario!=4;
            if(Pwm!=0 && k>=9 && turning && !(scenario==3 && k>=14)) {
                int speed=1100+(int)next*75;
                Angle=(Angle+Scan.Track.Sign*dir*(scenario==2?-1:1)*speed+Motion.Turn)%Motion.Turn;
            }
            Scan.Add(frame++*40,Angle,Pwm);
            if(k==21) next-=step;
            return !Scan.Locked && next>0;
        }
        public static string Example(int dir,int sign) {
            var s=new Simulation(dir,sign,12,1,0);
            var b=new StringBuilder("ms,angleCount,pwmPercent,source\r\n");
            bool more;
            do {
                more=s.Tick();
                b.AppendFormat(CultureInfo.InvariantCulture,"{0},{1},{2},DEMO\r\n",s.Scan.Track.Ms,s.Angle,s.Pwm);
            } while(more);
            return b.ToString();
        }
    }
}
