using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Threading;
using System.Reflection;

[assembly:AssemblyTitle("电机标定台")]
[assembly:AssemblyProduct("MotorLab")]
[assembly:AssemblyVersion("1.1.6.0")]

namespace MotorLab {
    static class App {
        [STAThread]
        public static int Main(string[] args) {
            Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            var app=new Application();
            var work=SystemParameters.WorkArea;
            var w=new Window {
                Title="电机标定台    /    MotorLab  1.1.6",
                Width=Math.Min(1220,work.Width), Height=Math.Min(840,work.Height),
                MinWidth=Math.Min(860,work.Width), MinHeight=Math.Min(610,work.Height),
                WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.White
            };
            var station=new Station(w);
            var root=station.Root;
            var view=new Viewbox {Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,Child=root};
            var host=new Grid();
            host.Children.Add(view);
            w.Content=host;
            host.SizeChanged+=delegate {
                double z=Math.Max(1,Math.Max(1140/host.ActualWidth,784/host.ActualHeight));
                if(!double.IsInfinity(z)){
                    root.Width=host.ActualWidth*z; root.Height=host.ActualHeight*z;
                }
            };
            w.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Escape) {station.Cancel(); e.Handled=true;}
            };
            w.Closed+=delegate{station.Disconnect();};
#if CHECK
            return station.QuickCheck(args);
#else
            return app.Run(w);
#endif
        }
    }
}
