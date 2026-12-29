using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Outpost;
public sealed class AccessDenied():Exception("This access code does not fit. Check it, or ask the person who invited you.");
public sealed record ProgressInfo(string Step,long Done,long Total,double Rate=0);
public sealed class Transfer(bool local=false):IDisposable
{
    readonly HttpClient http=new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(35)};
    public Locker? Key {get;set;}
    public Action<ProgressInfo> Report {get;set;}=_=>{};
    public volatile int LimitMiB;
    readonly Stopwatch elapsed=new();
    long bytes,total;
    readonly object gate=new();
    long next;
    public void Begin(long size){
        bytes=0;total=size;elapsed.Restart();next=0;
        Report(new("Downloading",0,total));
    }
    async Task Tick(int count,CancellationToken token){
        int wait=0;
        lock(gate){
            bytes+=count;
            var limit=LimitMiB;
            if(limit>0){
                next=Math.Max(next,elapsed.Elapsed.Ticks)+(long)(count*(double)TimeSpan.TicksPerSecond/(limit*1048576d));
                wait=(int)Math.Max(0,(next-elapsed.Elapsed.Ticks)/10000);
            }
            Report(new("Downloading",bytes,total,bytes/Math.Max(.1,elapsed.Elapsed.TotalSeconds)));
        }
        if(wait>0)await Task.Delay(wait,token);
    }
    async Task<HttpResponseMessage> Open(string url,bool part,CancellationToken token){
        for(int i=0;i<6;i++){
            token.ThrowIfCancellationRequested();
            var uri=new Uri(url);
            if(i==0)Safe.Address(uri.GetLeftPart(UriPartial.Path),local);
            else if(!(uri.Scheme=="https"||local&&uri.IsLoopback)||uri.UserInfo!="")throw new InvalidDataException("Unsafe redirect.");
            using var req=new HttpRequestMessage(HttpMethod.Get,uri);
            req.Headers.UserAgent.ParseAdd("LastLightLauncher/1.0");
            var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
            if((int)res.StatusCode is >=300 and <400 && res.Headers.Location!=null){
                url=new Uri(uri,res.Headers.Location).AbsoluteUri;res.Dispose();continue;
            }
            if(res.StatusCode!=HttpStatusCode.OK){
                var status=res.StatusCode;res.Dispose();throw new HttpRequestException("Download unavailable.",null,status);
            }
            return res;
        }
        throw new HttpRequestException("Too many redirects.");
    }
    async Task Receive(string url,Stream dest,long max,bool part,CancellationToken token){
        using var res=await Open(url,part,token);
        if(res.Content.Headers.ContentLength>max)throw new InvalidDataException("Download too large.");
        await using var input=await res.Content.ReadAsStreamAsync(token);
        byte[] buffer=new byte[131072];
        long read=0;
        using var stall=CancellationTokenSource.CreateLinkedTokenSource(token);
        while(true){
            stall.CancelAfter(TimeSpan.FromSeconds(35));
            int n=await input.ReadAsync(buffer,stall.Token);
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
            if(n==0)break;
            if((read+=n)>max)throw new InvalidDataException("Download too large.");
            await dest.WriteAsync(buffer.AsMemory(0,n),token);
            if(part && total>0)await Tick(n,token);
        }
    }
    public async Task<string> Text(string url,CancellationToken token){
        using var data=new MemoryStream();await Receive(url,data,16*1024*1024,false,token);
        return Encoding.UTF8.GetString(data.ToArray()).TrimStart('\uFEFF');
    }
    public async Task<Manifest> Latest(string url,CancellationToken token){
        var m=JsonSerializer.Deserialize<Manifest>(await Text(url,token),Safe.Json)??throw new InvalidDataException();
        m.Check(local);return m;
    }
    public async Task Launcher(string url,string path,string hash,CancellationToken token){
        var output=Safe.Create(path);
        try{
            await using(var dest=output)await Receive(url,dest,256*1024*1024,false,token);
            if(Safe.Hash(path)!=hash)throw new InvalidDataException("Launcher download failed its check.");
        }catch{if(File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))File.Delete(path);throw;}
    }
    public async Task Fetch(Part p,string[] sources,string path,CancellationToken token){
        Exception? last=null;
        string name=Key is {} k?k.Name(p.Sha256):Safe.Key(p.Sha256);
        for(int pass=0;pass<3;pass++){
            foreach(var source in sources){
                token.ThrowIfCancellationRequested();
                var tmp=path+".partial";
                try{
                    Safe.NoLink(tmp);File.Delete(tmp);
                    await using(var dest=Safe.Create(tmp))
                        await Receive(source.TrimEnd('/')+"/"+name,dest,p.Size+(Key==null?0:Locker.Extra),true,token);
                    if(Key!=null){    // a part that has arrived is unlocked to the end, even when somebody pauses now
                        var plain=Key.Open(p.Sha256,await File.ReadAllBytesAsync(tmp));
                        await File.WriteAllBytesAsync(tmp,plain);
                    }
                    if(!Safe.Matches(tmp,p.Size,p.Sha256))throw new InvalidDataException("A downloaded part failed verification.");
                    File.Move(tmp,path,true);return;
                }catch(Exception ex)when(!token.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException){
                    if(ex is IOException && (ex.HResult&65535) is 112 or 39)throw;
                    last=ex;
                    if(File.Exists(tmp)){lock(gate)bytes=Math.Max(0,bytes-new FileInfo(tmp).Length);}
                }finally{Safe.NoLink(tmp);File.Delete(tmp);}
            }
            if(pass<2)await Task.Delay(500*(pass+1),token);
        }
        throw last!;
    }
    public void Dispose()=>http.Dispose();
}
