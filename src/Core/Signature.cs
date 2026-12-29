using System.Runtime.InteropServices;
namespace Outpost;

// Windows' Smart App Control stops programs without a signature it can trust. So a release with one never leaves this computer.
public static class Signature
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FileInfoW{public int Size;[MarshalAs(UnmanagedType.LPWStr)]public string Path;public nint Handle,Subject;}
    [StructLayout(LayoutKind.Sequential)]
    struct Data{public int Size;public nint Policy,Sip;public int Ui,Revocation,Choice;public nint File;public int State;public nint StateData,Url;public int Flags,Context;public nint Settings;}
    [DllImport("wintrust.dll",ExactSpelling=true)]
    static extern int WinVerifyTrust(nint window,ref Guid action,ref Data data);

    // Is it signed, unchanged since, and does the certificate lead to somebody Windows trusts?
    public static bool Good(string path){
        var file=new FileInfoW{Size=Marshal.SizeOf<FileInfoW>(),Path=path};
        nint mem=Marshal.AllocHGlobal(file.Size);
        Marshal.StructureToPtr(file,mem,false);
        try{
            var action=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var data=new Data{Size=Marshal.SizeOf<Data>(),Ui=2,Revocation=0,Choice=1,File=mem,State=1};
            int result=WinVerifyTrust(-1,ref action,ref data);
            data.State=2;WinVerifyTrust(-1,ref action,ref data);
            return result==0;
        }finally{Marshal.DestroyStructure<FileInfoW>(mem);Marshal.FreeHGlobal(mem);}
    }
    public static string[] Missing(IEnumerable<string> files)=>files
        .Where(f=>Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll"&&!Good(f)).ToArray();
}