using System.Runtime.InteropServices;

namespace X1XPortalClient.Abstractions;

// Minimal copies of the CDM ABI helpers used by WidevineCdmHost.VerifyHost
// (the full CDM ABI lives in the WidevineNative CDM plugin).
// They are internal to each assembly; no type identity is shared.

/// <summary>cdm::HostFile — one file handed to VerifyCdmHost_0 (Windows: HANDLE).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmHostFile
{
    public IntPtr FilePath;   // wchar_t* (UTF-16, NUL-terminated)
    public IntPtr File;       // HANDLE
    public IntPtr SigFile;    // HANDLE
}

/// <summary>Reads NUL-terminated UTF-16 / ANSI strings from unmanaged memory.</summary>
internal static class NativeStrings
{
    public static string FromUtf16Ptr(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return "";
        var len = 0;
        while (Marshal.ReadByte(ptr, len) != 0) len++;
        return System.Text.Encoding.Unicode.GetString(new byte[len * 2], 0, len * 2);
    }

    public static string FromAnsiPtr(IntPtr ptr) =>
        ptr == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(ptr) ?? "";

    public static IntPtr ToUtf16(string s)
    {
        var bytes = System.Text.Encoding.Unicode.GetBytes(s + "\0");
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }
}
