#nullable enable
using System.Runtime.InteropServices;

namespace F10Recorder;

internal static class NoticeHostTrust
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfo
    {
        public uint Size;
        public nint Path, Handle, Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public nint Policy, Callback;
        public uint Ui, Revocation, Choice;
        public nint File;
        public uint Action;
        public nint State, Url;
        public uint Flags, Context;
        public nint SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);

    // Check the pinned image without UI or network retrieval. Windows still
    // enforces UIAccess policy at launch. This is not a publisher allowlist.
    internal static bool IsTrusted(FileStream image)
    {
        Guid action = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var info = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>() };
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(),
            Ui = 2, // WTD_UI_NONE
            Choice = 1, // WTD_CHOICE_FILE
            Flags = 0x1000 // WTD_CACHE_ONLY_URL_RETRIEVAL
        };
        try
        {
            info.Path = Marshal.StringToCoTaskMemUni(image.Name);
            info.Handle = image.SafeFileHandle.DangerousGetHandle();
            data.File = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
            Marshal.StructureToPtr(info, data.File, false);
            return WinVerifyTrust(-1, ref action, ref data) == 0;
        }
        finally
        {
            GC.KeepAlive(image);
            Marshal.FreeHGlobal(data.File);
            Marshal.FreeCoTaskMem(info.Path);
        }
    }
}
