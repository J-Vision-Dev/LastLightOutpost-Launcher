using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Diagnostics;
namespace Outpost;

public record Part(string Sha256, int Size);
public record GameFile(string Path, long Size, string Sha256, Part[] Parts);
public record Binary(string Version, string Sha256);
public record Manifest(int Format,string Game,string Date,Binary Launcher,string Start,string? Prerequisites,
    string[] Keep,string[] Sources,LockInfo? Lock,GameFile[] Files)
{
    public const string Redist="Engine/Extras/Redist/en-us/UEPrereqSetup_x64.exe";
    public const string Exe="LastLightLauncher.exe";
    public const int MaxPart=64*1024*1024;
    public void Check(bool local=false)
    {
        static bool Hash(string s)=>s!=null && Regex.IsMatch(s,@"\A[a-f0-9]{64}\z");
        static bool Ver(string s)=>Version.TryParse(s,out var v) && v.Build>=0 && v.Revision<0 && v.ToString()==s;
        if(Format!=2 || !Ver(Game) || !DateOnly.TryParseExact(Date,"yyyy-MM-dd",out _) ||
           Launcher==null || !Ver(Launcher.Version) || !Hash(Launcher.Sha256) || Start!="LastLight.exe" ||
           Prerequisites is not (null or Redist) || Keep==null || !Keep.SequenceEqual(["LastLight/Saved"]) ||
           Sources is not {Length:>0} || Files is not {Length:>0}) throw new InvalidDataException("Invalid release information.");
        foreach(var s in Sources) Safe.Address(s,local);
        if(Lock==null?!local:!Hash(Lock.Check)||Lock.Rounds is <Locker.Rounds or >5000000)throw new InvalidDataException("The release is not locked properly.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sizes=new Dictionary<string,int>();
        foreach(var f in Files){
            Safe.Relative(f.Path);
            if(Safe.Skip(f.Path)||!seen.Add(f.Path)||!Hash(f.Sha256)||f.Size<0||f.Parts==null||
               f.Parts.Sum(p=>(long)p.Size)!=f.Size) throw new InvalidDataException("Invalid file entry.");
            foreach(var p in f.Parts){
                if(!Hash(p.Sha256)||p.Size is <=0 or >MaxPart || (sizes.TryGetValue(p.Sha256,out int n)&&n!=p.Size))
                    throw new InvalidDataException("Invalid part.");
                sizes[p.Sha256]=p.Size;
            }
        }
        if(!seen.Contains(Start)||(Prerequisites!=null&&!seen.Contains(Redist)))throw new InvalidDataException("Start or setup file is missing.");
        foreach(var path in seen)
            for(int i=path.IndexOf('/'); i>=0; i=path.IndexOf('/',i+1))
                if(seen.Contains(path[..i]))throw new InvalidDataException("Conflicting file paths.");
    }
}

public static class Safe
{
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){WriteIndented=true,PropertyNameCaseInsensitive=false,
        NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.Strict};
    public static T Read<T>(string path)=>JsonSerializer.Deserialize<T>(File.ReadAllBytes(path),Json)??throw new InvalidDataException();
    public static void Write<T>(string path,T value){
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using(var s=Create(tmp)){ JsonSerializer.Serialize(s,value,Json); s.Flush(true); }
        File.Move(tmp,path,true);
    }
    public static FileStream Create(string path){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072);
    }
    public static string Digest(Stream s)=>Convert.ToHexStringLower(SHA256.HashData(s));
    public static string Hash(string file){using var s=File.OpenRead(file);return Digest(s);}
    public static bool Matches(string file,long size,string hash)=>File.Exists(file)&&new FileInfo(file).Length==size&&Hash(file)==hash;
    public static string Key(string h)=>"parts/"+h[..2]+"/"+h;
    public static void Address(string s,bool local){
        if(!Uri.TryCreate(s,UriKind.Absolute,out var u)||string.IsNullOrEmpty(u.Host)||u.UserInfo!=""||u.Fragment!=""||u.Query!=""||
            s.Contains('\\')||!(u.Scheme=="https" || (local&&u.Scheme=="http"&&u.Host is "localhost" or "127.0.0.1" or "[::1]")))
            throw new InvalidDataException("Use an HTTPS address without credentials.");
    }
    public static void Repository(string r){
        if(!Regex.IsMatch(r,@"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_][A-Za-z0-9._-]*\z")||r=="OWNER/REPO")
            throw new InvalidDataException("Set the release repository before building.");
    }
    public static bool Skip(string path)=>path.Split('/').Any(x=>x.ToLowerInvariant() is "saved" or "logs" or "crashes" or "crashreports" or "crashdumps"||
        x.EndsWith(".log",StringComparison.OrdinalIgnoreCase)||x.EndsWith(".pdb",StringComparison.OrdinalIgnoreCase)||x.EndsWith(".dmp",StringComparison.OrdinalIgnoreCase));
    public static void Relative(string p){
        if(string.IsNullOrWhiteSpace(p)||p.Length>30000||p.StartsWith(".llo-",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsafe path.");
        foreach(string x in p.Split('/'))
            if(x.Length is 0 or >255 || x.EndsWith('.') || x.EndsWith(' ') || x.Contains('~') ||
                x.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                Regex.IsMatch(x,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                throw new InvalidDataException("Unsafe path in the release.");
    }
    public static void NoLink(string p){
        try { if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("A link was found. Choose a normal folder."); }
        catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
    }
    public static string Root(string p){
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        for(string? d=full;d!=null;d=Path.GetDirectoryName(d))NoLink(d);
        return full;
    }
    public static string GameRoot(string p){
        var root=Root(p);
        if(!Regex.IsMatch(root,@"^[a-zA-Z]:\\.+") || root.Split('\\').Any(s=>s.Equals("Saved",StringComparison.OrdinalIgnoreCase)||s.Contains('~')||s.EndsWith(' ')||s.EndsWith('.')) ||
            Within(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LastLight"),root))
            throw new InvalidDataException("Choose a separate local game folder outside Saved.");
        return root;
    }
    public static bool Within(string dir,string path)=>path.Equals(dir,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static string At(string root,string rel){
        Relative(rel);
        var p=Path.Combine(root,rel.Replace('/','\\'));
        // Walk from the root so even an existing junction in an intermediate folder is refused.
        NoLink(root);
        string cur=root;
        foreach(var segment in rel.Split('/')) {cur=Path.Combine(cur,segment);NoLink(cur);}
        return p;
    }
    public static string VersionOf(string path){
        var info=FileVersionInfo.GetVersionInfo(path);
        return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
    }
    public static void CopyBytes(Stream input, Stream output, long length,CancellationToken token=default){
        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(131072);
        try{while(length>0){
            token.ThrowIfCancellationRequested();
            int n=input.Read(buffer,0,(int)Math.Min(buffer.Length,length));
            if(n==0)throw new EndOfStreamException();
            output.Write(buffer,0,n);length-=n;
        }}finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
    }
}
