using System;
using System.IO;
using System.Text;
using System.IO.Ports;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Globalization;
using System.Threading;

namespace MotorLab {
static class Bridge {
    static JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=32000000};
    static AngleLink link;
    static long id;
    static readonly object gate=new object();
    static void Send(object payload){
        lock(gate){Console.WriteLine(json.Serialize(payload));Console.Out.Flush();}
    }
    public class Request {
        public long id;
        public string op,text,port;
        public int sign,dir,scenario,baud,address;
        public bool listen,isolated;
        public decimal first,step;
    }
    static void Stop(){
        Interlocked.Exchange(ref id,-1);
        var old=link;link=null;if(old!=null)old.Stop();
    }
    static void Run(Request r){
        long token=r.id;
        int sign=r.sign==1?1:-1;
        switch(r.op){
        case "stop":Stop();return;
        case "ports":Send(new{token,ports=SerialPort.GetPortNames()});return;
        case "save":
            using(var dialog=new SaveFileDialog()){
                dialog.Filter=r.dir==1?"CSV|*.csv":"TXT|*.txt";
                dialog.FileName="MotorLab-"+DateTime.Now.ToString("yyyyMMdd-HHmmss");
                if(dialog.ShowDialog()==DialogResult.OK){
                    File.WriteAllText(dialog.FileName,r.text,Encoding.UTF8);
                    Send(new{token,saved=true});
                }
            }return;
        case "demo":case "analyze":{
            Recording rec;
            string csv=r.text;
            if(r.op=="demo"){
                if(r.step<0.1m || r.step>100)throw new Exception("步长范围 0.1–100");
                var s=new Simulation(r.dir,sign,r.first,r.step,r.scenario);
                var sb=new StringBuilder("ms,angleCount,pwmPercent,source\r\n");
                bool more;int n=0;
                do{
                    if(++n==24 && r.scenario==1)throw new IOException("模拟断线，演练已中止");
                    more=s.Tick();
                    sb.AppendFormat(CultureInfo.InvariantCulture,"{0},{1},{2},DEMO\r\n",s.Scan.Track.Ms,s.Angle,s.Pwm);
                }while(more);
                csv=sb.ToString();
            }
            rec=Recording.Read(new StringReader(csv),sign);
            var scan=rec.Result;
            Send(new{token,trials=scan.Trials,min=scan.Minimum,failed=scan.Unconfirmed,dir=scan.Direction,samples=rec.Samples,demo=rec.IsDemo});return;
        }
        case "speed": case "hand":{
            Stop();
            bool speed=r.op=="speed";
            if(!speed&&!r.isolated)throw new Exception("请先断开电机动力并确认");
            if(speed || r.port=="SWD")link=new ProbeLink();
            else{
                if(Array.IndexOf(SerialPort.GetPortNames(),r.port)<0 || (r.baud!=9600&&r.baud!=115200)||r.address<0||r.address>254)throw new Exception("检查串口和地址");
                link=new SensorLink(r.port,r.baud,(byte)r.address,r.listen);
            }
            Interlocked.Exchange(ref id,token);
            var current=link;
            var hand=new HandCheck(sign);
            current.Failure=msg=>{if(Interlocked.CompareExchange(ref id,-1,token)==token){current.Stop();Send(new{token,error=msg});}};
            if(speed)((ProbeLink)link).Diagnostic=(ms,rpm,valid,pwm,state,gap,angle,errors,seq,raw)=>{
                if(Interlocked.Read(ref id)==token)Send(new{token,ms,rpm,valid,pwm,state,gap,angle,errors,seq,raw});
            };
            else current.Frame=(ms,count)=>{
                if(Interlocked.Read(ref id)!=token)return;
                try{
                    hand.Add(ms,count);
                    Send(new{token,ms,count,deg=hand.Track.Degrees,forward=hand.Forward,reverse=hand.Reverse,wrong=hand.OrderMismatch});
                }catch(Exception ex){current.Failure(ex.Message);}
            };
            link.Start();return;
        }
        default:throw new Exception("未知操作");
        }
    }
    [STAThread] static void Main(){
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        string line;
        while((line=Console.ReadLine())!=null){
            Request r=null;
            try{r=new JavaScriptSerializer{MaxJsonLength=32000000}.Deserialize<Request>(line);Run(r);}
            catch(Exception ex){Send(new{token=r==null?0:r.id,error=ex.Message});}
        }
        Stop();
    }
}
}
