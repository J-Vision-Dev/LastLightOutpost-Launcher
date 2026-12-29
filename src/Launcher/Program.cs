using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http;
namespace Outpost;

public record Settings(string Repository);
public static class Program
{
    static Mutex? mutex=null;
    public static void Unlock()=>mutex!.ReleaseMutex();
    public static void Lock(){if(!mutex!.WaitOne(TimeSpan.FromSeconds(5)))throw new IOException();}
    [STAThread] public static int Main(string[] args){
#if UPGRADE_TEST
        return TestUpgrade();
#elif UI_CHECK
        var app=new Application();
        var host=new MainWindow(new Settings("OWNER/REPO"),true);
        return host.TestDemo(Path.GetFullPath(args[0]));
#else
        try{
            using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("LastLightLauncher.settings.json")!;
            var settings=JsonSerializer.Deserialize<Settings>(stream,Safe.Json)!;
            var app=new Application();
            if(args is ["--render",var file] && settings.Repository=="OWNER/REPO"){
                var window=new MainWindow(settings,true);
                window.Render(file);
                return 0;
            }
            using var handle=mutex=new Mutex(true,@"Local\LastLightOutpostLauncher"+(settings.Repository=="OWNER/REPO"?"Demo":""),out var first);
            if(!first)return 0;
            return app.Run(new MainWindow(settings));
        }catch(Exception e){
            if(args is ["--render",_]){Console.Error.WriteLine(e);return 1;}
            MessageBox.Show("The launcher could not open. Close the game and try again. Your files are still in place.\n\n"+e.GetType().Name,"Last Light Outpost");return 1;
        }
#endif
    }
#if UPGRADE_TEST
    static int TestUpgrade(){
        var here=Environment.ProcessPath!;
        if(Safe.VersionOf(here)=="1.0.1"){
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(here)!,"restarted.txt"),"OK");Upgrade.Ready();Thread.Sleep(2500);return 0;
        }
        var url=Environment.GetEnvironmentVariable("TEST_URL")!;
        string file=Path.Combine(Path.GetDirectoryName(here)!,"github",Manifest.Exe);
        var m=new Manifest(2,"0.0.1","2026-01-01",new("1.0.1",Safe.Hash(file)),"LastLight.exe",null,[],[],null,[]);
        using var transfer=new Transfer(true);
        return Upgrade.Try(transfer,m,url+"/"+Manifest.Exe,()=>{},()=>{},default).GetAwaiter().GetResult()?0:1;
    }
#endif
}
public sealed class Vault(string directory)
{
    readonly object gate=new();
    string FileFor(string host)=>Path.Combine(directory,"access-"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(host)))+".bin");
    public string? Get(string host){
        lock(gate){
            var path=FileFor(host);
            if(!File.Exists(path))return null;
            try{return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),Encoding.UTF8.GetBytes(host),DataProtectionScope.CurrentUser));}
            catch(CryptographicException){return null;}
        }
    }
    public void Set(string host,string code){
        lock(gate){
            var path=FileFor(host);
            var raw=Encoding.UTF8.GetBytes(code);
            try{
                var encrypted=ProtectedData.Protect(raw,Encoding.UTF8.GetBytes(host),DataProtectionScope.CurrentUser);
                using var stream=Safe.Create(path);stream.Write(encrypted);
            }finally{CryptographicOperations.ZeroMemory(raw);}
        }
    }
    public void Forget(string host){lock(gate)File.Delete(FileFor(host));}
}
