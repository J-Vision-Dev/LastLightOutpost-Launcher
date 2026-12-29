using Outpost;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal class Program
{
    static int count;
    static void Assert(bool ok,string name){
        if(!ok)throw new Exception("FAIL "+name);
        Console.WriteLine($"PASS {++count:00}  {name}");
    }
    static async Task Refused<T>(Func<Task> action,string name)where T:Exception{
        try{await action();}catch(T){Assert(true,name);return;}throw new Exception("FAIL "+name);
    }
    static void RandomFile(string path,int mb){
        using var output=Safe.Create(path);byte[] block=new byte[1048576];
        for(int i=0;i<mb;i++){RandomNumberGenerator.Fill(block);output.Write(block);}
    }
    static int StartFake(string root){
        var info=new ProcessStartInfo(Path.Combine(root,"LastLight.exe")){UseShellExecute=false,CreateNoWindow=true};
        info.ArgumentList.Add("--smoke");
        using var p=Process.Start(info)!;if(!p.WaitForExit(20000))throw new TimeoutException();
        return p.ExitCode;
    }
    static async Task Main(string[] args){
        if(args[0]=="crash"){
            using var socket=new Transfer(true);
            socket.Key=new Locker(args[3]);
            var inst=new Installer(args[1],socket,true);
            inst.SwapStep=i=>{if(i==3)Environment.Exit(71);};
            await inst.Apply(inst.PlanFor(Pack.Load(args[2],true),inst.Installed!.Root));return;
        }
        if(args[0]=="feed"){    // hands out one prepared release to a launcher built with LOCAL_FEED
            using var feed=new Server(47862){Release=Path.GetFullPath(args[1]),Nas=Path.GetFullPath(args.Length>3?args[3]:args[1])};
            Console.WriteLine("Serving "+feed.Url);await Task.Delay(TimeSpan.FromMinutes(args.Length>2?int.Parse(args[2]):60));return;
        }
        bool serve=args[0]=="serve";
        string work=Path.GetFullPath(args[1]);
        Directory.CreateDirectory(work);
        using var server=new Server(serve?47862:0);
        string nas=server.Nas=Path.Combine(work,"nas");
        var launcher=Path.GetFullPath(args[3]);
        if(args[0]=="upgrade"){
            server.Release=work;
            var github=Path.Combine(work,"github");Directory.CreateDirectory(github);
            File.Copy(launcher,Path.Combine(github,Manifest.Exe));
            var old=Path.Combine(work,Manifest.Exe);
            File.Copy(args[2],old);
            var info=new ProcessStartInfo(old){UseShellExecute=false,CreateNoWindow=true};
            info.Environment["TEST_URL"]=server.Url;
            using var p=Process.Start(info)!;p.WaitForExit(50000);
            for(int i=0;i<100&&!File.Exists(Path.Combine(work,"restarted.txt"));i++)await Task.Delay(100);
            Assert(p.HasExited&&p.ExitCode==0&&Safe.Hash(old)==Safe.Hash(launcher)&&File.Exists(Path.Combine(work,"restarted.txt")),"Running launcher replaced and restarted with verified newer EXE");
            return;
        }
        var code=Locker.NewCode();var key=new Locker(code);
        string game=Path.Combine(work,"Windows");
        string data=Path.Combine(work,"state");
        string root=Path.Combine(work,"Café und Grün","test game");
        string save=Path.Combine(root,"LastLight","Saved","slot.sav");
        string big="LastLight/Content/Paks/map.ucas";
        string nested=string.Join('/',Enumerable.Repeat("Very long folder name 12345678901234567890",6))+"/file.ü";
        string FileAt(string name)=>Path.Combine(game,name);
        string Release(int i)=>Path.Combine(work,"v0.0."+i);
        if(!File.Exists(Path.Combine(Release(3),"github","manifest.json"))){
            Directory.CreateDirectory(game);
            File.Copy(args[2],FileAt("LastLight.exe"));
            RandomFile(FileAt(big),serve?4:145);
            RandomFile(FileAt(nested),1);
            RandomFile(FileAt("unchanged.pak"),2);
            foreach(var f in new[]{"LastLight/Saved/a.sav","logs/test.txt","Crashes/mem.bin","test.pdb","test.log","empty.bin"})RandomFile(FileAt(f),0);
            var notes=Path.Combine(work,"sample.md");
            for(int i=1;i<=3;i++){
                var v="0.0."+i;
                File.WriteAllText(FileAt("version.txt"),v);
                File.WriteAllText(notes,"## Test build "+v+"\n\n**New**\n- Test game "+v+" is available on this computer.");
                if(i>1){using var fs=File.OpenWrite(FileAt(big));fs.Position=fs.Length-1;fs.WriteByte((byte)i);}
                var m=Pack.Prepare(game,v,notes,[server.Url+"/files-1"],launcher,Release(i),key,true);
                Assert(m.Files.Length==6&&m.Files.All(f=>!Safe.Skip(f.Path))&&m.Files.SelectMany(f=>f.Parts).All(p=>p.Size<=Manifest.MaxPart),"Prepare "+v+" excludes saves, logs, dumps and symbols");
                int copied=Pack.Copy(Release(i),nas,key,true);
                Assert(copied>0&&Pack.Copy(Release(i),nas,key,true)==0,"Verify, incremental copy and read-back "+v);
            }
        }
        server.Release=Release(1);
        if(serve){
            Console.WriteLine("Local test server. Press 1, 2 or 3 to change versions, Q to stop.");
            while(true){
                var pressed=Console.ReadKey(true).KeyChar;
                if(pressed is 'q' or 'Q')return;
                if(pressed is >= '1' and <= '3'){server.Release=Release(pressed-'0');Console.WriteLine("Serving 0.0."+pressed);}
            }
        }
        using var net=new Transfer(true);
        var plainText=File.ReadAllBytes(FileAt("version.txt"));
        Assert(Directory.EnumerateFiles(nas,"*",SearchOption.AllDirectories).All(f=>File.ReadAllBytes(f).AsSpan().IndexOf(plainText)<0||new FileInfo(f).Length>100)
            &&!File.ReadAllText(Path.Combine(Release(1),"github","manifest.json")).Contains(code[..9])
            &&key.Fits(new Locker(" "+code.ToLowerInvariant().Replace("-"," ")).Info)&&!new Locker(Locker.NewCode()).Fits(key.Info),"Parts are locked, the code is nowhere, typing it small or without dashes works");
        await Refused<AccessDenied>(()=>Task.Run(()=>Pack.Verify(Release(1),new Locker(Locker.NewCode()),true)),"The release tool notices a wrong code");
        await Refused<InvalidDataException>(()=>Task.Run(()=>(Pack.Load(Release(1),true) with{Lock=null}).Check()),"A real release without a lock is refused");
        var m1=await net.Latest(server.Url+"/manifest.json",default);
        var m2=Pack.Load(Release(2),true);
        var m3=Pack.Load(Release(3),true);
        var engine=new Installer(data,net,true);
        var plan=engine.PlanFor(m1,root);
        engine.FreeSpace=_=>0;
        await Refused<SpaceError>(()=>engine.Apply(plan),"Simulated full drive blocked before writing");
        engine.FreeSpace=_=>long.MaxValue;
        await Refused<AccessDenied>(()=>engine.Apply(plan),"No access code, no download");
        net.Key=new Locker(Locker.NewCode());
        await Refused<AccessDenied>(()=>engine.Apply(plan),"Wrong access code refused");
        net.Key=key;
        server.Offline=true;
        await Refused<System.Net.Http.HttpRequestException>(()=>engine.Apply(plan),"Unavailable server and bounded retries");
        server.Offline=false;server.Corrupt=true;
        await Refused<InvalidDataException>(()=>engine.Apply(plan),"Wrong part contents refused");
        server.Corrupt=false;server.Drop=true;
        await Refused<Exception>(()=>engine.Apply(plan),"Truncated HTTP response stops install");
        server.Drop=false;
        using(var pause=new CancellationTokenSource()){
            net.Report=p=>{if(p.Step=="Downloading"&&p.Done>80*1048576)pause.Cancel();};
            await Refused<OperationCanceledException>(()=>engine.Apply(plan,pause.Token),"Pause during concurrent transfer");
            net.Report=_=>{};
        }
        engine=new Installer(data,net,true);
        var resume=engine.PlanFor(m1,root);
        Assert(resume.DownloadSize<plan.DownloadSize&&resume.DownloadSize>0,"Restart reuses completed parts ("+(plan.DownloadSize-resume.DownloadSize)+" bytes)");
        server.Hits.Clear();
        await engine.Apply(resume);
        Assert(server.Peak>=2&&server.Peak<=3,"Parallel HTTP download, peak "+server.Peak);
        Assert(m1.Files.All(f=>Safe.Matches(Path.Combine(root,f.Path),f.Size,f.Sha256))&&StartFake(root)==0,"Fresh install launches, paths with spaces, é, ü and >260 characters");
        File.WriteAllText(Path.Combine(root,"friend.txt"),"preserve");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);File.WriteAllText(save,"original");
        bool Saves()=>File.ReadAllText(save)=="original"&&File.ReadAllText(Path.Combine(root,"friend.txt"))=="preserve";
        foreach(var bad in new[]{@"..\escape","../escape","C:/abs","/root","CON.txt","LastLight/SAVED/slot.sav","file:stream","name. ","temp/../file"}){
            var invalid=m2 with{Files=[..m2.Files,m2.Files[0] with{Path=bad}]};
            await Refused<InvalidDataException>(()=>Task.Run(()=>engine.PlanFor(invalid,root)),"Unsafe manifest rejected ("+bad+")");
        }
        var realDir=Path.Combine(work,"linked-target");Directory.CreateDirectory(realDir);
        try{
            var link=Path.Combine(root,"redirect");
            var junction=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};
            junction.Environment["TEST_LINK"]=link;junction.Environment["TEST_TARGET"]=realDir;
            junction.ArgumentList.Add("-NoProfile");junction.ArgumentList.Add("-Command");
            junction.ArgumentList.Add("New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_TARGET -ErrorAction Stop | Out-Null");
            using var tool=Process.Start(junction)!;tool.WaitForExit();
            if(tool.ExitCode!=0)throw new UnauthorizedAccessException();
            await Refused<InvalidDataException>(()=>Task.Run(()=>Safe.At(root,"redirect/escape")),"Link traversal denied");
            Directory.Delete(link);
        }catch(UnauthorizedAccessException){Console.WriteLine("SKIP junction creation unavailable");}
        var holding=new ProcessStartInfo(Path.Combine(root,m1.Start)){UseShellExecute=false,CreateNoWindow=true};
        holding.ArgumentList.Add("--hold");
        using(var running=Process.Start(holding)!){
            await Refused<InvalidOperationException>(()=>Task.Run(()=>engine.PlanFor(m2,root)),"Update blocked while game is running");
            await Refused<InvalidOperationException>(()=>Task.Run(()=>engine.PlanFor(m1,root)),"Repair blocked while game is running");
            running.WaitForExit();
        }
        server.Offline=true;
        var changed=engine.PlanFor(m2,root);
        await Refused<System.Net.Http.HttpRequestException>(()=>engine.Apply(changed),"Broken update stops safely");
        Assert(StartFake(root)==0&&File.ReadAllText(Path.Combine(root,"version.txt"))=="0.0.1","Installed version plays offline after failed update");
        server.Offline=false;server.Hits.Clear();
        var child=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        foreach(string a in new[]{"crash",data,Release(2),code})child.ArgumentList.Add(a);
        using(var crash=Process.Start(child)!){crash.WaitForExit();Assert(crash.ExitCode==71,"Abrupt process exit during file swap");}
        engine=new Installer(data,net,true);
        Assert(m1.Files.All(f=>Safe.Matches(Path.Combine(root,f.Path),f.Size,f.Sha256))&&StartFake(root)==0,"Journal rolls back interrupted swap");
        await engine.Apply(engine.PlanFor(m2,root));
        var first=m1.Files.SelectMany(f=>f.Parts).Select(p=>key.Name(p.Sha256)).ToHashSet();
        Assert(server.Hits.Keys.All(h=>!first.Contains(h))&&server.Hits.Count==2,"Update 1 to 2 downloads only two changed parts ("+changed.DownloadSize+" bytes)");
        Assert(Saves()&&engine.Installed!.Game.Game==m2.Game,"Update preserves saves and unrelated files");
        File.Delete(Path.Combine(root,"version.txt"));
        File.WriteAllText(Path.Combine(root,"unchanged.pak"),"bad");
        await engine.Apply(engine.PlanFor(m2,root));
        Assert(m2.Files.All(f=>Safe.Matches(Path.Combine(root,f.Path),f.Size,f.Sha256))&&Saves(),"Repair missing and damaged files, keep saves");
        string dest=Path.Combine(work,"Moved ü");
        var move=engine.PlanFor(m2,dest);
        Assert(move.DownloadSize==0,"Move uses only local data");
        await engine.Apply(move);
        Assert(Saves()&&StartFake(dest)==0&&!File.Exists(Path.Combine(root,m2.Start)),"Move retains original saves and unrelated files");
        var other=Path.Combine(dest,"LastLight","Saved","again.sav");Directory.CreateDirectory(Path.GetDirectoryName(other)!);File.WriteAllText(other,"yes");
        engine.Uninstall();
        Assert(Saves()&&File.ReadAllText(other)=="yes"&&!File.Exists(Path.Combine(dest,m2.Start)),"Uninstall keeps both save folders");
        string skip=Path.Combine(work,"skip");
        await engine.Apply(engine.PlanFor(m1,skip));
        var mirrors=m3 with{Sources=[server.Url+"/down",server.Url+"/files-1"]};
        await engine.Apply(engine.PlanFor(mirrors,skip));
        Assert(StartFake(skip)==0&&File.ReadAllText(Path.Combine(skip,"version.txt"))=="0.0.3","Skip 1 to 3 via fallback mirror");
        await Refused<InvalidDataException>(()=>net.Launcher(server.Url+"/manifest.json",Path.Combine(work,"invalid.exe"),m1.Launcher.Sha256,default),"Invalid launcher download refused");
        var conflict=Safe.At(nas,Locker.Place(key,m1.Files.First(f=>f.Path=="version.txt").Parts[0].Sha256));
        File.WriteAllText(conflict,"damaged");
        await Refused<InvalidDataException>(()=>Task.Run(()=>Pack.Copy(Release(1),nas,key,true)),"Copy refuses a damaged existing NAS part");
        Assert(File.ReadAllText(conflict)=="damaged","Existing NAS data never overwritten");
        Console.WriteLine($"Completed {count} checks.");
    }
}
