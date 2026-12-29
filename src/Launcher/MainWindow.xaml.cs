using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
namespace Outpost;

public record News(string Version,string Date,string Body);
public record Preferences(int Limit,int TestVersion,string? Prereq);
public partial class MainWindow:Window
{
    // LOCAL_FEED is a test build: the real launcher, but its release lies on this computer.
#if LOCAL_FEED
    const bool Try=true;const string Host="http://127.0.0.1:47862";
#else
    const bool Try=false;const string Host="";
#endif
    readonly bool demo;
    readonly string data,repo;
    readonly Transfer network;
    readonly Vault vault;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(160)};
    Installer engine=null!;
    Demo? local;
    Manifest? latest;
    List<News> news=[];
    Preferences prefs=new(0,1,null);
    string PrefsPath=>Path.Combine(data,"settings.json");
    string LatestPath=>Path.Combine(data,"latest.json");
    string NotesPath=>Path.Combine(data,"notes.json");
    string BaseUrl=>Try?Host:demo?local!.Url:"https://github.com/"+repo+"/releases/latest/download";
    string LocalSaves=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LastLight","Saved");
    CancellationTokenSource? job;
    volatile ProgressInfo? progress;
    bool busy,closing,updating,transfer;
    public MainWindow(Settings settings,bool preview=false){
        InitializeComponent();
        repo=settings.Repository;demo=repo=="OWNER/REPO";
        if(!demo)Safe.Repository(repo);
        data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Try?"LastLightLauncher-Try":demo?"LastLightLauncher-Demo":"LastLightLauncher");
        vault=new(data);network=new(demo||Try){Report=p=>progress=p};
        news=Embedded();
        SizeChanged+=(_,_)=>Layout();
        if(preview)return;
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Loaded+=async(_,_)=>{
            Layout();
            await Run(async token=>{
                engine=new Installer(data,network,demo||Try);
                if(File.Exists(PrefsPath))prefs=Safe.Read<Preferences>(PrefsPath);
                network.LimitMiB=prefs.Limit;
                if(demo)local=new Demo(Path.Combine(data,"demo-server"));
                else{
                    if(File.Exists(NotesPath))try{news=Safe.Read<List<News>>(NotesPath);}catch(JsonException){}
                    if(File.Exists(LatestPath))try{var m=Safe.Read<Manifest>(LatestPath);m.Check(Try);latest=m;}catch(Exception){}
                }
                UpdateUI();Upgrade.Ready();
                await Check(token,false);
            });
        };
        timer.Tick+=(_,_)=>ShowProgress();
        Closing+=(_,e)=>{
            if(!busy||updating)return;
            e.Cancel=true;closing=true;job?.Cancel();Status.Text="Finishing safely…";
        };
        Closed+=(_,_)=>{timer.Stop();network.Dispose();local?.Dispose();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.F5&&!busy)Refresh_Click(this,new());};
    }
    void Layout()=>Layout(ActualWidth,ActualHeight);
    void Layout(double width,double height){
        bool compact=width<870;
        Page.Margin=compact?new(22,10,22,22):new(44,20,36,36);
        Page.Height=compact?Math.Clamp(height-80,385,465)+445:Math.Max(480,height-110);
        NotesWidth.Width=new GridLength(compact?0:Math.Clamp(width*.35,330,485));
        Grid.SetColumn(NotesPane,compact?0:1);Grid.SetRow(NotesPane,compact?1:0);
        Grid.SetRowSpan(NotesPane,compact?1:2);Grid.SetRowSpan(Hero,compact?1:2);
        NotesPane.Height=compact?445:double.NaN;
        Hero.Margin=compact?new(0,10,0,20):new(2,0,36,0);
        Connection.Visibility=width<600?Visibility.Collapsed:Visibility.Visible;
        Brand.Visibility=width<535?Visibility.Collapsed:Visibility.Visible;
    }
    public void Render(string path){
        Installed.Text="—";Latest.Text="v0.0.1";Status.Text="Local test game  •  16.2 MiB  •  Change version in Settings";
        DrawNews();
        var size=new Size(1140,710);
        Page.Height=600;
        Surface.Measure(size);Surface.Arrange(new Rect(size));Surface.UpdateLayout();
        var image=new RenderTargetBitmap(1140,710,96,96,PixelFormats.Pbgra32);
        image.Render(Surface);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using var output=Safe.Create(Path.GetFullPath(path));png.Save(output);
    }
    static List<News> Embedded(){
        using var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("notes.md")!);
        var parts=Regex.Split(reader.ReadToEnd(),@"(?m)^## Unreal ");
        return parts.Skip(1).Select(part=>{
            var lines=part.Split('\n',2);
            var header=lines[0].Trim().Split(" - ",2);
            return new News(header[0],header[1],lines[1].Trim());
        }).ToList();
    }
    public static string Units(long n)=>n>=1073741824?$"{n/1073741824d:N2} GiB":n>=1048576?$"{n/1048576d:N1} MiB":n>=1024?$"{n/1024d:N1} KiB":$"{n} B";
    void DrawNews(){
        Notes.Children.Clear();ReleaseCount.Text=news.Count==1?"1 release":news.Count+" releases";
        var orange=(Brush)Resources["Orange"];
        var soft=(Brush)Resources["Soft"];
        var current=engine?.Installed?.Game.Game;
        foreach(var release in news){
            var line=new DockPanel {Margin=new(0,15,0,10)};
            var date=new TextBlock{Text=release.Date,FontSize=12,Foreground=soft,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(date,Dock.Right);line.Children.Add(date);
            var title=new WrapPanel();
            title.Children.Add(new TextBlock{Text="v"+release.Version,FontSize=20,FontWeight=FontWeights.SemiBold});
            if(!demo && Version.TryParse(release.Version,out var ver)&&(current==null||ver>Version.Parse(current)))
                title.Children.Add(new Border{Background=new SolidColorBrush(Color.FromArgb(44,248,104,60)),CornerRadius=new(4),Margin=new(10,4,0,3),Padding=new(6,2,6,2),
                    Child=new TextBlock{Text="NEW",FontSize=10,FontWeight=FontWeights.Bold,Foreground=orange}});
            line.Children.Add(title);Notes.Children.Add(line);
            foreach(var raw in release.Body.Split('\n')){
                var text=raw.Trim();if(text=="")continue;
                bool head=text.StartsWith("**")||text.StartsWith('#');
                bool bullet=text.StartsWith("- ")||text.StartsWith("* ");
                var row=new DockPanel{Margin=new(0,head?11:2,0,head?4:5)};
                if(bullet)row.Children.Add(new TextBlock{Text="•",FontSize=15,Width=17,Foreground=orange});
                var body=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=head?14:14,LineHeight=21,
                    Text=(bullet?text[2..]:text).TrimStart('#').Replace("**","").Trim(),
                    Foreground=head?orange:bullet?new SolidColorBrush(Color.FromRgb(219,227,219)):Brushes.FloralWhite,
                    FontWeight=head?FontWeights.SemiBold:FontWeights.Normal};
                row.Children.Add(body);Notes.Children.Add(row);
            }
            Notes.Children.Add(new Border{Height=1,Background=new SolidColorBrush(Color.FromArgb(55,255,255,255)),Margin=new(0,16,0,0)});
        }
    }
    void ShowProgress(){
        var p=progress;if(!busy||p==null)return;
        Bar.Visibility=Visibility.Visible;Bar.IsIndeterminate=p.Total==0;
        double ratio=p.Total==0?0:Math.Clamp(p.Done*100d/p.Total,0,100);Bar.Value=ratio;
        Status.Text=p.Step+(p.Total>0?$"   {ratio:N0}%":"…");
        if(p.Rate>0){
            var seconds=Math.Max(0,(p.Total-p.Done)/p.Rate);
            Status.Text+=$"   •   {Units((long)p.Rate)}/s   •   {(seconds>60?Math.Ceiling(seconds/60)+" min":Math.Ceiling(seconds)+" s")} left";
        }
    }
    void UpdateUI(string? message=null){
        if(engine==null)return;
        var have=engine.Installed;var pending=engine.PendingJob;
        Installed.Text=have==null?"—":"v"+have.Game.Game;
        Latest.Text=latest==null?"—":"v"+latest.Game;
        bool update=have!=null&&latest!=null&&Version.Parse(latest.Game)>Version.Parse(have.Game.Game);
        string action=busy?(transfer?"Pause":"Checking…"):pending!=null?"Resume":have==null?"Install":update?"Update":"Play";
        ActionText.Text=action;Symbol.Text=action switch{"Play"=>"\uE768","Pause"=>"\uE769","Checking…"=>"\uE72C",_=>"\uE896"};
        Primary.IsEnabled=busy?transfer:latest!=null||have!=null||pending!=null;
        Manage.IsEnabled=Options.IsEnabled=Refresh.IsEnabled=!busy;
        PlayOld.Visibility=!busy&&have!=null&&(pending!=null||update)?Visibility.Visible:Visibility.Collapsed;
        if(!busy){
            Bar.Visibility=Visibility.Collapsed;
            Status.Text=message??(pending!=null?"Paused. Verified parts are saved.":update?"An update is available.":have!=null?"Ready to play.":latest==null?"No release available. Check your connection and press F5.":
            $"{(demo?"Local test game":"Game size")}  •  {Units(latest.Files.Sum(f=>f.Size))}"+(demo?"  •  Change version in Settings":""));
            DrawNews();
        }
    }
    async Task Run(Func<CancellationToken,Task> work,bool downloading=false){
        if(busy)return;
        busy=true;transfer=downloading;job=new();progress=null;timer.Start();UpdateUI();
        string? message=null;
        try{await work(job.Token);}
        catch(OperationCanceledException)when(job.IsCancellationRequested){message="Paused. Resume when you are ready.";}
        catch(Exception e){if(!closing)ShowError(e);message="Action stopped. Try again when ready.";}
        finally{
            busy=false;transfer=false;timer.Stop();job.Dispose();job=null;
            if(engine==null||closing)Close();else UpdateUI(message);
        }
    }
    async Task Check(CancellationToken token,bool force){
        Connection.Text="Checking…";
        if(demo){
            var version=engine.PendingJob==null?prefs.TestVersion:Version.Parse(engine.PendingJob.Game.Game).Build;
            await Task.Run(()=>local!.Select(version),token);
            latest=await network.Latest(BaseUrl+"/manifest.json",token);
            Connection.Text="Local demo";Dot.Fill=Brushes.PaleGreen;return;
        }
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            latest=await network.Latest(BaseUrl+"/manifest.json",timeout.Token);
            Safe.Write(LatestPath,latest);
            Connection.Text="Online";Dot.Fill=Brushes.PaleGreen;
        }catch(Exception e)when(e is HttpRequestException or OperationCanceledException or IOException){
            Connection.Text="Offline";Dot.Fill=(Brush)Resources["Orange"];
            if(force||latest==null&&engine.Installed==null)throw;
            return;
        }
        if(Version.Parse(latest.Launcher.Version)>Version.Parse(Safe.VersionOf(Environment.ProcessPath!))&&
           Confirm("Launcher update","Version "+latest.Launcher.Version+" is ready. The launcher will restart after checking the download.","Restart and update")){
            updating=true;
            try{
                if(await Upgrade.Try(network,latest,BaseUrl+"/"+Manifest.Exe,Program.Unlock,Program.Lock,token)){closing=true;return;}
            }finally{updating=false;}
        }
        if(!force&&File.Exists(NotesPath)&&DateTime.UtcNow-File.GetLastWriteTimeUtc(NotesPath)<TimeSpan.FromHours(1)&&news.Any(n=>n.Version==latest.Game))return;
        try{
            List<News> items=[];
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            for(int page=1;;page++){
                var json=await network.Text($"https://api.github.com/repos/{repo}/releases?per_page=100&page={page}",timeout.Token);
                using var doc=JsonDocument.Parse(json);
                foreach(var release in doc.RootElement.EnumerateArray()){
                    if(release.GetProperty("draft").GetBoolean()||release.GetProperty("prerelease").GetBoolean())continue;
                    string v=release.GetProperty("tag_name").GetString()!.TrimStart('v');
                    if(Version.TryParse(v,out _))items.Add(new(v,release.GetProperty("published_at").GetDateTime().ToString("d MMM yyyy"),release.GetProperty("body").GetString()??""));
                }
                if(doc.RootElement.GetArrayLength()<100)break;
            }
            if(items.Count>0){
                news=items.Concat(Embedded()).DistinctBy(n=>Version.Parse(n.Version).ToString(2)+(Version.Parse(n.Version).Build>0?"."+Version.Parse(n.Version).Build:"")).OrderByDescending(n=>Version.Parse(n.Version)).ToList();
                Safe.Write(NotesPath,news);
            }
        }catch(Exception e)when(e is HttpRequestException or OperationCanceledException or JsonException){Connection.Text="Cached notes";}
    }
    async void Refresh_Click(object s,RoutedEventArgs e)=>await Run(t=>Check(t,true));
    void Minimize_Click(object s,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void Close_Click(object s,RoutedEventArgs e)=>Close();
}
