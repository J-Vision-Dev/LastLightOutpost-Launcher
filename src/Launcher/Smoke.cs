#if UI_CHECK
using System.Windows;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Outpost;
public partial class MainWindow
{
    public int TestDemo(string folder){
        Directory.CreateDirectory(folder);
        var password=new Vault(folder);
        string code=Guid.NewGuid().ToString("N");
        password.Set("https://localhost",code);
        var saved=File.ReadAllBytes(Directory.GetFiles(folder,"access-*").Single());
        if(Encoding.UTF8.GetString(saved).Contains(code)||password.Get("https://localhost")!=code||password.Get("https://localhost:8443")!=null)throw new Exception();
        password.Forget("https://localhost");
        Console.WriteLine("PASS  DPAPI round trip, origin isolation and forget");
        using var server=local=new Demo(Path.Combine(folder,"demo-server"));
        engine=new Installer(Path.Combine(folder,"state"),network,true);
        string root=Path.Combine(folder,"game");
        for(int i=1;i<=3;i++){
            server.Select(i);
            latest=Task.Run(()=>network.Latest(BaseUrl+"/manifest.json",default)).GetAwaiter().GetResult();
            UpdateUI();
            if(ActionText.Text!=(i==1?"Install":"Update"))throw new Exception("Button label");
            var plan=engine.PlanFor(latest,root);
            Task.Run(()=>engine.Apply(plan)).GetAwaiter().GetResult();
            UpdateUI();if(ActionText.Text!="Play")throw new Exception("Play button");
            var info=new ProcessStartInfo(Path.Combine(root,"LastLight.exe")){CreateNoWindow=true,UseShellExecute=false};
            info.ArgumentList.Add("--smoke");
            using var game=Process.Start(info)!;
            if(!game.WaitForExit(15000)||game.ExitCode!=0)throw new Exception("Fake game failed");
            Console.WriteLine("PASS  Launcher demo "+latest.Game+" install, action label and game startup");
        }
        foreach(int w in new[]{1140,870,680,480}){
            var size=new Size(w,w<870?500:690);
            Width=size.Width;Height=size.Height;
            Measure(size);Arrange(new Rect(size));UpdateLayout();
            Layout(size.Width,size.Height);Surface.Measure(size);Surface.Arrange(new Rect(size));Surface.UpdateLayout();
            if(NotesPane.ActualWidth<290||Hero.ActualHeight<300||Primary.ActualWidth<200)throw new Exception("Layout "+w);
            var bitmap=new RenderTargetBitmap(w,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(Surface);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=Safe.Create(Path.Combine(folder,w+".png"));png.Save(file);
            Console.WriteLine("PASS  WPF measured and rendered at "+w+" logical pixels");
        }
        return 0;
    }
}
#endif
