using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
namespace Outpost;

// Cuts a file where its contents say so, not every so many bytes. When something is put in, taken out or grows,
// only the parts around it are new; everything after it is found again although it has moved.
public static class Cutter
{
    public const int Least=2*1024*1024, Most=48*1024*1024; // about 10 MB on average
    const int Window=64;                                   // the last bytes that decide about a cut
    static readonly ulong[] Table=Enumerable.Range(0,256)
        .Select(i=>BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.ASCII.GetBytes("Last Light Outpost cut "+i)))).ToArray();

    // Length of the first part of these bytes.
    static int Cut(ReadOnlySpan<byte> bytes){
        if(bytes.Length<=Least)return bytes.Length;
        ref ulong table=ref MemoryMarshal.GetArrayDataReference(Table);
        ulong sum=0;
        for(int i=Least-Window;i<bytes.Length;i++){
            sum=(sum<<1)+System.Runtime.CompilerServices.Unsafe.Add(ref table,(nint)bytes[i]);
            if(i>=Least-1&&sum>>41==0)return i+1;
        }
        return bytes.Length;
    }
    // Hands over one part after the other. The bytes are only good until the next one is asked for.
    public static IEnumerable<ReadOnlyMemory<byte>> Parts(Stream input,CancellationToken token=default){
        var buffer=new byte[Most];
        int have=0;
        while(true){
            token.ThrowIfCancellationRequested();
            have+=input.ReadAtLeast(buffer.AsSpan(have),buffer.Length-have,false);
            if(have==0)yield break;
            int n=Cut(buffer.AsSpan(0,have));
            yield return buffer.AsMemory(0,n);
            have-=n;
            Buffer.BlockCopy(buffer,n,buffer,0,have);
        }
    }
    // Version 0.6.0 was cut every 64 MB. Such files are gone through once more to find what can be used again.
    public static bool Fixed(GameFile f)=>f.Parts.Any(p=>p.Size>Most);
}