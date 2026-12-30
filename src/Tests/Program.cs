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
        if(args[0]=="update"){  // update <new folder> <code file> <prepared release> <next one> ...: one install taken through real versions. "web": the latest one from GitHub
            var home=Path.GetFullPath(args[1]);var place=Path.Combine(home,"game");
            using var from=new Server();
            using var line=new Transfer(true){Key=new Locker(File.ReadLines(args[2]).First(l=>l.Trim()!=""))};
            var inst=new Installer(Path.Combine(home,"data"),line,true);
            var mine=Path.Combine(place,"LastLight","Saved","SaveGames","mine.json");
            foreach(var rel in args[3..]){
                Manifest m;
                if(rel=="web")m=await line.Latest("https://github.com/J-Vision-Dev/LastLightOutpost-Launcher/releases/latest/download/manifest.json",default);
                else{
                    var two=rel.Split('|');     // prepared release|game folder: its parts are no longer here and are cut again after its list
                    from.Release=from.Nas=Path.GetFullPath(two[0]);m=Pack.Load(two[0],true) with{Sources=[from.Url+"/files-1"]};
                    if(two.Length>1){
                        from.Nas=Path.Combine(home,"parts-"+m.Game);
                        foreach(var x in m.Files){
                            using var whole=File.OpenRead(Safe.At(two[1],x.Path));
                            foreach(var p in x.Parts){
                                var bytes=new byte[p.Size];whole.ReadExactly(bytes);
                                var to=Safe.At(from.Nas,Locker.Place(line.Key,p.Sha256));
                                if(!File.Exists(to)){using var box=Safe.Create(to);box.Write(line.Key!.Close(p.Sha256,bytes));}
                            }
                        }
                    }
                }
                var clock=Stopwatch.StartNew();var way=inst.PlanFor(m,place);
                Console.WriteLine($"{m.Game}: {m.Files.Sum(x=>x.Size)/1048576} MB, to download {way.DownloadSize/1048576} MB in {way.Download.Length} parts, {way.Changed.Length} files change, {way.Delete.Length} go");
                await inst.Apply(way);
                Assert(m.Files.All(x=>Safe.Matches(Path.Combine(place,x.Path),x.Size,x.Sha256)),$"{m.Game} is whole after {clock.Elapsed.TotalSeconds:0} s");
                var more=Directory.EnumerateFiles(place,"*",SearchOption.AllDirectories).Select(x=>Path.GetRelativePath(place,x).Replace('\\','/')).Except(m.Files.Select(x=>x.Path),StringComparer.OrdinalIgnoreCase).Where(x=>!x.StartsWith("LastLight/Saved/")).ToArray();
                Assert(more.Length==0,"Nothing else lies about "+string.Join(", ",more));
                if(File.Exists(mine))Assert(File.ReadAllText(mine)=="mine","The save is untouched");
                else{Directory.CreateDirectory(Path.GetDirectoryName(mine)!);File.WriteAllText(mine,"mine");}
            }
            return;
        }
        if(args[0]=="cut"){     // how much of a file is new after 12345 bytes were put in at each of the given places (MB)
            var parts=new Dictionary<string,int>();int all=0;long now=0,fresh=0;var clock=Stopwatch.StartNew();
            string Sum(ReadOnlyMemory<byte> b)=>Convert.ToHexStringLower(SHA256.HashData(b.Span));
            using(var s=File.OpenRead(args[1]))foreach(var b in Cutter.Parts(s)){parts.TryAdd(Sum(b),b.Length);all++;}
            var took=clock.Elapsed.TotalSeconds;int most=parts.Values.Max();
            using(var s=new Grown(args[1],args[2..].Select(x=>long.Parse(x)*1048576).ToArray()))foreach(var b in Cutter.Parts(s)){now+=b.Length;if(!parts.ContainsKey(Sum(b)))fresh+=b.Length;}
            Console.WriteLine($"{all} parts, the largest {most/1048576} MB, cut in {took:0} s; after {args.Length-2} changes {fresh/1048576} of {now/1048576} MB are new");return;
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
        // The way it goes with a real new version: the one big file gets longer near its start, a file goes, another comes.
        string bigger=FileAt(big),longer=bigger+".new";
        using(var from=File.OpenRead(bigger))using(var to=Safe.Create(longer)){
            Safe.CopyBytes(from,to,30*1048576,default);to.Write(RandomNumberGenerator.GetBytes(12345));Safe.CopyBytes(from,to,from.Length-from.Position,default);
        }
        File.Move(longer,bigger,true);File.Delete(FileAt("unchanged.pak"));RandomFile(FileAt("fresh.pak"),1);
        var m4=Pack.Prepare(game,"0.0.4",Path.Combine(work,"sample.md"),[server.Url+"/files-1"],launcher,Release(4),key,true);
        Pack.Copy(Release(4),nas,key,true);
        var shifted=engine.PlanFor(m4,skip);
        Assert(shifted.DownloadSize<=2*Cutter.Most+1048576&&shifted.DownloadSize<60*1048576,"What only moved is not downloaded again ("+shifted.DownloadSize/1048576+" of "+m4.Files.Sum(f=>f.Size)/1048576+" MB)");
        Assert(shifted.Delete.SequenceEqual(["unchanged.pak"]),"Only the file that is gone from the game is to be deleted");
        // The same for a game that was installed when files were still cut every 64 MB
        var index=Path.Combine(data,"installed.json");
        var have=Safe.Read<Install>(index);
        var coarse=have.Game with{Files=have.Game.Files.Select(f=>{
            using var s=File.OpenRead(Path.Combine(skip,f.Path));List<Part> list=[];var block=new byte[Manifest.MaxPart];int n;
            while((n=s.ReadAtLeast(block,block.Length,false))>0)list.Add(new(Convert.ToHexStringLower(SHA256.HashData(block.AsSpan(0,n))),n));
            return f with{Parts=[..list]};
        }).ToArray()};
        Safe.Write(index,have with{Game=coarse});
        engine=new Installer(data,net,true);
        Assert(engine.Installed!.Game.Files.Any(Cutter.Fixed)&&engine.PlanFor(m4,skip).DownloadSize==shifted.DownloadSize,"Nor after a version that was cut the old way");
        var extra=Path.Combine(skip,"LastLight","Saved","mine.sav");Directory.CreateDirectory(Path.GetDirectoryName(extra)!);File.WriteAllText(extra,"mine");
        await engine.Apply(engine.PlanFor(m4,skip));
        Assert(m4.Files.All(f=>Safe.Matches(Path.Combine(skip,f.Path),f.Size,f.Sha256))&&!File.Exists(Path.Combine(skip,"unchanged.pak"))&&File.ReadAllText(extra)=="mine"
            &&!Directory.EnumerateDirectories(skip,".llo-*").Any(),"Update leaves the new version whole, the old file gone, saves alone and nothing lying about");
        Assert(Signature.Good(args[4]),"A signed program is recognised");
        Assert(!Signature.Good(args[2])&&!Signature.Good(launcher),"Unsigned programs are recognised");
        await Refused<InvalidDataException>(()=>Task.Run(()=>Pack.Prepare(game,"0.0.5",Path.Combine(work,"sample.md"),["https://github.com/a/b/releases/download/files-1"],launcher,Release(5),key)),"A real release with unsigned programs is refused");
        await Refused<InvalidDataException>(()=>Task.Run(()=>Pack.Prepare(game,"0.0.5",Path.Combine(work,"sample.md"),["https://github.com/a/b/releases/download/files-1"],launcher,Release(5),key,false,"0.0.4")),"An exception for one version does not count for another");
        await Refused<InvalidDataException>(()=>net.Launcher(server.Url+"/manifest.json",Path.Combine(work,"invalid.exe"),m1.Launcher.Sha256,default),"Invalid launcher download refused");
        var conflict=Safe.At(nas,Locker.Place(key,m1.Files.First(f=>f.Path=="version.txt").Parts[0].Sha256));
        File.WriteAllText(conflict,"damaged");
        await Refused<InvalidDataException>(()=>Task.Run(()=>Pack.Copy(Release(1),nas,key,true)),"Copy refuses a damaged existing NAS part");
        Assert(File.ReadAllText(conflict)=="damaged","Existing NAS data never overwritten");
        Console.WriteLine($"Completed {count} checks.");
    }
}
// A file with something put in at some places, without writing it anywhere.
sealed class Grown(string path,long[] at):Stream
{
    readonly FileStream file=File.OpenRead(path);
    readonly Queue<long> places=new(at.Order());
    byte[] put=[];int given;
    public override int Read(byte[] b,int o,int n)=>Read(b.AsSpan(o,n));
    public override int Read(Span<byte> b){
        if(given<put.Length){int k=Math.Min(b.Length,put.Length-given);put.AsSpan(given,k).CopyTo(b);given+=k;return k;}
        if(places.TryPeek(out var next)){
            if(file.Position==next){places.Dequeue();put=RandomNumberGenerator.GetBytes(12345);given=0;return Read(b);}
            b=b[..(int)Math.Min(b.Length,next-file.Position)];
        }
        return file.Read(b);
    }
    protected override void Dispose(bool on){file.Dispose();base.Dispose(on);}
    public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
    public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush(){}public override long Seek(long a,SeekOrigin b)=>throw new NotSupportedException();
    public override void SetLength(long v)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int n)=>throw new NotSupportedException();
}
