using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.IO;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var version=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"version.txt")).Trim();
        var window=new Window {
            Title="Last Light Outpost  /  Test game "+version, Width=480, Height=246,
            Background=new SolidColorBrush(Color.FromRgb(13,27,24)), WindowStartupLocation=WindowStartupLocation.CenterScreen,
            Content=new TextBlock {Text="LAST LIGHT OUTPOST\nTest build   /   "+version,
                Foreground=Brushes.FloralWhite,FontSize=25,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center}
        };
        if(args.Length==1 && args[0]=="--hold"){System.Threading.Thread.Sleep(3000);return 0;}
        if(args.Length==1 && args[0]=="--smoke"){
            Version v;
            var handle=new WindowInteropHelper(window).EnsureHandle();
            window.Close();
            return handle!=IntPtr.Zero && Version.TryParse(version,out v)?0:1;
        }
        return new Application().Run(window);
    }
}
