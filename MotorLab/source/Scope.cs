using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MotorLab {
    // 用同一套角位移坐标显示演练、实测和文件，绝对角度表盘不做补圈。
    internal sealed class Scope : FrameworkElement {
        static SolidColorBrush ColorOf(string code) {
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+code));
            b.Freeze(); return b;
        }
        static readonly Brush Mint=ColorOf("61F3D8"), Silver=ColorOf("A2BBD8"), GridColor=ColorOf("2B4665");
        static readonly Pen Thin=new Pen(GridColor,1);
        public Motion Reading;
        public List<Sample> Points=new List<Sample>();
        public bool Full;
        static Point At(Point center,double r,double deg){
            double a=deg*Math.PI/180;
            return new Point(center.X+Math.Sin(a)*r,center.Y-Math.Cos(a)*r);
        }
        void Text(DrawingContext c,string s,double x,double y,double size,Brush color,bool bold=false,int align=0) {
            var fmt=new FormattedText(s,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI,Microsoft YaHei UI"),FontStyles.Normal,
                bold?FontWeights.DemiBold:FontWeights.Normal,FontStretches.Normal),size,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            c.DrawText(fmt,new Point(x-fmt.Width*(align+1)/2,y-fmt.Height/2));
        }
        protected override void OnRender(DrawingContext c) {
            double w=ActualWidth,h=ActualHeight;
            if(w<290 || h<80)return;
            double r=Math.Min(h/2-6,83);
            Point center=new Point(89,h/2);
            bool data=Reading!=null && Reading.Frames>0;
            double angle=data ? Reading.Count*360.0/Motion.Turn : 0;
            c.DrawEllipse(ColorOf("162F50"),new Pen(GridColor,2),center,r-6,r-6);
            for(int d=0;d<360;d+=5) {
                bool major=d%30==0;
                c.DrawLine(new Pen(major?Silver:ColorOf("57779A"),major?1.8:1),
                    At(center,r-(major?12:8),d),At(center,r-4,d));
            }
            if(data) {
                var arc=new StreamGeometry();
                using(var g=arc.Open()){
                    g.BeginFigure(At(center,r-1,0),false,false);
                    g.ArcTo(At(center,r-1,angle),new Size(r-1,r-1),0,angle>180,SweepDirection.Clockwise,true,false);
                }
                c.DrawGeometry(null,new Pen(Mint,3),arc);
                c.DrawEllipse(Mint,null,At(center,r-2,angle),5,5);
            }
            Text(c,data?angle.ToString("0.0")+"°":"—",89,h/2-7,24,Brushes.White,true);
            Text(c,"单圈角度",89,h/2+19,11.5,Silver);
            c.DrawLine(Thin,new Point(192,14),new Point(192,h-15));
            double x0=254,x1=w-11,y0=16,y1=h-28;
            int last=Points.Count-1,first=0;
            long end=last<0?0:Points[last].Ms, begin=last<0?0:Points[0].Ms;
            if(!Full){
                begin=Math.Max(0,end-8000);
                end=begin+8000;
                first=Math.Max(0,last-2000);
                while(first<last && Points[first].Ms<begin)first++;
            } else end=Math.Max(begin+1,end);
            double min=double.MaxValue,max=double.MinValue;
            for(int i=first;i<=last;i++){
                min=Math.Min(min,Points[i].Position);
                max=Math.Max(max,Points[i].Position);
            }
            if(last<0){min=0;max=0;}
            double step=Math.Max(10,Math.Ceiling((max-min)/30)*10);
            double middle=Math.Round((min+max)/2/step)*step;
            double top=middle+step*2;
            for(int i=0;i<=4;i++){
                double y=y0+(y1-y0)*i/4;
                c.DrawLine(Thin,new Point(x0,y),new Point(x1,y));
                Text(c,(top-i*step).ToString("0"),x0-8,y,11,Silver,false,1);
            }
            for(int i=0;i<=8;i++){
                double x=x0+(x1-x0)*i/8;
                c.DrawLine(Thin,new Point(x,y0),new Point(x,y1));
                if(i%2==0) Text(c,((begin- (Full && last>=0?Points[0].Ms:0)+(end-begin)*i/8.0)/1000).ToString("0.#")+"s",
                    x,y1+14,11,Silver,false,i==8?1:0);
            }
            if(last<0) {
                Text(c,"等待角度数据",(x0+x1)/2,(y0+y1)/2,13,Silver);
                return;
            }
            var curve=new StreamGeometry();
            var fill=new StreamGeometry();
            Point point=new Point();
            using(var g=curve.Open())using(var f=fill.Open()){
                for(int i=first;i<=last;i++){
                    var p=Points[i];
                    point=new Point(x0+(p.Ms-begin)*(x1-x0)/(end-begin),y0+(top-p.Position)*(y1-y0)/(4*step));
                    if(i==first) {
                        g.BeginFigure(point,false,false); f.BeginFigure(new Point(point.X,y1),true,true);
                    } else g.LineTo(point,true,false);
                    f.LineTo(point,true,false);
                }
                f.LineTo(new Point(point.X,y1),true,false);
            }
            c.DrawGeometry(new LinearGradientBrush(Color.FromArgb(50,97,243,216),Color.FromArgb(0,97,243,216),90),null,fill);
            c.DrawGeometry(null,new Pen(Mint,2){LineJoin=PenLineJoin.Round},curve);
            c.DrawEllipse(ColorOf("366E7D"),null,point,6,6);
            c.DrawEllipse(Mint,null,point,3.5,3.5);
        }
    }
}
