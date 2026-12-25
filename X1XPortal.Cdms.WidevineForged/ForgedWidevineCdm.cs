using System.Runtime.InteropServices;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Widevine CDM host backed by the native <c>x1xwvforge.dll</c>.
///
/// The native side runs Google's widevinecdm.dll in a forged VMP environment:
/// it maps the signed chrome.exe image into our own process, calls
/// VerifyCdmHost_0 / CreateCdmInstance through trampolines in chrome.exe's
/// code caves, points the PEB image fields at chrome.exe and supplies a fake
/// GetHandleVerifier object.  The CDM then emits VmpData with
/// call_chain_file_indexes=[2,0] and current_process_file_index=0, and the
/// licence server answers field 10 = 5
/// (PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED).
///
/// The forgery (PEB writes, IAT patch, code-cave trampolines) lives entirely
/// in C++ — see <c>native/x1xwvforge.cpp</c> and tools/VmpNative/VMP_FINDINGS.md.
/// </summary>
public sealed class ForgedWidevineCdm : IWidevineCdm, IWidevineKeyInventory, IWidevineCdmInfo
{
    private const string Dll = "x1xwvforge.dll";

    /// <summary>IWidevineCdmInfo: name shown by the host UI.</summary>
    public string DisplayName => "Widevine CDM (forged VMP host)";

    private IntPtr _handle;
    private readonly object _gate = new();

    [DllImport(Dll, CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr x1xwv_create(string cdmPath, string browserExe, string browserDll,
        string exeSig, string dllSig);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int x1xwv_challenge(IntPtr h, byte[] pssh, uint psshLen,
        out IntPtr output, out uint outLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int x1xwv_update(IntPtr h, byte[] response, uint responseLen,
        out IntPtr output, out uint outLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int x1xwv_decrypt(IntPtr h, byte[] sample, uint sampleLen,
        byte[] keyId, uint keyIdLen, byte[] iv, uint ivLen,
        int[] subsamples, uint numSubsamples, out IntPtr output, out uint outLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void x1xwv_free(IntPtr p);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void x1xwv_destroy(IntPtr h);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int x1xwv_key_count(IntPtr h);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr x1xwv_last_error();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int x1xwv_usable_key_count();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr x1xwv_usable_key(int i, out uint len);

    /// <summary>Optional trace hook (same convention as ChromeWidevineCdm.Log).</summary>
    public static Action<string>? Log;

    private static string LastError()
    {
        var p = x1xwv_last_error();
        return p == IntPtr.Zero ? "" : (Marshal.PtrToStringAnsi(p) ?? "");
    }

    public ForgedWidevineCdm()
        : this(WidevineCdmHost.FindChromeCdm()
               ?? throw new WidevineCdmException("no Chrome/Edge widevinecdm.dll found")) { }

    public ForgedWidevineCdm(string cdmPath)
    {
        var (exe, dll, exeSig, dllSig) = WidevineCdmHost.BrowserHostFiles();
        if (exe is null || dll is null || exeSig is null || dllSig is null)
            throw new WidevineCdmException("VMP host files (chrome.exe/chrome.dll and their .sig) not found next to the CDM.");

        Log?.Invoke($"ForgedWidevineCdm: create cdm={cdmPath} exe={exe} dll={dll}");
        _handle = x1xwv_create(cdmPath, exe, dll, exeSig, dllSig);
        if (_handle == IntPtr.Zero)
            throw new WidevineCdmException("forged Widevine host failed: " + LastError());
        Log?.Invoke("ForgedWidevineCdm: created (forged VMP host verified)");
    }

    /// <summary>Number of keys reported by the last OnSessionKeysChange.</summary>
    public int KeyCount => _handle == IntPtr.Zero ? 0 : x1xwv_key_count(_handle);

    /// <summary>KIDs the CDM reported as usable after the last Update.</summary>
    public IReadOnlyList<byte[]> UsableKeyIds
    {
        get
        {
            lock (_gate)
            {
                var list = new List<byte[]>();
                var n = x1xwv_usable_key_count();
                for (var i = 0; i < n; i++)
                {
                    var p = x1xwv_usable_key(i, out var len);
                    if (p == IntPtr.Zero || len == 0) continue;
                    var b = new byte[len];
                    Marshal.Copy(p, b, 0, (int)len);
                    list.Add(b);
                }
                return list;
            }
        }
    }

    public byte[] Challenge(ReadOnlySpan<byte> psshBox)
    {
        var pssh = psshBox.ToArray();
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) throw new WidevineCdmException("forged CDM is disposed");
            var rc = x1xwv_challenge(_handle, pssh, (uint)pssh.Length, out var ptr, out var len);
            if (rc != 0) throw new WidevineCdmException("forged CDM Challenge failed: " + LastError());
            return CopyAndFree(ptr, len);
        }
    }

    public byte[]? Update(ReadOnlySpan<byte> licenseResponse)
    {
        var response = licenseResponse.ToArray();
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) throw new WidevineCdmException("forged CDM is disposed");
            var rc = x1xwv_update(_handle, response, (uint)response.Length, out var ptr, out var len);
            if (rc < 0) throw new WidevineCdmException("forged CDM Update failed: " + LastError());
            if (rc == 0) return null;
            return CopyAndFree(ptr, len);
        }
    }

    public byte[] Decrypt(ReadOnlySpan<byte> sample, ReadOnlySpan<byte> keyId, ReadOnlySpan<byte> iv,
        ReadOnlySpan<CencSubsample> subsamples)
    {
        var sampleArr = sample.ToArray();
        var kidArr = keyId.ToArray();
        var ivArr = iv.ToArray();
        var subsArr = new int[subsamples.Length * 2];
        for (var i = 0; i < subsamples.Length; i++)
        {
            subsArr[i * 2] = subsamples[i].ClearBytes;
            subsArr[i * 2 + 1] = subsamples[i].EncryptedBytes;
        }
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) throw new WidevineCdmException("forged CDM is disposed");
            var rc = x1xwv_decrypt(_handle, sampleArr, (uint)sampleArr.Length,
                kidArr, (uint)kidArr.Length, ivArr, (uint)ivArr.Length,
                subsArr, (uint)subsamples.Length, out var ptr, out var len);
            if (rc != 0) throw new WidevineCdmException("forged CDM Decrypt failed: " + LastError());
            return CopyAndFree(ptr, len);
        }
    }

    private static byte[] CopyAndFree(IntPtr ptr, uint len)
    {
        try
        {
            var buf = new byte[len];
            if (len > 0) Marshal.Copy(ptr, buf, 0, (int)len);
            return buf;
        }
        finally
        {
            if (ptr != IntPtr.Zero) x1xwv_free(ptr);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) return;
            x1xwv_destroy(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
