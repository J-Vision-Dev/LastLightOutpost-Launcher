using System.Diagnostics;
namespace Outpost;
public static class Upgrade
{
    // Both renames stay in the same directory. Never replace a caller-supplied path.
    public static async Task<bool> Try(Transfer net,Manifest m,string url,Action release,Action reclaim,CancellationToken token){
        string current=Environment.ProcessPath!;
        if(!Path.GetFileName(current).Equals(Manifest.Exe,StringComparison.OrdinalIgnoreCase) ||
           Version.Parse(m.Launcher.Version)<=Version.Parse(Safe.VersionOf(current)))return false;
        string suffix=Guid.NewGuid().ToString("N");
        string next=current+"."+suffix+".exe",backup=current+"."+suffix+".old";
        await net.Launcher(url,next,m.Launcher.Sha256,token);
        try{
            if(Safe.VersionOf(next)!=m.Launcher.Version)throw new InvalidDataException("Unexpected launcher version.");
            using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,"Local\\LastLight-"+suffix);
            var info=new ProcessStartInfo(current){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(current)!};
            info.Environment["LASTLIGHT_RESTART"]=suffix;
            File.Move(current,backup);
            bool unlocked=false;
            try{
                File.Move(next,current);
                release();unlocked=true;
                using var child=Process.Start(info)??throw new IOException();
                if(!await Task.Run(()=>ready.WaitOne(25000))){
                    if(!child.HasExited){child.Kill();child.WaitForExit(5000);}
                    throw new IOException("The updated launcher could not start.");
                }
                return true;
            }catch{
                if(File.Exists(current))File.Move(current,next);
                File.Move(backup,current);
                if(unlocked)reclaim();
                throw;
            }
        }finally{if(File.Exists(next))File.Delete(next);}
    }
    public static void Ready(){
        string? id=Environment.GetEnvironmentVariable("LASTLIGHT_RESTART");
        Environment.SetEnvironmentVariable("LASTLIGHT_RESTART",null);
        if(!Guid.TryParseExact(id,"N",out _))return;
        if(EventWaitHandle.TryOpenExisting("Local\\LastLight-"+id,out var ev)){
            using(ev)ev.Set();
            _=Task.Run(async()=>{
                string backup=Environment.ProcessPath+"."+id+".old";
                for(int i=0;i<30;i++){
                    await Task.Delay(1000);
                    try{File.Delete(backup);return;}catch(IOException){}catch(UnauthorizedAccessException){}
                }
            });
        }
    }
}
