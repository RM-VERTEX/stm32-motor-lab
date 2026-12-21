using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// 真机枚举回归。只点自检页及刷新，不打开探针或连接 MCU。
static class ProbeCheck {
    [STAThread]
    static int Main(string[] args) {
        new Application();
        var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var station=asm.GetType("MotorLab.Station");
        var instance=Activator.CreateInstance(station,new object[]{new Window()});
        var root=(Grid)station.GetField("Root").GetValue(instance);
        foreach(string id in new[]{"Live","Refresh"}) ((Button)root.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var items=((ComboBox)root.FindName("Port")).Items.Cast<object>().Select(item=>item.ToString()).ToArray();
        bool found=items.Any(s=>s.IndexOf("ST-Link",StringComparison.OrdinalIgnoreCase)>=0);
        Console.WriteLine("MotorLab: COM={0}, ST-Link shown={1}, UI={2}",System.IO.Ports.SerialPort.GetPortNames().Length,
            found,found?"ST-Link":String.Join(", ",items));
        if(!found)return 1;
        if(args.Length==1)return 0;
        if(args[1]!="--read-isolated" || !Convert.ToString(((ComboBox)root.FindName("Port")).SelectedItem).StartsWith("ST-Link/V2"))return 2;
        // 仅在用户已确认动力物理断开时单独运行。绝不选择串口。
        ((TextBox)root.FindName("Rating")).Text="7.4";
        ((TextBox)root.FindName("Supply")).Text="12";
        var go=(Button)root.FindName("Go");
        var stop=(Button)root.FindName("Stop");
        var prompt=(TextBlock)root.FindName("Prompt");
        var counter=(TextBlock)root.FindName("Duty");
        go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(stop.IsEnabled || !prompt.Text.Contains("物理断开"))return 3;
        Console.WriteLine("PASS isolation confirmation required");
        ((CheckBox)root.FindName("Isolated")).IsChecked=true;
        go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var sw=Stopwatch.StartNew();
        var loop=new DispatcherFrame();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
        int frames=0;
        timer.Tick+=delegate{
            int.TryParse(counter.Text,out frames);
            if(frames>=60 || !stop.IsEnabled || sw.ElapsedMilliseconds>9500)loop.Continue=false;
        };
        timer.Start();Dispatcher.PushFrame(loop);timer.Stop();
        Console.WriteLine("Frames={0}, elapsed={1}ms. {2} / {3}",frames,sw.ElapsedMilliseconds,((TextBlock)root.FindName("Title")).Text,prompt.Text);
        try{
            if(frames<60)return 4;
            var image=new RenderTargetBitmap(1190,798,96,96,PixelFormats.Pbgra32);
            root.Measure(new Size(1190,798));root.Arrange(new Rect(0,0,1190,798));root.UpdateLayout();
            image.Render(root);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create("tests/stlink.png"))encoder.Save(file);
        }finally{if(stop.IsEnabled)stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        if(stop.IsEnabled)return 5;
        Console.WriteLine("PASS SWD read and stop");
        return 0;
    }
}
