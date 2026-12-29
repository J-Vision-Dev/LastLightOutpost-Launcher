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
    public static Manifest Prepare(string game,string version,string notes,string[] sources,string launcher,string output,bool local=false){
        game=Safe.Root(game);output=Safe.Root(output);
        if(Safe.Within(game,output)||Safe.Within(output,game)||Directory.Exists(output)&&Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Use a new output folder separate from the packaged game.");
        foreach(string s in sources)Safe.Address(s,local);
        if(!File.Exists(Path.Combine(game,"LastLight.exe"))||!File.Exists(launcher)||!File.Exists(notes))throw new FileNotFoundException("Check game, launcher and notes paths.");
        var github=Path.Combine(output,"github");
        Directory.CreateDirectory(github);
        var buffer=new byte[Manifest.MaxPart];
        List<GameFile> files=[];
        foreach(var rel in Walk(game,game)){
            using var input=File.OpenRead(Safe.At(game,rel));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            List<Part> parts=[];
            while(true){
                int n=input.ReadAtLeast(buffer,buffer.Length,false);
                if(n==0)break;
                var bytes=buffer.AsSpan(0,n);
                hash.AppendData(bytes);
                string id=Convert.ToHexStringLower(SHA256.HashData(bytes));
                var file=Safe.At(output,"nas/"+Safe.Key(id));
                if(!File.Exists(file)){using var dest=Safe.Create(file);dest.Write(bytes);}
                parts.Add(new(id,n));
            }
            files.Add(new(rel,input.Length,Convert.ToHexStringLower(hash.GetHashAndReset()),parts.ToArray()));
        }
        var exe=Path.Combine(github,Manifest.Exe);
        File.Copy(launcher,exe);File.Copy(notes,Path.Combine(github,"notes.md"));
        Manifest m=new(1,version,DateTime.UtcNow.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
            new(Safe.VersionOf(exe),Safe.Hash(exe)),"LastLight.exe",files.Any(f=>f.Path.Equals(Manifest.Redist,StringComparison.OrdinalIgnoreCase))?Manifest.Redist:null,
            ["LastLight/Saved"],sources,files.ToArray());
        m.Check(local);Safe.Write(Path.Combine(github,"manifest.json"),m);
        return m;
    }
    public static Manifest Load(string output,bool local=false){
        var m=Safe.Read<Manifest>(Safe.At(output,"github/manifest.json"));m.Check(local);
        if(Safe.Hash(Safe.At(output,"github/"+Manifest.Exe))!=m.Launcher.Sha256)throw new InvalidDataException("Launcher hash mismatch.");
        return m;
    }
    public static Manifest Verify(string output,bool local=false){
        output=Safe.Root(output);
        var m=Load(output,local);
        var temp=Path.Combine(output,"verify-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        foreach(var file in m.Files){
            var path=Safe.At(temp,file.Path);
            using(var dest=Safe.Create(path)){
                foreach(var p in file.Parts){
                    var part=Safe.At(output,"nas/"+Safe.Key(p.Sha256));
                    if(!Safe.Matches(part,p.Size,p.Sha256))throw new InvalidDataException("Part is missing or damaged.");
                    using var stream=File.OpenRead(part);stream.CopyTo(dest);
                }
            }
            if(!Safe.Matches(path,file.Size,file.Sha256))throw new InvalidDataException("Rebuilt file differs from its original hash.");
            File.Delete(path);
        }
        foreach(var d in Directory.GetDirectories(temp,"*",SearchOption.AllDirectories).OrderByDescending(d=>d.Length))Directory.Delete(d);
        Directory.Delete(temp);
        return m;
    }
    public static int Copy(string output,string to,bool local=false){
        output=Safe.Root(output);to=Safe.Root(to);
        if(Safe.Within(output,to)||Safe.Within(to,output))throw new IOException("Use a separate NAS folder.");
        var m=Verify(output,local);
        int count=0;
        foreach(var p in m.Files.SelectMany(f=>f.Parts).Distinct()){
            var key=Safe.Key(p.Sha256);
            var dest=Safe.At(to,key);
            if(!File.Exists(dest)){
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var pending=dest+"."+Guid.NewGuid().ToString("N")+".partial";
                File.Copy(Safe.At(output,"nas/"+key),pending);
                if(!Safe.Matches(pending,p.Size,p.Sha256))throw new IOException("NAS write failed. Check the storage.");
                File.Move(pending,dest);count++;
            }
            if(!Safe.Matches(dest,p.Size,p.Sha256))throw new InvalidDataException("NAS part is damaged. Nothing was overwritten.");
        }
        Safe.Write(Path.Combine(output,"copied.json"),Safe.Hash(Safe.At(output,"github/manifest.json")));
        return count;
    }
    public static void Publish(string output,string repo){
        Safe.Repository(repo);output=Safe.Root(output);
        var m=Verify(output);
        var manifest=Safe.At(output,"github/manifest.json");
        if(Safe.Read<string>(Safe.At(output,"copied.json"))!=Safe.Hash(manifest))throw new IOException("Run copy for this version first.");
        var cli=new ProcessStartInfo("gh.exe"){UseShellExecute=false};
        foreach(string a in new[]{"release","create","v"+m.Game,"--draft","--repo",repo,"--title","Last Light Outpost "+m.Game,
            "--notes-file",Safe.At(output,"github/notes.md"),manifest,Safe.At(output,"github/"+Manifest.Exe)})cli.ArgumentList.Add(a);
        using var proc=Process.Start(cli)!;proc.WaitForExit();
        if(proc.ExitCode!=0)throw new IOException("GitHub CLI could not create the draft.");
    }
}
