using System.Diagnostics;
using System.Security.Cryptography;
namespace Outpost;

public record Install(string Root,Manifest Game,string Transaction,string[] Previous);
public record Pending(string Root,Manifest Game,string Id,bool Moving);
public record Journal(Pending Work,string[] Backup,string[] Add,bool Remove);
public record Chunk(string File,long Offset);
public record Plan(Pending Work, GameFile[] Changed, string[] Delete, Dictionary<string,Chunk> Local, Part[] Download,
    long DownloadSize,long Required,long Free);
public sealed class SpaceError():IOException("There is not enough space. Free up space on this drive, then resume.");

public sealed class Installer
{
    readonly string data;
    readonly bool testing;
    readonly Transfer net;
    string Index=>Path.Combine(data,"installed.json");
    string Queue=>Path.Combine(data,"pending.json");
    string Log=>Path.Combine(data,"transaction.json");
    public Install? Installed {get;private set;}
    public Pending? PendingJob {get;private set;}
    public Func<string,long> FreeSpace {get;set;}=root=>new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
    public Action<int>? SwapStep {get;set;}
    static readonly StringComparer IC=StringComparer.OrdinalIgnoreCase;
    public Installer(string folder,Transfer transfer,bool local=false){
        data=Safe.Root(folder);Directory.CreateDirectory(data);net=transfer;testing=local;
        if(File.Exists(Index)){
            Installed=Safe.Read<Install>(Index);Installed.Game.Check(testing);Safe.GameRoot(Installed.Root);
        }
        if(File.Exists(Queue)){
            PendingJob=Safe.Read<Pending>(Queue);Validate(PendingJob);
        }
        if(File.Exists(Log))Recover();
    }
    void Validate(Pending p){
        p.Game.Check(testing);
        if(!Guid.TryParseExact(p.Id,"N",out _)||Safe.GameRoot(p.Root)!=p.Root)throw new InvalidDataException();
    }
    public static bool Running(){
        foreach(var name in new[]{"LastLight","LastLight-Win64-Shipping","LastLight-Win64-Development"}){
            var list=Process.GetProcessesByName(name);
            foreach(var process in list)process.Dispose();
            if(list.Length>0)return true;
        }
        return false;
    }
    public static void Idle(){if(Running())throw new InvalidOperationException("Close Last Light Outpost first, then try again.");}
    static string Stage(Pending w){
        Safe.GameRoot(w.Root);
        var path=Path.Combine(w.Root,".llo-"+w.Id);Safe.NoLink(path);return path;
    }
    static string Slot(Pending w,string group,string name)=>Safe.At(Stage(w),group+"/"+name);
    static string Target(Pending w,string name)=>Safe.At(Safe.GameRoot(w.Root),name);
    public Plan PlanFor(Manifest game,string location,CancellationToken token=default){
        Idle();game.Check(testing);location=Safe.GameRoot(location);
        if(Safe.Within(location,data)||Safe.Within(data,location))throw new InvalidDataException("Use a separate game folder.");
        var old=Installed;
        bool move=old!=null&&!IC.Equals(location,old.Root);
        if(move&&(Safe.Within(location,old!.Root)||Safe.Within(old.Root,location)||old.Game.Game!=game.Game))
            throw new InvalidDataException("Choose a separate folder and move the current version first.");
        var w=PendingJob??new Pending(location,game,Guid.NewGuid().ToString("N"),move);
        if(!IC.Equals(w.Root,location)||w.Game.Game!=game.Game||w.Moving!=move)throw new IOException("Resume or cancel the pending download first.");
        if(PendingJob!=null){
            w=w with{Game=w.Game with{Sources=game.Sources}};
            PendingJob=w;
        }
        game=w.Game;
        if((old==null||move)&&Directory.Exists(location)&&Directory.EnumerateFileSystemEntries(location).Any(x=>!IC.Equals(x,Stage(w))))
            throw new IOException("Choose an empty folder. Existing files will stay in place.");
        var known=(old?.Game.Files??[]).ToDictionary(f=>f.Path,IC);
        Dictionary<string,Chunk> reuse=[];
        List<GameFile> changed=[];
        net.Report(new("Checking files",0,game.Files.Length));
        int count=0;
        foreach(var f in game.Files){
            token.ThrowIfCancellationRequested();
            string target=Target(w,f.Path);
            if(Directory.Exists(target)||File.Exists(target)&&(move||!known.ContainsKey(f.Path)))throw new IOException("A file the launcher does not own is in the way. Choose an empty folder.");
            if(move||!Safe.Matches(target,f.Size,f.Sha256))changed.Add(f);
            else{
                long offset=0;foreach(var part in f.Parts){reuse.TryAdd(part.Sha256,new(target,offset));offset+=part.Size;}
            }
            net.Report(new("Checking files",++count,game.Files.Length));
        }
        var needed=changed.SelectMany(f=>f.Parts).Distinct().ToArray();
        var wanted=needed.Select(p=>p.Sha256).ToHashSet();
        if(old!=null){
            foreach(var f in old.Game.Files){
                token.ThrowIfCancellationRequested();
                if(!f.Parts.Any(p=>wanted.Contains(p.Sha256)&&!reuse.ContainsKey(p.Sha256)))continue;
                string path=Safe.At(Safe.GameRoot(old.Root),f.Path);
                if(!File.Exists(path))continue;
                using var input=File.OpenRead(path);
                long pos=0;
                foreach(var p in f.Parts){
                    if(pos+p.Size>input.Length)break;
                    if(wanted.Contains(p.Sha256)&&!reuse.ContainsKey(p.Sha256)){
                        input.Position=pos;
                        using var sha=SHA256.Create();
                        using var crypto=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write);
                        Safe.CopyBytes(input,crypto,p.Size,token);crypto.FlushFinalBlock();
                        if(Convert.ToHexStringLower(sha.Hash!)==p.Sha256)reuse[p.Sha256]=new(path,pos);
                    }
                    pos+=p.Size;
                }
            }
            foreach(var f in old.Game.Files.Where(Cutter.Fixed)){
                if(needed.All(p=>reuse.ContainsKey(p.Sha256)))break;
                string path=Safe.At(Safe.GameRoot(old.Root),f.Path);
                if(!File.Exists(path))continue;
                using var input=File.OpenRead(path);
                long pos=0;
                foreach(var piece in Cutter.Parts(input,token)){
                    var sum=Convert.ToHexStringLower(SHA256.HashData(piece.Span));
                    if(wanted.Contains(sum))reuse.TryAdd(sum,new(path,pos));
                    pos+=piece.Length;
                }
            }
        }
        foreach(var p in needed){
            var cached=Slot(w,"cache",p.Sha256);
            if(Safe.Matches(cached,p.Size,p.Sha256))reuse[p.Sha256]=new(cached,0);
        }
        var missing=needed.Where(p=>!reuse.ContainsKey(p.Sha256)).ToArray();
        var bytes=missing.Sum(p=>(long)p.Size);
        long space=checked(bytes+changed.Sum(f=>f.Size)+16*1024*1024);
        string[] delete=move?[]:known.Keys.Except(game.Files.Select(f=>f.Path),IC).ToArray();
        return new(w,changed.ToArray(),delete,reuse,missing,bytes,space,FreeSpace(location));
    }
    public async Task Apply(Plan plan,CancellationToken token=default){
        Idle();
        var w=plan.Work;Validate(w);
        if(FreeSpace(w.Root)<plan.Required)throw new SpaceError();
        if(plan.Download.Length>0&&(w.Game.Lock==null?net.Key!=null:net.Key?.Fits(w.Game.Lock)!=true))throw new AccessDenied();
        // A previous cleanup or interrupted rollback must finish before a new journal is written.
        if(File.Exists(Log))throw new IOException("Restart the launcher to recover the last transaction.");
        if(PendingJob==null&&Directory.Exists(Stage(w)))throw new IOException("Staging folder is already in use.");
        Safe.Write(Queue,w);PendingJob=w;
        Directory.CreateDirectory(Safe.At(Stage(w),"cache"));
        net.Begin(plan.DownloadSize);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception? first=null;
        try{
            await Parallel.ForEachAsync(plan.Download,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=linked.Token},async(p,ct)=>{
                try{await net.Fetch(p,w.Game.Sources,Slot(w,"cache",p.Sha256),ct);}
                catch(Exception e){Interlocked.CompareExchange(ref first,e,null);linked.Cancel();throw;}
            });
        }catch when(first!=null){throw first;}
        int count=0;
        foreach(var f in plan.Changed){
            token.ThrowIfCancellationRequested();
            net.Report(new("Building and checking",count++,plan.Changed.Length));
            string ready=Slot(w,"ready",f.Path);
            if(File.Exists(ready))File.Delete(ready);
            using(var dest=Safe.Create(ready)){
                foreach(var p in f.Parts){
                    var chunk=plan.Local.GetValueOrDefault(p.Sha256)??new Chunk(Slot(w,"cache",p.Sha256),0);
                    Safe.Root(chunk.File);
                    using var input=File.OpenRead(chunk.File);
                    input.Position=chunk.Offset;Safe.CopyBytes(input,dest,p.Size,token);
                }
                dest.Flush(true);
            }
            if(!Safe.Matches(ready,f.Size,f.Sha256)){File.Delete(ready);throw new InvalidDataException("A rebuilt game file failed its check.");}
        }
        token.ThrowIfCancellationRequested();
        Idle();
        var names=plan.Changed.Select(f=>f.Path).ToArray();
        var owned=w.Moving?[]:Installed?.Game.Files.Select(f=>f.Path).ToHashSet(IC)??[];
        var backup=names.Concat(plan.Delete).Where(n=>owned.Contains(n)&&File.Exists(Target(w,n))).ToArray();
        Commit(new(w,backup,names,false));
    }
    void Commit(Journal j){
        var w=j.Work;
        Idle();
        net.Report(new("Finishing installation",0,0));
        Safe.Write(Log,j);
        int count=0;
        try{
            foreach(var name in j.Backup){
                var backup=Slot(w,"old",name);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Move(Target(w,name),backup);
                SwapStep?.Invoke(++count);
            }
            foreach(var name in j.Add){
                var target=Target(w,name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Slot(w,"ready",name),target);
                SwapStep?.Invoke(++count);
            }
            if(j.Remove){File.Delete(Index);Installed=null;}
            else{
                var previous=Installed?.Previous??[];
                if(w.Moving)previous=previous.Append(Installed!.Root).Distinct(IC).ToArray();
                var updated=new Install(w.Root,w.Game,w.Id,previous);
                if(w.Moving)Safe.Write(Path.Combine(data,"move-"+w.Id+".json"),Installed!);
                Safe.Write(Index,updated);Installed=updated;
            }
        }catch{Recover();throw;}
        Recover();
    }
    public void Recover(){
        if(!File.Exists(Log))return;
        Idle();
        var j=Safe.Read<Journal>(Log);var w=j.Work;Validate(w);
        var marker=Path.Combine(data,"move-"+w.Id+".json");
        bool committed=j.Remove?Installed==null:Installed?.Transaction==w.Id;
        var approved=w.Game.Files.Select(f=>f.Path).Concat(Installed?.Game.Files.Select(f=>f.Path)??[]).ToHashSet(IC);
        if(!committed){
            foreach(var name in j.Add.Reverse()){
                if(!approved.Contains(name))throw new InvalidDataException();
                var staged=Slot(w,"ready",name);var target=Target(w,name);
                if(!File.Exists(staged)&&File.Exists(target)){
                    var file=w.Game.Files.Single(f=>IC.Equals(f.Path,name));
                    if(!Safe.Matches(target,file.Size,file.Sha256))throw new IOException("Recovery paused because a file changed.");
                    File.Move(target,staged);
                }
            }
            foreach(var name in j.Backup.Reverse()){
                if(!approved.Contains(name))throw new InvalidDataException();
                var backup=Slot(w,"old",name);
                if(File.Exists(backup))File.Move(backup,Target(w,name));
            }
        }else{
            if(w.Moving&&File.Exists(marker)){
                var old=Safe.Read<Install>(marker);old.Game.Check(testing);
                foreach(var file in old.Game.Files){
                    var path=Safe.At(Safe.GameRoot(old.Root),file.Path);
                    if(File.Exists(path))File.Delete(path);
                }
            }
            foreach(var name in j.Backup){
                if(Safe.Skip(name))throw new InvalidDataException();
                var backup=Slot(w,"old",name);
                if(File.Exists(backup))File.Delete(backup);
                EmptyParents(backup,Stage(w));
            }
            Clear(w);
        }
        File.Delete(marker);File.Delete(Log);
    }
    static void EmptyParents(string file,string root){
        for(var dir=Path.GetDirectoryName(file);dir!=null&&Safe.Within(root,dir);dir=Path.GetDirectoryName(dir)){
            if(!Directory.Exists(dir))continue;
            if(Directory.EnumerateFileSystemEntries(dir).Any())break;
            Directory.Delete(dir);
        }
    }
    void Clear(Pending w){
        foreach(var f in w.Game.Files){
            var ready=Slot(w,"ready",f.Path);
            if(File.Exists(ready))File.Delete(ready);
            EmptyParents(ready,Stage(w));
        }
        foreach(var p in w.Game.Files.SelectMany(f=>f.Parts).Distinct()){
            var cache=Slot(w,"cache",p.Sha256);
            foreach(string path in new[]{cache,cache+".partial"}){
                Safe.NoLink(path);if(File.Exists(path))File.Delete(path);
            }
            EmptyParents(cache,Stage(w));
        }
        File.Delete(Queue);PendingJob=null;
    }
    public void Cancel(){
        Recover();
        if(PendingJob!=null)Clear(PendingJob);
    }
    public void Uninstall(){
        Idle();Cancel();
        if(Installed is not {} old)return;
        var w=new Pending(old.Root,old.Game,Guid.NewGuid().ToString("N"),false);
        var names=w.Game.Files.Select(f=>f.Path).Where(n=>File.Exists(Target(w,n))).ToArray();
        Commit(new(w,names,[],true));
    }
}
