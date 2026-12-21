using System;
using System.IO;
using MotorLab;

// 按上位机操作流程验证手转自检、分方向判定与故障停测。
static class Checks {
    static int count;
    static void Check(bool ok, string name) {
        if (!ok) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
        count++;
    }
    static void Main() {
        var hand = new HandCheck(-1);
        for (int i=0; i<=12; ++i) hand.Add(i*40, (8000-3000*i+262144)%262144);
        Check(hand.Forward && !hand.Reverse, "跨过零度后仍正确判为正转，单方向不能完成自检");
        for (int i=1; i<=12; ++i) hand.Add((i+12)*40, (234144+3000*i)%262144);
        Check(hand.Reverse && hand.Forward, "反向跨零完成双向手转");
        var sweep = new Sweep(-1);
        int t=0, a=155000;
        foreach (int duty in new[]{12,11,10}) {
            for(int i=0;i<7;++i) sweep.Add(t+=40,a,0);
            for(int i=0;i<9;++i) sweep.Add(t+=40,a-=duty==10?0:1550,duty);
        }
        sweep.Add(t+=40,a,0);
        Check(sweep.Minimum==11 && sweep.Unconfirmed==10 && sweep.Direction==1,
            "逐档从静止起转，未响应档不计作死区");
        bool rejected=false;
        try {sweep.Add(t+=40,a,12);} catch (InvalidDataException) {rejected=true;}
        Check(rejected,"未响应后禁止继续尝试或加大 PWM");
        var log=new StringWriter();
        log.WriteLine("lastSampleMs,angleCount,pwmPercent,encoderErrors");
        for(int i=0;i<=22;++i) log.WriteLine("{0},{1},{2},8",25*i,4000+Math.Max(0,i-9)*1300,(i<10||i==22)?"0":"-8.5");
        var record=Recording.Read(new StringReader(log.ToString()), -1);
        Check(record.Result.Minimum==8.5m && record.Result.Direction==-1,"CSV 识别反转及小数占空比");
        rejected=false;
        try { Recording.Read(new StringReader(log.ToString().Replace("500,18300,-8.5,8","500,18300,-8.5,9")), -1); }
        catch(InvalidDataException){rejected=true;}
        Check(rejected,"记录中通信错误计数增加，拒绝分析");
        Check(BitConverter.ToString(Encoder.Query(0))=="00-03-00-D5-00-02-D4-22", "只发送 03 功能码查询角度");
        byte[] good={0,3,4,0,3,255,255,27,67};
        Check(Encoder.Decode(good,0)==262143,"18 位角度最大值");
        foreach(byte[] bad in new[]{new byte[]{0,3,4,0,3,255,255,27,66}, new byte[]{0,3,4,0,4,0,0,171,50}}){
            rejected=false;
            try {Encoder.Decode(bad,0);} catch(InvalidDataException){rejected=true;}
            Check(rejected,"坏帧不能用于自检");
        }
        foreach(int direction in new[]{1,-1}) {
            var s=new Simulation(direction, -1, 12m, 1m, 0);
            while(s.Tick()){}
            Check(s.Scan.Minimum==(direction==1?8:9) && s.Scan.Locked, "演练在首次无响应后锁定");
        }
        foreach(int fault in new[]{2,3}) {
            var s=new Simulation(1, -1, 12m, 1m, fault);
            rejected=false;
            try {while(s.Tick()){}} catch(InvalidDataException){rejected=true;}
            Check(rejected && s.Scan.Locked && !s.Scan.Minimum.HasValue, "方向异常或反馈停滞时不报告成功");
        }
        var shaky=new HandCheck(1);
        for(int k=0;k<100;k++){
            shaky.Add(120*k,8000);shaky.Add(120*k+40,8300);shaky.Add(120*k+80,8150);
        }
        Check(!shaky.Forward && !shaky.Reverse,"重复小幅往返不应被累加成持续手转");
        var wrong=new HandCheck(-1);
        for(int i=0;i<=14;i++)wrong.Add(i*40,10000+i*3000);
        for(int i=1;i<=14;i++)wrong.Add((i+14)*40,52000-i*3000);
        Check(!wrong.Both,"需先正转再反转，方向顺序相反时不通过");
        Check(Probe.IsV2(@"USB\VID_0483&PID_3748\TEST") && !Probe.IsV2(@"USB\VID_0483&PID_5740\TEST") &&
              !Probe.IsV2(@"USB\VID_0483&PID_3748&MI_01\TEST"),"区别调试探针和串口接口");
        string script=ProbeLink.Script(new string('A',24));
        Check(script.Contains("mode=HOTPLUG") && !script.Contains("reset") &&
              !script.Contains("-w") && !script.Contains("#Write"),"只读连接无复位、写入选项");
        rejected=false;
        try{ProbeLink.Script("bad\n-c");}catch(InvalidDataException){rejected=true;}
        Check(rejected,"拒绝不合规的探针标识");
        var data=new ProbeData();
        rejected=false;
        try{
            for(int j=0;j<0x2E04;j+=4)data.ReadLine("0x"+(0x08000000+j).ToString("X8")+" : 00000000");
        }catch(InvalidDataException){rejected=true;}
        Check(!data.Verified && rejected,"拒绝不匹配的固件");
        data=new ProbeData();
        int n=0;
        long ms=-1;
        data.Frame=(when,value)=>{n++;ms=when;};
        data.Sample(25,41,8,80);data.Sample(25,42,8,105);
        Check(n==0,"中断跨越两次读取时丢弃这对数据");
        for(int j=0;j<4;j++)data.Sample(30,44,8,0xFFFFFFF0);
        for(int j=0;j<2;j++)data.Sample(25,44,8,9);
        Check(n==2 && ms==25,"重复帧不重复计数且允许主控毫秒时间回绕");
        rejected=false;
        try{data.Sample(25,44,9,34);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"编码器累计错误增加时中断 SWD 自检");
        var volts=new PwmEstimate(7.4m,12m);
        Check(volts.WholePercent==61 && volts.Mean(-61)==7.32m && volts.Mean(62)==7.44m,
                "换算对正反向对称，62% 超过 7.4 V");
        foreach(decimal supply in new[]{7.4m,6m})
            Check(new PwmEstimate(7.4m,supply).WholePercent==100,"同压或低压下最大占空比为 100%");
        Check(new PwmEstimate(99.99m,1000m).WholePercent==9,
                "9.999% 显示舍入不会将整数上限抬到 10%");
        Check(new PwmEstimate(7.2m,12m).WholePercent==60,"7.2 V 与 12 V 正好对应 60%");
        for(int bus=1;bus<=6000;bus+=7)for(int max=1;max<=6000;max+=13){
            var calc=new PwmEstimate(max/100m,bus/100m);
            decimal cap=calc.WholePercent;
            if(cap<0 || cap>100 || cap*bus>100*max || (cap<100 && (cap+1)*bus<=100*max))
                throw new Exception("占空比取整边界错误");
        }
        Check(true,"扫描电压组合，验证整数档不超限且为最大整档");
        Console.WriteLine(count+" tests passed.");
    }
}
