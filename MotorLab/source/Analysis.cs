using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;

namespace MotorLab {
    // PH/EN 驱动与制动交替时的理想平均值。单位为 V 和百分点。
    // 不推断电机峰值耐受能力，不能作为主控的驱动授权或限流依据。
    internal sealed class PwmEstimate {
        public readonly decimal LimitVolts, BusVolts, Theoretical, WholePercent;
        public PwmEstimate(decimal allowed,decimal supply) {
            if(allowed<=0 || supply<=0)throw new ArgumentOutOfRangeException("voltage");
            LimitVolts=allowed;
            BusVolts=supply;
            Theoretical=allowed>=supply?100m:allowed*100m/supply;
            // 先对完整精度的比值向下取整，不能对界面四舍五入过的数字取整。
            WholePercent=decimal.Floor(Theoretical);
        }
        public decimal Mean(decimal percent) {return BusVolts*Math.Abs(percent)/100m;}
        public string Volts(decimal percent) {return Mean(percent).ToString("0.00##",CultureInfo.InvariantCulture)+" V";}
        public string RatioText {
            get {
                if(Theoretical>0 && Theoretical<0.005m)return "<0.01%";
                if(Theoretical>=WholePercent+0.995m)
                    return "<"+(WholePercent+1).ToString("0",CultureInfo.InvariantCulture)+"%";
                return Theoretical.ToString("0.00",CultureInfo.InvariantCulture)+"%";
            }
        }
    }

    // 仅用于慢速观察。+1 表示正转时原始计数递增，-1 表示递减。
    public class Motion {
        public const int Turn = 262144;
        public const double Noise = 0.25;
        public readonly int Sign;
        public int Count {get; private set;}
        public long Ms {get; private set;}
        public double Degrees {get; private set;}
        public double Rpm {get; private set;}
        public int Frames {get; private set;}

        public Motion(int sign) {
            if (Math.Abs(sign)!=1) throw new ArgumentException("请指定正转计数方向");
            Sign=sign;
        }

        public double Add(long ms, int count) {
            if (count<0 || count>=Turn || ms<0) throw new InvalidDataException("角度或时间越界");
            double delta=0;
            if (Frames>0) {
                long dt=ms-Ms;
                if (dt<1 || dt>200) throw new InvalidDataException("采样中断或时间重复，请检查数据源");
                int step=(count-Count+Turn+Turn/2)%Turn-Turn/2;
                if (Math.Abs(step)>Turn/4) throw new InvalidDataException("角度跳变，请检查帧序或放慢转动");
                delta=Sign*step*360.0/Turn;
                Rpm=(Math.Abs(delta)<Noise ? 0 : delta*1000.0/6/dt);
                Degrees+=delta;
            }
            Count=count;
            Frames++;
            Ms=ms;
            return delta;
        }
    }

    public class HandCheck {
        public readonly Motion Track;
        public bool Forward { get; private set; }
        public bool Reverse { get; private set; }
        public bool OrderMismatch { get; private set; }
        public bool Both { get { return Forward && Reverse; } }
        private int run;
        private double travel, reference;
        public HandCheck(int sign) {Track=new Motion(sign);}
        public void Add(long ms, int count) {
            Track.Add(ms,count);
            // 用相对上次有效位置的净位移，避免抖动的回程被噪声门限吞掉。
            double step=Track.Degrees-reference;
            if (Math.Abs(step)<Motion.Noise) return;
            reference=Track.Degrees;
            if (step*travel<0) {travel=0; run=0;}
            travel+=step;
            ++run;
            if (run>=4 && travel>=30 && !OrderMismatch) Forward=true;
            if (run>=4 && travel<=-30) {
                if (Forward) Reverse=true;
                else OrderMismatch=true;
            }
        }
    }
}

namespace MotorLab {
    public sealed class Trial {
        public int Direction;
        public decimal Duty;
        public double Degrees;
        public long Ms;
        public bool Started;
        public string Reason;
    }

    // 分析外部已采集的低速数据和本机演练。只观察，从不生成驱动指令。
    public sealed class Sweep {
        public readonly Motion Track;
        public readonly List<Trial> Trials=new List<Trial>();
        public int Direction {get; private set;}
        public decimal? Minimum {get; private set;}
        public decimal? Unconfirmed {get; private set;}
        public bool Locked {get; private set;}
        public bool Active {get {return duty!=0;}}
        private decimal duty;
        private long still=-1, start, firstMove, lastMove;
        private double progress, zeroAnchor;
        private int moving;
        public Sweep(int sign) {Track=new Motion(sign);}

        public void Add(long ms,int count,decimal pwm) {
            try { Process(ms,count,pwm); }
            catch { Locked=true; throw; }
        }
        private void Process(long ms,int count,decimal pwm) {
            if (Locked) throw new InvalidDataException("当前记录已中止，禁止自动继续");
            if (pwm < -100 || pwm>100) throw new InvalidDataException("PWM 超出百分比范围");
            long previous=Track.Ms;
            double delta=Track.Add(ms,count);
            if (pwm==0) {
                if (Active) {
                    // 归零后的惯性转动不计入起转。
                    bool ok=moving>=4 && progress>=6 && lastMove-firstMove>=80 &&
                            previous-lastMove<=120 && ms-previous<=100;
                    string reason=ok?"持续起转":moving==0?"未见运动，原因未明":"运动不连续，需复核";
                    Trials.Add(new Trial {Direction=Direction,Duty=duty,Degrees=progress,Ms=ms-start,Started=ok,Reason=reason});
                    if(ok) Minimum=duty;
                    else {Unconfirmed=duty; Locked=true;}
                    duty=0;
                    still=-1;
                }
                if(still<0 || Math.Abs(Track.Degrees-zeroAnchor)>0.5) {
                    still=ms;
                    zeroAnchor=Track.Degrees;
                }
                return;
            }
            if(!Active) {
                if(still<0 || previous-still<200 || ms-previous>100)
                    throw new InvalidDataException("各档起转前需有至少 200 ms 的静止零输出记录");
                if(Direction!=0 && Direction!=Math.Sign(pwm)) throw new InvalidDataException("正反转请分开记录");
                Direction=Math.Sign(pwm);
                duty=Math.Abs(pwm);
                if(Minimum.HasValue && duty>=Minimum.Value) throw new InvalidDataException("同一次分析中起始占空比应逐档降低");
                start=ms;
                moving=0;
                progress=0;
            }
            if(pwm!=Direction*duty) throw new InvalidDataException("档内占空比变化，无法独立判定起转");
            if(ms-previous>100) throw new InvalidDataException("起转采样不连续");
            double step=Direction*delta;
            if(step < -Motion.Noise) throw new InvalidDataException("角度变化与预期方向相反");
            progress+=step;
            if(moving>0 && ms-lastMove>120) throw new InvalidDataException("运动中反馈停滞，已中止分析");
            if(step>=Motion.Noise) {
                if(moving==0) firstMove=ms;
                lastMove=ms;
                moving++;
            }
        }
    }
}

namespace MotorLab {
    public struct Sample {
        public long Ms;
        public int Count;
        public decimal Pwm;
        public double Position;
        public Sample(long ms, int count, decimal pwm, double position) {
            Ms=ms; Count=count; Pwm=pwm; Position=position;
        }
    }

    public sealed class Recording {
        public Sweep Result;
        public bool IsDemo;
        public List<Sample> Samples=new List<Sample>();
        private static int Column(string[] labels,string name) {
            return Array.FindIndex(labels, x => String.Equals(x.Trim().Trim('"'),name,StringComparison.OrdinalIgnoreCase));
        }
        public static Recording Read(TextReader file,int sign) {
            string[] headers=(file.ReadLine()??"").TrimStart('\uFEFF').Split(',');
            int time=Column(headers,"lastSampleMs"),angle=Column(headers,"angleCount");
            int pwm=Column(headers,"pwmPercent"),errs=Column(headers,"encoderErrors"),source=Column(headers,"source");
            if(time<0) time=Column(headers,"ms");
            if(time<0 || angle<0 || pwm<0) throw new InvalidDataException("需要 ms、angleCount 和带方向的 pwmPercent 列");
            Recording log=new Recording {Result=new Sweep(sign)};
            string line;
            int n=1;
            uint? baseErrors=null;
            while((line=file.ReadLine())!=null) {
                ++n;
                if(n>100001) throw new InvalidDataException("单次分析最多支持 10 万行");
                if(String.IsNullOrWhiteSpace(line)) continue;
                string[] fields=Array.ConvertAll(line.Split(','),s=>s.Trim().Trim('"'));
                long ms; int count; decimal duty; uint errors;
                if(fields.Length!=headers.Length || !long.TryParse(fields[time],out ms) ||
                    !int.TryParse(fields[angle],out count) ||
                    !decimal.TryParse(fields[pwm],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out duty)
                    || Math.Round(duty,2)!=duty)
                    throw new InvalidDataException("第 "+n+" 行数值或列数无效");
                if(source>=0 && fields[source].Equals("DEMO",StringComparison.OrdinalIgnoreCase)) log.IsDemo=true;
                if(errs>=0) {
                    if(!uint.TryParse(fields[errs],out errors) || baseErrors.HasValue && errors!=baseErrors.Value)
                        throw new InvalidDataException("第 "+n+" 行编码器错误计数异常");
                    baseErrors=errors;
                }
                try {
                    if(log.Result.Locked && duty==0) log.Result.Track.Add(ms,count);
                    else log.Result.Add(ms,count,duty);
                } catch(InvalidDataException e) {throw new InvalidDataException("第 "+n+" 行 · "+e.Message);}
                log.Samples.Add(new Sample(ms,count,duty,log.Result.Track.Degrees));
            }
            if(log.Result.Active || log.Result.Trials.Count==0)
                throw new InvalidDataException("没有完整档位。需包含静止、恒定 PWM、归零三个阶段");
            return log;
        }
    }
}
