using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO;
using System.Diagnostics;
using System.Net.Http;
using Microsoft.Win32;
namespace Outpost;

public partial class MainWindow
{
    static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,10),FontSize=14};
    static ComboBox Choices(string[] items,int index)=>new(){ItemsSource=items,SelectedIndex=index,FontSize=15,Padding=new(7),Margin=new(0,0,0,13)};
    (Window,StackPanel) Dialog(string title,string text){
        var box=new StackPanel{Margin=new(24)};
        box.Children.Add(new TextBlock{Text=title,FontSize=22,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,14)});
        if(text!="")box.Children.Add(Label(text));
        var win=new Window{Owner=this,Title=title,Width=Math.Min(450,SystemParameters.WorkArea.Width),MaxHeight=SystemParameters.WorkArea.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            Foreground=Foreground,Background=new SolidColorBrush(Color.FromRgb(17,30,27)),Content=new ScrollViewer{Content=box,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        return(win,box);
    }
    Button Btn(string label,Action action,bool main=false){
        var b=new Button{Style=(Style)Resources[typeof(Button)],Content=label,FontSize=14,Margin=new(0,5,6,0),Padding=new(13,9,13,9),
            Background=main?Primary.Background:new SolidColorBrush(Color.FromRgb(47,64,59))};
        b.Click+=(_,_)=>action();return b;
    }
    bool Ask(Window win,StackPanel box,string yes){
        var actions=new WrapPanel{Margin=new(0,12,0,0)};
        var ok=Btn(yes,()=>win.DialogResult=true,true);ok.IsDefault=true;
        var cancel=Btn("Cancel",()=>win.DialogResult=false);cancel.IsCancel=true;
        actions.Children.Add(ok);actions.Children.Add(cancel);box.Children.Add(actions);
        return win.ShowDialog()==true;
    }
    bool Confirm(string title,string text,string yes){var (win,box)=Dialog(title,text);return Ask(win,box,yes);}
    void ShowError(Exception e){
        string text=e switch{
            SpaceError or AccessDenied or InvalidOperationException=>e.Message,
            IOException io when (io.HResult&65535) is 112 or 39=>"The drive is full. Free up space, then press Resume.",
            InvalidDataException=>"A file, path or download failed its safety check. Try again or ask the host to check the release.",
            HttpRequestException or OperationCanceledException=>"The server could not be reached. Check your connection, then try again.",
            UnauthorizedAccessException=>"Windows blocked access. Choose a folder you can write to or close the program using the files.",
            IOException=>"Check that the drive is connected, the destination is empty for a new install, and no game files are open.",
            _=>"The action could not finish. Close the game and try again."
        };
        string details=$"Last Light Outpost {Safe.VersionOf(Environment.ProcessPath!)}\n{e.GetType().Name} 0x{e.HResult:X8}\nGame {latest?.Game??"unknown"}";
        var (win,box)=Dialog("Action stopped",text);
        box.Children.Add(Btn("Copy details",()=>{try{Clipboard.SetText(details);}catch{box.Children.Add(Label(details));}}));
        box.Children.Add(Btn("Close",()=>win.Close(),true));win.ShowDialog();
    }
    bool Access(string source){
        var origin=new Uri(source).GetLeftPart(UriPartial.Authority);
        var (win,box)=Dialog("Enter access code","Only use the address from your invitation. Windows will protect the code for this server.\n\n"+origin);
        var user=new TextBox{Padding=new(8),Margin=new(0,0,0,10)};
        var pass=new PasswordBox{Padding=new(8)};
        box.Children.Add(Label("User name"));box.Children.Add(user);
        box.Children.Add(Label("Access code"));box.Children.Add(pass);
        win.Loaded+=(_,_)=>user.Focus();
        if(!Ask(win,box,"Continue")||user.Text.Length==0||user.Text.Contains(':')||pass.Password.Length==0)return false;
        vault.Forget(origin);vault.Set(origin,user.Text+":"+pass.Password);pass.Clear();return true;
    }
    async void Settings_Click(object s,RoutedEventArgs e){
        if(busy)return;
        var (win,box)=Dialog("Settings","Launcher v"+Safe.VersionOf(Environment.ProcessPath!));
        int[] limits=[0,1,2,5,10,20,50];
        var speed=Choices(limits.Select(n=>n==0?"Unlimited":n+" MiB/s").ToArray(),Math.Max(0,Array.IndexOf(limits,prefs.Limit)));
        box.Children.Add(Label("Download speed"));box.Children.Add(speed);
        var version=Choices(["0.0.1","0.0.2","0.0.3"],prefs.TestVersion-1);
        if(demo){
            box.Children.Add(Label("Local test version. Choose a higher version to try an update. Patch notes show the real game's history."));
            box.Children.Add(version);version.IsEnabled=engine.PendingJob==null;
        }else if(latest!=null){
            box.Children.Add(Btn("Forget access codes",()=>{
                foreach(var source in latest.Sources)vault.Forget(new Uri(source).GetLeftPart(UriPartial.Authority));
                win.Close();
            }));
        }
        if(!Ask(win,box,"Save"))return;
        await Run(async t=>{
            prefs=prefs with{Limit=limits[speed.SelectedIndex],TestVersion=version.SelectedIndex+1};
            Safe.Write(PrefsPath,prefs);network.LimitMiB=prefs.Limit;
            if(demo)await Check(t,true);
        });
    }
    string? PickFolder(bool move){
        var (win,box)=Dialog(move?"Move the game":"Install location",move?
            "Only game files will move. Saves stay where they are. The game may look for a new save in the new folder.":"Choose a new or empty folder for the game.");
        var path=new TextBox{Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Games",demo?"Last Light Outpost Demo":"Last Light Outpost"),Padding=new(7),TextWrapping=TextWrapping.Wrap};
        box.Children.Add(path);
        box.Children.Add(Btn("Browse…",()=>{
            var chooser=new OpenFolderDialog{Title="Choose a new or empty folder"};
            if(chooser.ShowDialog(win)==true)path.Text=chooser.FolderName;
        }));
        return Ask(win,box,"Check space")?path.Text:null;
    }
    async void Primary_Click(object s,RoutedEventArgs e){
        if(busy){job?.Cancel();return;}
        if(ActionText.Text=="Play"){Play_Click(s,e);return;}
        var pending=engine.PendingJob;
        var game=pending?.Game??latest;
        if(game==null)return;
        if(demo)game=game with{Sources=[local!.Url]};
        else if(latest!=null)game=game with{Sources=latest.Sources};
        var folder=pending?.Root??engine.Installed?.Root??PickFolder(false);
        if(folder!=null)await Download(game,folder,pending!=null?"Resume":ActionText.Text);
    }
    async Task Download(Manifest game,string folder,string action){
        await Run(async token=>{
            bool asked=false;
            while(true){
                var plan=await Task.Run(()=>engine.PlanFor(game,folder,token),token);
                if(plan.Free<plan.Required)throw new SpaceError();
                if(!asked){
                    var msg=$"{folder}\n\nGame size     {Units(game.Files.Sum(f=>f.Size))}\nDownload     {Units(plan.DownloadSize)}\nSpace needed now     {Units(plan.Required)}\nFree space     {Units(plan.Free)}\n\nSaves stay in place.";
                    if(action=="Repair"&&plan.Changed.Length==0){Confirm("Everything checks out","No files need repair. Saves are unchanged.","Done");return;}
                    if(!Confirm(action+" v"+game.Game,msg,action))return;
                }
                if(!demo&&!asked&&plan.DownloadSize>0&&game.Sources.Length==1&&vault.Get(new Uri(game.Sources[0]).GetLeftPart(UriPartial.Authority))==null){
                    if(!Access(game.Sources[0]))return;
                    asked=true;
                }
                try{await Task.Run(()=>engine.Apply(plan,token),token);break;}
                catch(AccessDenied)when(!demo){
                    if(asked&&!Confirm("Access code refused",new AccessDenied().Message,"Try again"))return;
                    var source=game.Sources.FirstOrDefault(s=>vault.Get(new Uri(s).GetLeftPart(UriPartial.Authority))==null)??game.Sources[0];
                    if(!Access(source))return;
                    asked=true;
                }
            }
        },true);
    }
    async void Play_Click(object s,RoutedEventArgs e){
        if(busy||engine.Installed is not {} have)return;
        await Run(async token=>{
            Installer.Idle();
            var m=have.Game;
            var root=Safe.GameRoot(have.Root);
            if(m.Prerequisites is string setup && !demo){
                var file=m.Files.Single(f=>f.Path.Equals(setup,StringComparison.OrdinalIgnoreCase));
                if(prefs.Prereq!=file.Sha256){
                    var path=Safe.At(root,setup);
                    bool installed=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64","Installed",0) is 1 &&
                        File.Exists(Path.Combine(Environment.SystemDirectory,"XINPUT1_3.dll"));
                    if(!installed&&Confirm("Game components","Unreal may need Microsoft components to start. Windows may ask for permission to run the included setup.","Run setup")){
                        if(!Safe.Matches(path,file.Size,file.Sha256))throw new InvalidDataException();
                        using var proc=Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=root})!;
                        await proc.WaitForExitAsync();
                        if(proc.ExitCode is not (0 or 3010))throw new IOException("Setup did not finish.");
                        prefs=prefs with{Prereq=file.Sha256};Safe.Write(PrefsPath,prefs);
                    }
                }
            }
            var start=Safe.At(root,m.Start);
            var expected=m.Files.Single(f=>f.Path.Equals(m.Start,StringComparison.OrdinalIgnoreCase));
            if(!Safe.Matches(start,expected.Size,expected.Sha256))throw new InvalidOperationException("The start file needs repair. Open the three-dot menu and choose Check and repair.");
            Process.Start(new ProcessStartInfo(start){WorkingDirectory=root,UseShellExecute=false})?.Dispose();
        });
    }
    static void OpenFolder(string path){
        if(!Directory.Exists(path))throw new InvalidOperationException("The folder does not exist yet. Start the game and save first.");
        Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();
    }
    async void Manage_Click(object s,RoutedEventArgs e){
        if(busy)return;
        var have=engine.Installed;
        var (win,box)=Dialog("Manage game",have?.Root??"Install the game to unlock repair, move and uninstall.");
        string? selected=null;
        void Add(string name)=>box.Children.Add(Btn(name,()=>{selected=name;win.Close();}));
        if(engine.PendingJob!=null)Add("Cancel pending download");
        if(have!=null){
            if(engine.PendingJob==null)Add("Check and repair");
            Add("Open game folder");Add("Open saves folder");
            if(engine.PendingJob==null)Add("Move game");
            Add("Uninstall");
        }
        Add("Settings");
        win.ShowDialog();
        try{
            switch(selected){
                case "Settings": Settings_Click(this,new());break;
                case "Cancel pending download":
                    if(Confirm("Cancel download?","This removes staged downloads. The installed game and saves stay in place.","Cancel download"))
                        await Run(t=>Task.Run(engine.Cancel,t));
                    break;
                case "Open game folder":OpenFolder(have!.Root);break;
                case "Open saves folder":
                    var paths=new[]{have!.Root}.Concat(have.Previous).Select(root=>Path.Combine(root,"LastLight","Saved"));
                    if(!demo)paths=paths.Append(LocalSaves);
                    var folders=paths.Where(Directory.Exists).Distinct().ToList();
                    if(folders.Count==0)throw new InvalidOperationException("There are no saves yet. Start the game and save first.");
                    foreach(var p in folders)OpenFolder(p);
                    break;
                case "Check and repair":
                    if(Confirm("Check and repair?","Files are checked before any downloads. Your saves stay in place.","Check files")){
                        var repair=have!.Game;
                        if(demo)repair=repair with{Sources=[local!.Url]};
                        else if(latest!=null)repair=repair with{Sources=latest.Sources};
                        await Download(repair,have.Root,"Repair");
                    }
                    break;
                case "Move game":
                    var path=PickFolder(true);
                    if(path!=null)await Download(have!.Game,path,"Move");
                    break;
                case "Uninstall":
                    if(Confirm("Uninstall the game?","Only files installed by this launcher will be removed. Your saves and other files stay in place.","Uninstall"))
                        await Run(t=>Task.Run(engine.Uninstall,t));
                    break;
            }
        }catch(Exception ex){ShowError(ex);}
    }
}
