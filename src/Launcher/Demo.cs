using System.IO;
using System.Reflection;
using System.Text;
using System.Security.Cryptography;
namespace Outpost;

// Only used in an unconfigured preview. The real release feed never accepts HTTP.
sealed class Demo:IDisposable
{
    readonly Server server=new();
    public string Url=>server.Url;
    public Demo(string folder){
        server.Nas=folder;
        Directory.CreateDirectory(folder);
    }
    public Manifest Select(int number){
        string version="0.0."+number;
        string release=Path.Combine(server.Nas,version);
        var github=Path.Combine(release,"github");
        Directory.CreateDirectory(github);
        List<GameFile> files=[];
        void Add(string name,byte[] bytes){
            string hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
            var path=Safe.At(server.Nas,Safe.Key(hash));
            if(!Safe.Matches(path,bytes.Length,hash)){
                string temp=path+"."+Guid.NewGuid().ToString("N");
                using(var f=Safe.Create(temp))f.Write(bytes);
                File.Move(temp,path,true);
            }
            files.Add(new(name,bytes.Length,hash,[new(hash,bytes.Length)]));
        }
        using var fake=Assembly.GetExecutingAssembly().GetManifestResourceStream("fake.exe")??throw new IOException("Build the fake game first.");
        using var memory=new MemoryStream();fake.CopyTo(memory);Add("LastLight.exe",memory.ToArray());
        Add("version.txt",Encoding.UTF8.GetBytes(version));
        var bytes=new byte[8*1024*1024];new Random(420).NextBytes(bytes);Add("LastLight/Content/Paks/terrain.pak",bytes);
        new Random(420+number).NextBytes(bytes);Add("LastLight/Content/Paks/camp.pak",bytes);
        var m=new Manifest(2,version,DateTime.UtcNow.ToString("yyyy-MM-dd"),new(Safe.VersionOf(Environment.ProcessPath!),Safe.Hash(Environment.ProcessPath!)),
            "LastLight.exe",null,["LastLight/Saved"],[Url],null,files.ToArray());
        m.Check(true);
        Safe.Write(Path.Combine(github,"manifest.json"),m);
        server.Release=release;
        return m;
    }
    public void Dispose()=>server.Dispose();
}
