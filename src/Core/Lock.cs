using System.Security.Cryptography;
using System.Text;
namespace Outpost;

// What the public release list says about the lock. The check only tells a right code from a wrong one.
public record LockInfo(int Rounds,string Check);

// Game parts lie on a public page, so they are locked with a code only friends have.
public sealed class Locker
{
    public const int Rounds=600000,Extra=28;    // nonce 12 + tag 16
    const string Letters="ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    readonly byte[] data,names;
    public Locker(string code,int rounds=Rounds){
        // The code itself carries 120 random bits. The slow step only helps against typing robots.
        var raw=Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Tidy(code)),Encoding.UTF8.GetBytes("Last Light Outpost parts 1"),rounds,HashAlgorithmName.SHA256,64);
        data=raw[..32];names=raw[32..];CryptographicOperations.ZeroMemory(raw);
    }
    public static string NewCode()=>string.Join('-',Enumerable.Range(0,6).Select(_=>RandomNumberGenerator.GetString(Letters,4)));
    // Friends may type it small, with blanks or without dashes.
    public static string Tidy(string code){
        var s=new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if(s.Length!=24||s.Any(c=>!Letters.Contains(c)))throw new AccessDenied();
        return s;
    }
    string Mark(string text)=>Convert.ToHexStringLower(HMACSHA256.HashData(names,Encoding.UTF8.GetBytes(text)));
    public LockInfo Info=>new(Rounds,Mark("right code"));
    public bool Fits(LockInfo i)=>CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Mark("right code")),Encoding.ASCII.GetBytes(i.Check));
    public string Name(string sha)=>Mark("part "+sha);
    public static string Place(Locker? key,string sha)=>key==null?Safe.Key(sha):"parts/"+key.Name(sha);
    public byte[] Close(string sha,ReadOnlySpan<byte> plain){
        var box=new byte[plain.Length+Extra];
        // One nonce per content: the same part always locks to the same bytes, so uploads can be compared.
        HMACSHA256.HashData(names,Encoding.UTF8.GetBytes("nonce "+sha)).AsSpan(0,12).CopyTo(box);
        using var aes=new AesGcm(data,16);
        aes.Encrypt(box.AsSpan(0,12),plain,box.AsSpan(28),box.AsSpan(12,16),Encoding.ASCII.GetBytes(sha));
        return box;
    }
    public byte[] Open(string sha,ReadOnlySpan<byte> box){
        if(box.Length<Extra)throw new InvalidDataException("A locked part is too short.");
        var plain=new byte[box.Length-Extra];
        using var aes=new AesGcm(data,16);
        try{aes.Decrypt(box[..12],box[28..],box[12..28],plain,Encoding.ASCII.GetBytes(sha));}
        catch(CryptographicException){throw new InvalidDataException("A locked part failed its check.");}
        return plain;
    }
}