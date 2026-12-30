using System.Security.Cryptography;
using System.Diagnostics;
namespace Outpost;

public static class Pack
{
    static IEnumerable<string> Walk(string root,string dir){
        foreach(var file in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal)){
            var rel=Path.GetRelativePath(root,file).Replace('\\','/');
            if(Safe.Skip(rel))continue;
            Safe.Relative(rel);Safe.NoLink(file);
            if(Directory.Exists(file)){foreach(var child in Walk(root,file))yield return child;}
            else yield return rel;
        }
    }
    public static Manifest Prepare(string game,string version,string notes,string[] sources,string launcher,string output,Locker? key,bool local=false,string? unsigned=null){
        if(key==null&&!local)throw new InvalidDataException("A release needs its access code.");
        game=Safe.Root(game);output=Safe.Root(output);
        if(Safe.Within(game,output)||Safe.Within(output,game)||Directory.Exists(output)&&Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Use a new output folder separate from the packaged game.");
        foreach(string s in sources)Safe.Address(s,local);
        if(!File.Exists(Path.Combine(game,"LastLight.exe"))||!File.Exists(launcher)||!File.Exists(notes))throw new FileNotFoundException("Check game, launcher and notes paths.");
        if(!local){
            var bare=Signature.Missing(Walk(game,game).Select(f=>Safe.At(game,f)).Append(launcher));
            // The owner can let one version out unsigned, by its number (0.9.0, 30 December 2026). The next one is refused again.
            if(bare.Length>0&&unsigned!=version)throw new InvalidDataException("Windows would stop these on some computers. Sign them first: "+string.Join(", ",bare.Select(Path.GetFileName)));
        }
        var github=Path.Combine(output,"github");
        Directory.CreateDirectory(github);
        List<GameFile> files=[];
        foreach(var rel in Walk(game,game)){
            using var input=File.OpenRead(Safe.At(game,rel));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            List<Part> parts=[];
            foreach(var piece in Cutter.Parts(input)){
                var bytes=piece.Span;
                hash.AppendData(bytes);
                string id=Convert.ToHexStringLower(SHA256.HashData(bytes));
                var file=Safe.At(output,Locker.Place(key,id));
                if(!File.Exists(file)){using var dest=Safe.Create(file);dest.Write(key==null?bytes:key.Close(id,bytes));}
                parts.Add(new(id,bytes.Length));
            }
            files.Add(new(rel,input.Length,Convert.ToHexStringLower(hash.GetHashAndReset()),parts.ToArray()));
        }
        var exe=Path.Combine(github,Manifest.Exe);
        File.Copy(launcher,exe);File.Copy(notes,Path.Combine(github,"notes.md"));
        Manifest m=new(2,version,DateTime.UtcNow.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
            new(Safe.VersionOf(exe),Safe.Hash(exe)),"LastLight.exe",files.Any(f=>f.Path.Equals(Manifest.Redist,StringComparison.OrdinalIgnoreCase))?Manifest.Redist:null,
            ["LastLight/Saved"],sources,key?.Info,files.ToArray());
        m.Check(local);Safe.Write(Path.Combine(github,"manifest.json"),m);
        return m;
    }
    public static Manifest Load(string output,bool local=false){
        var m=Safe.Read<Manifest>(Safe.At(output,"github/manifest.json"));m.Check(local);
        if(Safe.Hash(Safe.At(output,"github/"+Manifest.Exe))!=m.Launcher.Sha256)throw new InvalidDataException("Launcher hash mismatch.");
        return m;
    }
    static byte[] Plain(string output,Part p,Locker? key){
        var bytes=File.ReadAllBytes(Safe.At(output,Locker.Place(key,p.Sha256)));
        if(key!=null)bytes=key.Open(p.Sha256,bytes);
        if(bytes.Length!=p.Size||Convert.ToHexStringLower(SHA256.HashData(bytes))!=p.Sha256)throw new InvalidDataException("Part is missing or damaged.");
        return bytes;
    }
    static void Fits(Manifest m,Locker? key){
        if(m.Lock==null?key!=null:key?.Fits(m.Lock)!=true)throw new AccessDenied();
    }
    public static Manifest Verify(string output,Locker? key,bool local=false){
        output=Safe.Root(output);
        var m=Load(output,local);Fits(m,key);
        var temp=Path.Combine(output,"verify-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        foreach(var file in m.Files){
            var path=Safe.At(temp,file.Path);
            using(var dest=Safe.Create(path)){
                foreach(var p in file.Parts)dest.Write(Plain(output,p,key));
            }
            if(!Safe.Matches(path,file.Size,file.Sha256))throw new InvalidDataException("Rebuilt file differs from its original hash.");
            File.Delete(path);
        }
        foreach(var d in Directory.GetDirectories(temp,"*",SearchOption.AllDirectories).OrderByDescending(d=>d.Length))Directory.Delete(d);
        Directory.Delete(temp);
        return m;
    }
    // A second copy of the parts for the archive. Never overwrites, never deletes.
    public static int Copy(string output,string to,Locker? key,bool local=false){
        output=Safe.Root(output);to=Safe.Root(to);
        if(Safe.Within(output,to)||Safe.Within(to,output))throw new IOException("Use a separate folder.");
        var m=Verify(output,key,local);
        int count=0;
        foreach(var p in m.Files.SelectMany(f=>f.Parts).Distinct()){
            var place=Locker.Place(key,p.Sha256);
            string from=Safe.At(output,place),dest=Safe.At(to,place),hash=Safe.Hash(from);
            long size=new FileInfo(from).Length;
            if(!File.Exists(dest)){
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var pending=dest+"."+Guid.NewGuid().ToString("N")+".partial";
                File.Copy(from,pending);
                if(!Safe.Matches(pending,size,hash))throw new IOException("Writing failed. Check the storage.");
                File.Move(pending,dest);count++;
            }
            if(!Safe.Matches(dest,size,hash))throw new InvalidDataException("A part there is damaged. Nothing was overwritten.");
        }
        return count;
    }
    static string Gh(params string[] args){
        var cli=new ProcessStartInfo("gh"){UseShellExecute=false,RedirectStandardOutput=true};
        foreach(var a in args)cli.ArgumentList.Add(a);
        using var proc=Process.Start(cli)!;
        var text=proc.StandardOutput.ReadToEnd();proc.WaitForExit();
        if(proc.ExitCode!=0)throw new IOException("GitHub said no to: gh "+string.Join(' ',args.Take(3)));
        return text;
    }
    // Name, size and SHA-256 of everything that lies in one release.
    static Dictionary<string,(long Size,string Hash)> Assets(string repo,string tag){
        var id=Gh("api","repos/"+repo+"/releases/tags/"+tag,"--jq",".id").Trim();
        var text=Gh("api","--paginate","repos/"+repo+"/releases/"+id+"/assets?per_page=100","--jq",".[]|select(.state==\"uploaded\")|[.name,(.size|tostring),(.digest//\"\")]|@tsv");
        return text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(x=>x.TrimEnd('\r').Split('\t')).ToDictionary(x=>x[0],x=>(long.Parse(x[1]),x[2]));
    }
    public static string FilesTag(Manifest m,string repo,int source=0){
        var start="https://github.com/"+repo+"/releases/download/";
        var tag=m.Sources[source].StartsWith(start,StringComparison.Ordinal)?m.Sources[source][start.Length..].TrimEnd('/'):"";
        if(!System.Text.RegularExpressions.Regex.IsMatch(tag,@"\Afiles-[0-9]+\z"))throw new InvalidDataException("Every source must be "+start+"files-1, files-2 and so on");
        return tag;
    }
    // Locked parts go up first and are compared. Only then the version itself is laid down as a draft.
    public static int Publish(string output,string repo,Locker key){
        Safe.Repository(repo);output=Safe.Root(output);
        var m=Verify(output,key);
        var tag=FilesTag(m,repo);
        var tags=Gh("api","--paginate","repos/"+repo+"/releases?per_page=100","--jq",".[].tag_name").Split('\n').Select(x=>x.Trim()).ToHashSet();
        if(tags.Contains("v"+m.Game))throw new IOException("This version is on GitHub already.");
        if(!tags.Contains(tag))Gh("release","create",tag,"--repo",repo,"--prerelease","--latest=false","--title","Game files (locked)",
            "--notes","The launcher fetches these by itself. They are locked and of no use on their own.");
        var parts=m.Files.SelectMany(f=>f.Parts).Distinct().Select(p=>Safe.At(output,Locker.Place(key,p.Sha256))).ToArray();
        void Compare(string file,(long Size,string Hash) there){
            if(there.Size!=new FileInfo(file).Length||there.Hash!="sha256:"+Safe.Hash(file))throw new InvalidDataException("A part on GitHub differs from the one here: "+Path.GetFileName(file));
        }
        var have=Assets(repo,tag);
        // What an earlier store holds already stays there: the launcher asks one store after the other.
        var older=new Dictionary<string,(long Size,string Hash)>();
        for(int i=1;i<m.Sources.Length;i++)foreach(var a in Assets(repo,FilesTag(m,repo,i)))older.TryAdd(a.Key,a.Value);
        var missing=parts.Where(p=>!have.ContainsKey(Path.GetFileName(p))&&!older.ContainsKey(Path.GetFileName(p))).ToArray();
        if(have.Count+missing.Length>1000)throw new IOException("This store is full. Prepare again with the next files number first and this one as second source.");
        foreach(var group in missing.Chunk(8)){
            Gh(["release","upload",tag,"--repo",repo,..group]);
            Console.WriteLine($"  {Array.IndexOf(missing,group[^1])+1} of {missing.Length} parts are up");
        }
        have=Assets(repo,tag);
        foreach(var p in parts){
            if(!have.TryGetValue(Path.GetFileName(p),out var there)&&!older.TryGetValue(Path.GetFileName(p),out there))throw new InvalidDataException("A part did not arrive.");
            Compare(p,there);
        }
        Gh("release","create","v"+m.Game,"--draft","--repo",repo,"--title","Last Light Outpost "+m.Game,
            "--notes-file",Safe.At(output,"github/notes.md"),Safe.At(output,"github/manifest.json"),Safe.At(output,"github/"+Manifest.Exe));
        return missing.Length;
    }
}