using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Concurrent;
using Outpost;
sealed class Server:IDisposable
{
    readonly TcpListener listener;
    public string Url {get;}
    public volatile string Release="";
    public volatile string Nas="";
    public volatile bool Offline=false,Corrupt=false,Drop=false;
    public volatile string? Auth=null;
    public ConcurrentDictionary<string,int> Hits=new();
    int active;
    public int Peak;
    public Server(int port=0){
        listener=new(IPAddress.Loopback,port);listener.Start();
        Url="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port;
        _=Accept();
    }
    async Task Accept(){
        try{while(true){var c=await listener.AcceptTcpClientAsync();_=Task.Run(()=>Handle(c));}}catch(SocketException){}catch(ObjectDisposedException){}
    }
    async Task Handle(TcpClient c){
        using(c)try{
            await using var s=c.GetStream();
            using var reader=new StreamReader(s,Encoding.ASCII,leaveOpen:true);
            var path=(await reader.ReadLineAsync())!.Split(' ')[1].TrimStart('/');
            string? a=null;
            while(await reader.ReadLineAsync() is {Length:>0} line)
                if(line.StartsWith("Authorization: Basic "))a=line[21..];
            async Task Send(string status,long length)=>await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {length}\r\n\r\n"));
            if(Offline||path.StartsWith("down/")){await Send("503 Offline",0);return;}
            bool part=path.StartsWith("parts/")&&System.Text.RegularExpressions.Regex.IsMatch(path,"^parts/[a-f0-9]{2}/[a-f0-9]{64}$");
            if(!part && path is not ("manifest.json" or Manifest.Exe or "notes.md")){await Send("404 Missing",0);return;}
            if(part&&Auth!=null&&a!=Convert.ToBase64String(Encoding.UTF8.GetBytes(Auth))){await Send("401 Unauthorized",0);return;}
            var file=Safe.At(part?Nas:Path.Combine(Release,"github"),path);
            using var input=File.OpenRead(file);
            await Send("200 OK",input.Length);
            if(!part){await input.CopyToAsync(s);return;}
            Hits.AddOrUpdate(Path.GetFileName(path),1,(_,n)=>n+1);
            int n=Interlocked.Increment(ref active);Peak=Math.Max(Peak,n);
            try{
                await Task.Delay(35);
                if(Drop){await s.WriteAsync(new byte[5]);return;}
                if(Corrupt){input.ReadByte();await s.WriteAsync(new byte[]{(byte)(File.ReadAllBytes(file)[0]^1)});}
                await input.CopyToAsync(s);
            }finally{Interlocked.Decrement(ref active);}
        }catch(Exception){}
    }
    public void Dispose()=>listener.Stop();
}
