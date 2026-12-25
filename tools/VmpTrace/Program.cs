using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using X1XPortalClient.Abstractions;

// VmpTrace Ã¢â‚¬â€ dynamic trace of what the Widevine CDM asks the OS during
// VerifyCdmHost_0.  We IAT-hook the CDM's imports of the module/path APIs and
// log every call (arguments + results) while we invoke VerifyCdmHost_0 with the
// normal Chrome host files.

internal static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    private static async Task<int> Main()
    {
        ChromeWidevineCdm.Log = s => Console.WriteLine(s);
        Environment.SetEnvironmentVariable("X1X_ENABLE_VMP", "1");
        Environment.SetEnvironmentVariable("X1X_VMP_WAIT_MS", "1500");

        if (Environment.GetEnvironmentVariable("X1X_VMP_FORGE") == "1")
        {
            WidevineCdmHost.FindChromeCdm();
            var (exePath, _, _, _) = WidevineCdmHost.BrowserHostFiles();
            var exeBytes = File.ReadAllBytes(exePath!);
            var pin = GCHandle.Alloc(exeBytes, GCHandleType.Pinned);
            IatHooks.KeepAlive.Add(pin);
            IatHooks.FakeMainModule = pin.AddrOfPinnedObject();
            Console.WriteLine($"forge: chrome.exe file bytes pinned at 0x{IatHooks.FakeMainModule:X} ({exeBytes.Length} bytes)");
        }

        ChromeWidevineCdm.OnModuleLoaded = h =>
        {
            Console.WriteLine($"OnModuleLoaded 0x{h:X}");
            IatHooks.Install(h);
            var pt = Environment.GetEnvironmentVariable("X1X_VMP_PATCH_TRUE");
            if (!string.IsNullOrEmpty(pt)) IatHooks.PatchTrue(h, Convert.ToInt32(pt, 16));
        };

        if (Environment.GetEnvironmentVariable("X1X_VMP_GUARD") == "1") IatHooks.ArmPageGuard();
        var cdm = WidevineCdmHost.TryCreate(out var err);
        Console.WriteLine("cdm: " + (cdm is null ? err : cdm.GetType().Name));
        if (cdm is null) return 1;

        // official Widevine test-content PSSH ("tears")
        var pssh = Convert.FromBase64String("AAAARHBzc2gAAAAA7e+LqXnWSs6jyCfc1R0h7QAAACQIARIBNRoNd2lkZXZpbmVfdGVzdCIKMjAxNV90ZWFycyoCU0Q=");
        var challenge = cdm.Challenge(pssh);
        Console.WriteLine($"challenge -> {challenge.Length} bytes");
        IatHooks.PrintNativeRets();
        IatHooks.PrintFaults();

        using var http = new HttpClient();
        for (var round = 1; round <= 6; round++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://proxy.widevine.com/proxy")
                { Content = new ByteArrayContent(challenge) };
                req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                using var resp = await http.SendAsync(req);
                var body = await resp.Content.ReadAsByteArrayAsync();
                Console.WriteLine($"POST round {round}: {(int)resp.StatusCode} -> {body.Length} bytes");
                if (!resp.IsSuccessStatusCode) break;
                File.WriteAllBytes(Path.Combine(Path.GetTempPath(), $"vmp_lic_round{round}.bin"), body);
                var next = cdm.Update(body);
                Console.WriteLine($"Update -> {(next is null ? "null (done)" : next.Length + " bytes")}");
                if (next is null) break;
                challenge = next;
            }
            catch (Exception ex) { Console.WriteLine($"round {round} failed: {ex.Message}"); break; }
        }

        if (cdm is ChromeWidevineCdm cc)
            Console.WriteLine("usable keys: " + cc.UsableKeyIds.Count);

        cdm.Dispose();
        Console.WriteLine("done");
        return 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetModuleFileNameW(IntPtr hModule, IntPtr lpFilename, uint nSize);
}

internal static unsafe class IatHooks
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint GetModuleFileNameWDel(IntPtr hModule, IntPtr lpFilename, uint nSize);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetModuleHandleWDel(IntPtr lpModuleName);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetModuleHandleADel(IntPtr lpModuleName);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool GetModuleHandleExWDel(uint dwFlags, IntPtr lpModuleName, out IntPtr phModule);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint GetFinalPathNameByHandleWDel(IntPtr hFile, IntPtr lpszFilePath, uint cchFilePath, uint dwFlags);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint GetFullPathNameWDel(IntPtr lpFileName, uint nBufferLength, IntPtr lpBuffer, IntPtr lpFilePart);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint QueryDosDeviceWDel(IntPtr lpDeviceName, IntPtr lpTargetPath, uint ucchMax);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr RtlPcToFileHeaderDel(IntPtr pcValue, out IntPtr baseOfImage);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr VirtualQueryDel(IntPtr lpAddress, IntPtr lpBuffer, UIntPtr dwLength);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetProcAddressDel(IntPtr hModule, IntPtr lpProcName);

    private static GetModuleFileNameWDel? _oGmfnw;
    private static GetModuleHandleWDel? _oGmhw;
    private static GetModuleHandleADel? _oGmha;
    private static GetModuleHandleExWDel? _oGmhew;
    private static GetFinalPathNameByHandleWDel? _oGfpn;
    private static GetFullPathNameWDel? _oGfpnw;
    private static QueryDosDeviceWDel? _oQdd;
    private static RtlPcToFileHeaderDel? _oRtlPc;
    private static VirtualQueryDel? _oVq;
    private static GetProcAddressDel? _oGpa;

    // keep delegates alive
    private static readonly List<Delegate> Keep = new();

    private static uint HookGetModuleFileNameW(IntPtr hModule, IntPtr lpFilename, uint nSize)
    {
        var r = _oGmfnw!(hModule, lpFilename, nSize);
        var s = lpFilename == IntPtr.Zero ? "(null)" : Marshal.PtrToStringUni(lpFilename) ?? "";
        Console.WriteLine($"[iat] GetModuleFileNameW(hModule=0x{hModule:X}) -> {r} '{s}'");
        return r;
    }
    public static IntPtr FakeMainModule;
    public static IntPtr CdmModuleBase;
    public static readonly List<GCHandle> KeepAlive = new();
    public static IntPtr NativeModule;
    public static readonly Dictionary<string, IntPtr> Slots = new();
    public static readonly Dictionary<string, IntPtr> OrigRaw = new();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string p);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr h, string name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetOrigDel(int which, IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetNDel();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetTagDel(int i);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr GetRetDel(int i);

    private static void InstallNativeHooks()
    {
        if (Environment.GetEnvironmentVariable("X1X_VMP_NATIVEHOOKS") != "1") return;
        var nd = LoadLibraryW(Path.Combine(AppContext.BaseDirectory, "vmpnt.dll"));
        Console.WriteLine($"[iat] native hooks dll -> 0x{nd:X}");
        if (nd == IntPtr.Zero) return;
        NativeModule = nd;
        var setOrig = (SetOrigDel)Marshal.GetDelegateForFunctionPointer(GetProcAddress(nd, "SetOrig"), typeof(SetOrigDel));
        var hGfpn = GetProcAddress(nd, "hook_gfpn");
        var hQdd = GetProcAddress(nd, "hook_qdd");
        if (Slots.TryGetValue("GetFinalPathNameByHandleW", out var s1) && OrigRaw.TryGetValue("GetFinalPathNameByHandleW", out var o1))
        {
            setOrig(1, o1);
            Patch(s1, hGfpn);
            Console.WriteLine("[iat] native hook installed: GetFinalPathNameByHandleW");
        }
        if (Slots.TryGetValue("QueryDosDeviceW", out var s2) && OrigRaw.TryGetValue("QueryDosDeviceW", out var o2))
        {
            setOrig(2, o2);
            Patch(s2, hQdd);
            Console.WriteLine("[iat] native hook installed: QueryDosDeviceW");
        }
    }

    public static void PrintNativeRets()
    {
        if (NativeModule == IntPtr.Zero) return;
        var getN = (GetNDel)Marshal.GetDelegateForFunctionPointer(GetProcAddress(NativeModule, "GetN"), typeof(GetNDel));
        var getTag = (GetTagDel)Marshal.GetDelegateForFunctionPointer(GetProcAddress(NativeModule, "GetTag"), typeof(GetTagDel));
        var getRet = (GetRetDel)Marshal.GetDelegateForFunctionPointer(GetProcAddress(NativeModule, "GetRet"), typeof(GetRetDel));
        var n = getN();
        Console.WriteLine($"NATIVERET count={n}");
        for (var i = 0; i < n; i++)
        {
            var ret = getRet(i);
            Console.WriteLine($"NATIVERET [{i}] tag={getTag(i)} ret=0x{ret:X} rva=0x{(long)ret - (long)CdmModuleBase:X}");
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Void0Del();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Int0Del();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr Ptr1Del(int i);

    public static void ArmPageGuard()
    {
        var nd = LoadLibraryW(Path.Combine(AppContext.BaseDirectory, "vmpnt.dll"));
        if (nd == IntPtr.Zero) { Console.WriteLine("[guard] cannot load vmpnt.dll"); return; }
        NativeModule = nd;
        var arm = (Void0Del)Marshal.GetDelegateForFunctionPointer(GetProcAddress(nd, "ArmGuard"), typeof(Void0Del));
        arm();
        Console.WriteLine("[guard] PEB/Ldr/ProcessParameters pages armed");
    }

    public static void PrintFaults()
    {
        if (NativeModule == IntPtr.Zero) return;
        var getN = (Int0Del)Marshal.GetDelegateForFunctionPointer(GetProcAddress(NativeModule, "GetFaultN"), typeof(Int0Del));
        var getAddr = (Ptr1Del)Marshal.GetDelegateForFunctionPointer(GetProcAddress(NativeModule, "GetFaultAddr"), typeof(Ptr1Del));
        var getRip = (Ptr1Del)Marshal.GetDelegateForFunctionPointer(GetProcAddress(NativeModule, "GetFaultRip"), typeof(Ptr1Del));
        var n = getN();
        Console.WriteLine($"GUARD faults={n}");
        for (var i = 0; i < n && i < 200; i++)
            Console.WriteLine($"GUARD [{i}] rip=0x{getRip(i):X} rva=0x{(long)getRip(i) - (long)CdmModuleBase:X} addr=0x{getAddr(i):X}");
    }

    [DllImport("kernel32.dll")]
    private static extern ushort RtlCaptureStackBackTrace(uint FramesToSkip, uint FramesToCapture, IntPtr[] BackTrace, out uint BackTraceHash);

    private static void DumpStack(string tag)
    {
        var frames = new IntPtr[32];
        var n = RtlCaptureStackBackTrace(0, 32, frames, out _);
        Console.WriteLine($"STACK {tag}: {n} frames");
        for (var i = 0; i < n; i++)
            if (frames[i] != IntPtr.Zero)
                Console.WriteLine($"STACK frame[{i}] = 0x{frames[i]:X}");
    }

    private static IntPtr HookGetModuleHandleW(IntPtr lpModuleName)
    {
        if (lpModuleName == IntPtr.Zero) DumpStack("GetModuleHandleW(NULL)");
        if (lpModuleName == IntPtr.Zero && FakeMainModule != IntPtr.Zero)
        {
            Console.WriteLine($"[iat] GetModuleHandleW(NULL) -> FORGED 0x{FakeMainModule:X}");
            return FakeMainModule;
        }
        var r = _oGmhw!(lpModuleName);
        var s = lpModuleName == IntPtr.Zero ? "(NULL)" : Marshal.PtrToStringUni(lpModuleName) ?? "";
        Console.WriteLine($"[iat] GetModuleHandleW('{s}') -> 0x{r:X}");
        return r;
    }
    private static IntPtr HookGetModuleHandleA(IntPtr lpModuleName)
    {
        var r = _oGmha!(lpModuleName);
        var s = lpModuleName == IntPtr.Zero ? "(NULL)" : Marshal.PtrToStringAnsi(lpModuleName) ?? "";
        Console.WriteLine($"[iat] GetModuleHandleA('{s}') -> 0x{r:X}");
        return r;
    }
    private static bool HookGetModuleHandleExW(uint dwFlags, IntPtr lpModuleName, out IntPtr phModule)
    {
        var r = _oGmhew!(dwFlags, lpModuleName, out phModule);
        var s = lpModuleName == IntPtr.Zero ? "(NULL)" : Marshal.PtrToStringUni(lpModuleName) ?? "";
        Console.WriteLine($"[iat] GetModuleHandleExW(flags=0x{dwFlags:X}, '{s}') -> {r} h=0x{phModule:X}");
        return r;
    }
    private static uint HookGetFinalPathNameByHandleW(IntPtr hFile, IntPtr lpszFilePath, uint cchFilePath, uint dwFlags)
    {
        var r = _oGfpn!(hFile, lpszFilePath, cchFilePath, dwFlags);
        var s = r > 0 ? Marshal.PtrToStringUni(lpszFilePath) ?? "" : "";
        Console.WriteLine($"[iat] GetFinalPathNameByHandleW(hFile=0x{hFile:X}) -> {r} '{s}'");
        return r;
    }
    private static uint HookGetFullPathNameW(IntPtr lpFileName, uint nBufferLength, IntPtr lpBuffer, IntPtr lpFilePart)
    {
        var r = _oGfpnw!(lpFileName, nBufferLength, lpBuffer, lpFilePart);
        Console.WriteLine($"[iat] GetFullPathNameW('{Marshal.PtrToStringUni(lpFileName)}') -> {r}");
        return r;
    }
    private static uint HookQueryDosDeviceW(IntPtr lpDeviceName, IntPtr lpTargetPath, uint ucchMax)
    {
        var r = _oQdd!(lpDeviceName, lpTargetPath, ucchMax);
        Console.WriteLine($"[iat] QueryDosDeviceW('{(lpDeviceName == IntPtr.Zero ? "?" : Marshal.PtrToStringUni(lpDeviceName))}') -> {r}");
        return r;
    }
    private static IntPtr HookRtlPcToFileHeader(IntPtr pcValue, out IntPtr baseOfImage)
    {
        var r = _oRtlPc!(pcValue, out baseOfImage);
        Console.WriteLine($"[iat] RtlPcToFileHeader(pc=0x{pcValue:X}) -> base=0x{r:X}");
        return r;
    }
    private static IntPtr HookVirtualQuery(IntPtr lpAddress, IntPtr lpBuffer, UIntPtr dwLength)
    {
        var r = _oVq!(lpAddress, lpBuffer, dwLength);
        if (r != IntPtr.Zero)
        {
            var baseAddr = Marshal.ReadIntPtr(lpBuffer);
            var regionSize = Marshal.ReadIntPtr(lpBuffer, 24);
            Console.WriteLine($"[iat] VirtualQuery(0x{lpAddress:X}) -> base=0x{baseAddr:X} size=0x{regionSize:X}");
        }
        return r;
    }
    private static IntPtr HookGetProcAddress(IntPtr hModule, IntPtr lpProcName)
    {
        var r = _oGpa!(hModule, lpProcName);
        var nm = (ulong)lpProcName < 0x10000
            ? "ordinal " + (long)lpProcName
            : (Marshal.PtrToStringAnsi(lpProcName) ?? "?");
        if (r == IntPtr.Zero && nm == "GetHandleVerifier" && hModule == FakeMainModule && CdmModuleBase != IntPtr.Zero)
        {
            // pretend the main module exports 'our own' GetHandleVerifier (as chrome.exe does in Chrome)
            r = _oGpa!(CdmModuleBase, lpProcName);
            Console.WriteLine($"[iat] GetProcAddress(FORGED, 'GetHandleVerifier') -> FORGED 0x{r:X} (CDM's own export)");
        }
        Console.WriteLine($"[iat] GetProcAddress(0x{hModule:X}, '{nm}') -> 0x{r:X}");
        return r;
    }

    public static void Install(IntPtr moduleBase)
    {
        CdmModuleBase = moduleBase;
        byte* p = (byte*)moduleBase;
        int lfanew = *(int*)(p + 0x3c);
        byte* opt = p + lfanew + 24;
        uint importRva = *(uint*)(opt + 112 + 8); // DataDirectory[1].VirtualAddress (PE32+)
        Console.WriteLine($"[iat] import dir rva 0x{importRva:X}");
        var desc = p + importRva;
        while (true)
        {
            uint iltRva = *(uint*)desc;
            uint nameRva = *(uint*)(desc + 12);
            uint iatRva = *(uint*)(desc + 16);
            if (nameRva == 0) break;
            var dllName = Marshal.PtrToStringAnsi((IntPtr)(p + nameRva)) ?? "";
            var ilt = (ulong*)(p + (iltRva != 0 ? iltRva : iatRva));
            var iat = (IntPtr*)(p + iatRva);
            Console.WriteLine($"[iat] dll {dllName}: ilt=0x{iltRva:X} iat=0x{iatRva:X}");
            var dbg = 0;
            for (var i = 0; ilt[i] != 0; i++)
            {
                if (dbg < 3 && (ilt[i] & 0x8000000000000000UL) == 0)
                    Console.WriteLine($"[iat]   sample import: {Marshal.PtrToStringAnsi((IntPtr)(p + (long)ilt[i] + 2))}");
                dbg++;
                if ((ilt[i] & 0x8000000000000000UL) != 0) continue;
                var nm = Marshal.PtrToStringAnsi((IntPtr)(p + (long)ilt[i] + 2));
                if (nm is null) continue;
                if (nm.Contains("Module", StringComparison.Ordinal) || nm.Contains("Path", StringComparison.Ordinal))
                    Console.WriteLine($"[iat] candidate name: '{nm}'");
                var ours = GetHookPtr(nm, iat[i]);
                if (ours == IntPtr.Zero) continue;
                Slots[nm] = (IntPtr)(iat + i);
                OrigRaw[nm] = iat[i];
                Patch((IntPtr)(iat + i), ours);
                Console.WriteLine($"[iat] hooked {dllName}!{nm} at 0x{(long)(iat + i):X}");
            }
            Console.WriteLine($"[iat]   total import names={dbg}");
            desc += 20;
        }
        InstallNativeHooks();
    }

    private static void Patch(IntPtr slot, IntPtr replacement)
    {
        VirtualProtect(slot, (UIntPtr)8, 0x04 /*PAGE_READWRITE*/, out var old);
        *(IntPtr*)slot = replacement;
        VirtualProtect(slot, (UIntPtr)8, old, out _);
    }

    public static void PatchTrue(IntPtr moduleBase, int rva)
    {
        var p = (byte*)moduleBase + rva;
        VirtualProtect((IntPtr)p, (UIntPtr)8, 0x40 /*PAGE_EXECUTE_READWRITE*/, out var old);
        p[0] = 0xB0; p[1] = 0x01; p[2] = 0xC3; // mov al,1; ret
        VirtualProtect((IntPtr)p, (UIntPtr)8, old, out _);
        Console.WriteLine($"[patch] forced true at rva 0x{rva:X}");
    }

    private static IntPtr GetHookPtr(string name, IntPtr orig)
    {
        switch (name)
        {
            case "GetModuleFileNameW":
                _oGmfnw = (GetModuleFileNameWDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetModuleFileNameWDel));
                return Add(new GetModuleFileNameWDel(HookGetModuleFileNameW));
            case "GetModuleHandleW":
                _oGmhw = (GetModuleHandleWDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetModuleHandleWDel));
                return Add(new GetModuleHandleWDel(HookGetModuleHandleW));
            case "GetModuleHandleA":
                _oGmha = (GetModuleHandleADel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetModuleHandleADel));
                return Add(new GetModuleHandleADel(HookGetModuleHandleA));
            case "GetModuleHandleExW":
                _oGmhew = (GetModuleHandleExWDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetModuleHandleExWDel));
                return Add(new GetModuleHandleExWDel(HookGetModuleHandleExW));
            case "GetFinalPathNameByHandleW":
                _oGfpn = (GetFinalPathNameByHandleWDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetFinalPathNameByHandleWDel));
                return Add(new GetFinalPathNameByHandleWDel(HookGetFinalPathNameByHandleW));
            case "GetFullPathNameW":
                _oGfpnw = (GetFullPathNameWDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetFullPathNameWDel));
                return Add(new GetFullPathNameWDel(HookGetFullPathNameW));
            case "QueryDosDeviceW":
                _oQdd = (QueryDosDeviceWDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(QueryDosDeviceWDel));
                return Add(new QueryDosDeviceWDel(HookQueryDosDeviceW));
            case "RtlPcToFileHeader":
                _oRtlPc = (RtlPcToFileHeaderDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(RtlPcToFileHeaderDel));
                return Add(new RtlPcToFileHeaderDel(HookRtlPcToFileHeader));
            case "VirtualQuery":
                _oVq = (VirtualQueryDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(VirtualQueryDel));
                return Add(new VirtualQueryDel(HookVirtualQuery));
            case "GetProcAddress":
                _oGpa = (GetProcAddressDel)Marshal.GetDelegateForFunctionPointer(orig, typeof(GetProcAddressDel));
                return Add(new GetProcAddressDel(HookGetProcAddress));
        }
        return IntPtr.Zero;
    }

    private static IntPtr Add(Delegate d) { Keep.Add(d); return Marshal.GetFunctionPointerForDelegate(d); }


    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);
}


