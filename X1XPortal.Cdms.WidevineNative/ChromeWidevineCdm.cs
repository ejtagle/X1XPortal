using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace X1XPortalClient.Abstractions;

// ─────────────────────────────────────────────────────────────────────────────
// ChromeWidevineCdm — drives Google's native Widevine CDM (widevinecdm.dll)
// through its exported C API, exactly like Chromium's media::CdmAdapter does:
//
//   InitializeCdmModule_4()            (module init, once)
//   CreateCdmInstance(version, "com.widevine.alpha", GetCdmHost, userData)
//   cdm->Initialize(...)               → Host::OnInitialized
//   cdm->CreateSessionAndGenerateRequest(promise, Temporary, Cenc, pssh, size)
//                                       → Host::OnResolveNewSessionPromise
//                                       → Host::OnSessionMessage(challenge)
//   cdm->UpdateSession(promise, sessionId, response, size)
//                                       → Host::OnResolvePromise (keys loaded)
//   cdm->Decrypt(InputBuffer_2, DecryptedBlock)   → clear sample
//
// Vtable layout follows Chromium's content_decryption_module.h (CDM interface
// versions 10–12, Host versions 10–12).
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Native exports of widevinecdm.dll.</summary>
internal static class WidevineNative
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    public static extern IntPtr LoadLibraryA(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    public static extern IntPtr GetProcAddress(IntPtr module, string name);

    // void InitializeCdmModule_4()
    public static Action? GetInitialize(IntPtr module)
    {
        var p = GetProcAddress(module, "InitializeCdmModule_4");
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(Action)) as Action;
    }

    // void DeinitializeCdmModule()
    public static Action? GetDeinitialize(IntPtr module)
    {
        var p = GetProcAddress(module, "DeinitializeCdmModule");
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(Action)) as Action;
    }

    // const char* GetCdmVersion()
    public static string GetVersionString(IntPtr module)
    {
        var p = GetProcAddress(module, "GetCdmVersion");
        if (p == IntPtr.Zero) return "";
        var f = Marshal.GetDelegateForFunctionPointer<GetCdmVersionFunc>(p);
        return NativeStrings.FromAnsiPtr(f());
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate IntPtr GetCdmVersionFunc();
}

/// <summary>cdm::ContentDecryptionModule vtable slots (identical for versions
/// 10, 11 and 12 — the only difference is the config struct passed to
/// InitializeVideoDecoder).</summary>
internal static class CdmVtbl
{
    public const int Initialize = 0;
    public const int GetStatusForPolicy = 1;
    public const int SetServerCertificate = 2;
    public const int CreateSessionAndGenerateRequest = 3;
    public const int LoadSession = 4;
    public const int UpdateSession = 5;
    public const int CloseSession = 6;
    public const int RemoveSession = 7;
    public const int TimerExpired = 8;
    public const int Decrypt = 9;
    public const int InitializeAudioDecoder = 10;
    public const int InitializeVideoDecoder = 11;
    public const int DeinitializeDecoder = 12;
    public const int ResetDecoder = 13;
    public const int DecryptAndDecodeFrame = 14;
    public const int DecryptAndDecodeSamples = 15;
    public const int OnPlatformChallengeResponse = 16;
    public const int OnQueryOutputProtectionStatus = 17;
    public const int OnStorageId = 18;
    public const int Destroy = 19;
}

/// <summary>cdm::Host_10 / Host_11 / Host_12 vtable slots.</summary>
internal static class HostVtbl
{
    public const int Allocate = 0;
    public const int SetTimer = 1;
    public const int GetCurrentWallTime = 2;
    public const int OnInitialized = 3;
    public const int OnResolveKeyStatusPromise = 4;
    public const int OnResolveNewSessionPromise = 5;
    public const int OnResolvePromise = 6;
    public const int OnRejectPromise = 7;
    public const int OnSessionMessage = 8;
    public const int OnSessionKeysChange = 9;
    public const int OnExpirationChange = 10;
    public const int OnSessionClosed = 11;
    public const int SendPlatformChallenge = 12;
    public const int EnableOutputProtection = 13;
    public const int QueryOutputProtectionStatus = 14;
    public const int OnDeferredInitializationDone = 15;
    public const int CreateFileIO = 16;
    public const int RequestStorageId = 17;
    public const int ReportMetrics = 18;   // Host_11/12 only
}

// ── CDM interface delegate signatures ──
internal delegate void CdmInitializeDelegate(IntPtr self,
    [MarshalAs(UnmanagedType.I1)] bool allowDistinctiveIdentifier,
    [MarshalAs(UnmanagedType.I1)] bool allowPersistentState,
    [MarshalAs(UnmanagedType.I1)] bool useHwSecureCodecs);
internal delegate void CdmGetStatusForPolicyDelegate(IntPtr self, uint promiseId, ref CdmPolicy policy);
internal delegate void CdmSetServerCertificateDelegate(IntPtr self, uint promiseId, IntPtr data, uint dataSize);
internal delegate void CdmCreateSessionDelegate(IntPtr self, uint promiseId, CdmSessionType sessionType,
    CdmInitDataType initDataType, IntPtr initData, uint initDataSize);
internal delegate void CdmLoadSessionDelegate(IntPtr self, uint promiseId, CdmSessionType sessionType,
    IntPtr sessionId, uint sessionIdSize);
internal delegate void CdmUpdateSessionDelegate(IntPtr self, uint promiseId, IntPtr sessionId, uint sessionIdSize,
    IntPtr response, uint responseSize);
internal delegate void CdmCloseSessionDelegate(IntPtr self, uint promiseId, IntPtr sessionId, uint sessionIdSize);
internal delegate void CdmRemoveSessionDelegate(IntPtr self, uint promiseId, IntPtr sessionId, uint sessionIdSize);
internal delegate void CdmTimerExpiredDelegate(IntPtr self, IntPtr context);
internal delegate CdmStatus CdmDecryptDelegate(IntPtr self, ref CdmInputBuffer2 buffer, IntPtr decryptedBlock);
internal delegate CdmStatus CdmInitializeAudioDecoderDelegate(IntPtr self, IntPtr config);
internal delegate CdmStatus CdmInitializeVideoDecoderDelegate(IntPtr self, IntPtr config);
internal delegate void CdmDeinitializeDecoderDelegate(IntPtr self, CdmStreamType decoderType);
internal delegate void CdmResetDecoderDelegate(IntPtr self, CdmStreamType decoderType);
internal delegate CdmStatus CdmDecryptAndDecodeFrameDelegate(IntPtr self, ref CdmInputBuffer2 buffer, IntPtr videoFrame);
internal delegate CdmStatus CdmDecryptAndDecodeSamplesDelegate(IntPtr self, ref CdmInputBuffer2 buffer, IntPtr audioFrames);
internal delegate void CdmOnPlatformChallengeResponseDelegate(IntPtr self, IntPtr response);
internal delegate void CdmOnQueryOutputProtectionStatusDelegate(IntPtr self, uint result, uint linkMask, uint protectionMask);
internal delegate void CdmOnStorageIdDelegate(IntPtr self, uint version, IntPtr storageId, uint storageIdSize);
internal delegate void CdmDestroyDelegate(IntPtr self);

// ── Host delegate signatures ──
internal delegate IntPtr HostAllocateDelegate(IntPtr self, uint capacity);
internal delegate void HostSetTimerDelegate(IntPtr self, long delayMs, IntPtr context);
internal delegate double HostGetCurrentWallTimeDelegate(IntPtr self);
internal delegate void HostOnInitializedDelegate(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool success);
internal delegate void HostOnResolveKeyStatusPromiseDelegate(IntPtr self, uint promiseId, CdmKeyStatus keyStatus);
internal delegate void HostOnResolveNewSessionPromiseDelegate(IntPtr self, uint promiseId, IntPtr sessionId, uint sessionIdSize);
internal delegate void HostOnResolvePromiseDelegate(IntPtr self, uint promiseId);
internal delegate void HostOnRejectPromiseDelegate(IntPtr self, uint promiseId, CdmException exception,
    uint systemCode, IntPtr errorMessage, uint errorMessageSize);
internal delegate void HostOnSessionMessageDelegate(IntPtr self, IntPtr sessionId, uint sessionIdSize,
    CdmMessageType messageType, IntPtr message, uint messageSize);
internal delegate void HostOnSessionKeysChangeDelegate(IntPtr self, IntPtr sessionId, uint sessionIdSize,
    [MarshalAs(UnmanagedType.I1)] bool hasAdditionalUsableKey, IntPtr keysInfo, uint keysInfoCount);
internal delegate void HostOnExpirationChangeDelegate(IntPtr self, IntPtr sessionId, uint sessionIdSize, double newExpiryTime);
internal delegate void HostOnSessionClosedDelegate(IntPtr self, IntPtr sessionId, uint sessionIdSize);
internal delegate void HostSendPlatformChallengeDelegate(IntPtr self, IntPtr serviceId, uint serviceIdSize,
    IntPtr challenge, uint challengeSize);
internal delegate void HostEnableOutputProtectionDelegate(IntPtr self, uint desiredProtectionMask);
internal delegate void HostQueryOutputProtectionStatusDelegate(IntPtr self);
internal delegate void HostOnDeferredInitializationDoneDelegate(IntPtr self, CdmStreamType streamType, CdmStatus decoderStatus);
internal delegate IntPtr HostCreateFileIODelegate(IntPtr self, IntPtr client);
internal delegate void HostRequestStorageIdDelegate(IntPtr self, uint version);
internal delegate void HostReportMetricsDelegate(IntPtr self, uint metricName, ulong value);

[StructLayout(LayoutKind.Sequential)]
internal struct CdmPolicy
{
    public uint MinHdcpVersion;
}

internal delegate IntPtr GetCdmHostFuncDelegate(int hostInterfaceVersion, IntPtr userData);

/// <summary>
/// One Widevine CDM instance backed by Google's native widevinecdm.dll.
/// Implements <see cref="IWidevineCdm"/>: the host drives the standard
/// Challenge → Update → Decrypt flow through the CDM's vtable.
/// </summary>
public sealed class ChromeWidevineCdm : IWidevineCdm, IWidevineKeyInventory, IWidevineCdmInfo
{
    private static readonly TimeSpan CallbackTimeout = TimeSpan.FromSeconds(30);

    // ── module state (shared by every instance) ──
    private static readonly object ModuleGate = new();
    private static IntPtr _module;
    private static Action? _initializeModule;
    private static Action? _deinitializeModule;
    private static string _cdmVersion = "";

    /// <summary>Optional trace hook (set by the host app / test harness).</summary>
    public static Action<string>? Log;

    // ── instance state ──
    private IntPtr _cdm;              // ContentDecryptionModule_* instance
    private int _cdmInterfaceVersion; // 10, 11 or 12
    private long _userDataId;         // registry key passed to the CDM as user_data
    private readonly object _lock = new();
    private string _cdmBasePath = ""; // base directory handed to CreateFileIO

    // Chromium's CdmAdapter requires every CDM call and every host callback to
    // happen on the SAME thread (CHECK(task_runner_->BelongsToCurrentThread())).
    // Our callers use async/await, so continuations can hop between thread-pool
    // threads. Marshal every CDM entry point onto one dedicated thread: the CDM
    // calls host callbacks synchronously on that thread while the call is in
    // flight, so one thread is all it needs.
    private readonly BlockingCollection<Action> _cdmWork = new();
    private readonly ManualResetEventSlim _cdmThreadReady = new(false);
    private volatile int _cdmThreadId;

    // Instances by userData token: the CDM stores the token handed to
    // CreateCdmInstance and passes it back on every host callback.
    private static readonly Dictionary<long, ChromeWidevineCdm> Instances = new();
    private static long _nextUserDataId;

    private string? _sessionId;
    private uint _nextPromiseId = 1;
    private bool _disposed;

    // async results delivered through the Host callbacks
    private readonly TaskCompletionSource<bool> _initTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<uint, TaskCompletionSource<string>> _pending = new();

    // Session messages (OnSessionMessage) arrive in rounds: the CDM may emit a
    // certificate/individualization request first, then (after UpdateSession
    // resolves it) the actual license request. Queue them so Challenge/Update
    // can drain them in order.
    private readonly Queue<byte[]> _messages = new();

    public string CdmVersion => _cdmVersion;

    /// <summary>IWidevineCdmInfo: name shown by the host UI.</summary>
    public string DisplayName => "Chrome Widevine CDM";

    /// <summary>Parameterless constructor used by the CDM plugin loader
    /// (plugins\cdm\*.dll): discovers the installed Chrome/Edge CDM.</summary>
    public ChromeWidevineCdm()
        : this(WidevineCdmHost.FindChromeCdm()
               ?? throw new WidevineCdmException("no Chrome/Edge widevinecdm.dll found")) { }

    public ChromeWidevineCdm(string cdmPath)
    {
        StartCdmThread();
        RunOnCdmThread(() => { InitializeCore(cdmPath); return 0; }, "CDM initialization");
    }

    private void StartCdmThread()
    {
        var thread = new Thread(() =>
        {
            _cdmThreadId = Environment.CurrentManagedThreadId;
            _cdmThreadReady.Set();
            foreach (var work in _cdmWork.GetConsumingEnumerable())
                work();
        })
        {
            IsBackground = true,
            Name = "WidevineCDM",
        };
        thread.Start();
        _cdmThreadReady.Wait();
    }

    /// <summary>Runs <paramref name="func"/> on the single CDM thread (inline if
    /// already there) and returns its result. Exceptions are rethrown on the
    /// caller's thread.</summary>
    private T RunOnCdmThread<T>(Func<T> func, string what)
    {
        if (Environment.CurrentManagedThreadId == _cdmThreadId)
            return func();

        using var done = new ManualResetEventSlim(false);
        T result = default!;
        Exception? error = null;
        _cdmWork.Add(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        });
        if (!done.Wait(CallbackTimeout))
            throw new WidevineCdmException($"CDM thread timed out during {what}");
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    private void RunOnCdmThread(Action action, string what) =>
        RunOnCdmThread(() => { action(); return 0; }, what);

    private void InitializeCore(string cdmPath)
    {
        Log?.Invoke($"ctor: LoadLibrary {cdmPath}");
        EnsureModule(cdmPath);
        Log?.Invoke($"ctor: module loaded, version={_cdmVersion}");

        // Base directory handed to CreateFileIO for persistent storage (matches
        // Kodi's cdm_base_path_). Use a dedicated subdirectory so the CDM's
        // per-origin files never collide with anything else.
        _cdmBasePath = System.IO.Path.Combine(AppContext.BaseDirectory, "cdm_storage") + System.IO.Path.DirectorySeparatorChar;
        try { System.IO.Directory.CreateDirectory(_cdmBasePath); } catch { /* best effort */ }
        Log?.Invoke($"ctor: CDM base path = {_cdmBasePath}");

        // The key system string, NUL-terminated, as Chromium passes it.
        var ks = System.Text.Encoding.UTF8.GetBytes("com.widevine.alpha");
        var ksPtr = Marshal.AllocHGlobal(ks.Length + 1);
        Marshal.Copy(ks, 0, ksPtr, ks.Length);
        Marshal.WriteByte(ksPtr, ks.Length, 0);

        var createPtr = WidevineNative.GetProcAddress(_module, "CreateCdmInstance");
        if (createPtr == IntPtr.Zero)
            throw new WidevineCdmException("widevinecdm.dll does not export CreateCdmInstance");
        var createCdm = Marshal.GetDelegateForFunctionPointer(createPtr, typeof(CreateCdmInstanceFunc))
            is CreateCdmInstanceFunc create ? create
            : throw new WidevineCdmException("CreateCdmInstance delegate cast failed");

        _userDataId = Interlocked.Increment(ref _nextUserDataId);
        lock (Instances) Instances[_userDataId] = this;
        var userData = (IntPtr)_userDataId;
        InitHostDelegates();
        var getCdmHost = Marshal.GetFunctionPointerForDelegate(_getCdmHostDelegate!);
        Log?.Invoke($"ctor: calling CreateCdmInstance (userData={userData}, getCdmHost={getCdmHost})");

        _cdmInterfaceVersion = 0;
        foreach (var version in new[] { 12, 11, 10 })
        {
            var ptr = create(version, ksPtr, (uint)ks.Length, getCdmHost, userData);
            Log?.Invoke($"ctor: CreateCdmInstance({version}) -> {ptr}");
            if (ptr != IntPtr.Zero)
            {
                _cdm = ptr;
                _cdmInterfaceVersion = version;
                break;
            }
        }
        if (_cdm == IntPtr.Zero)
            throw new WidevineCdmException("CreateCdmInstance returned null for com.widevine.alpha");
        Log?.Invoke($"ctor: created CDM interface version {_cdmInterfaceVersion}");

        // Initialize(allow_distinctive_identifier, allow_persistent_state, use_hw_secure_codecs)
        // → the CDM responds with Host::OnInitialized. No other CDM call may be
        // made before that (Chromium waits on a CdmInitializedPromise).
        var init = VtblSlot<CdmInitializeDelegate>(_cdm, CdmVtbl.Initialize);
        Log?.Invoke($"ctor: calling Initialize (slot {CdmVtbl.Initialize})");
        init(_cdm, false, false, false);
        Log?.Invoke($"ctor: Initialize returned, waiting for OnInitialized");
        if (!_initTcs.Task.Wait(CallbackTimeout))
            throw new WidevineCdmException("CDM initialization timed out (Host::OnInitialized never arrived)");
        if (!_initTcs.Task.Result)
            throw new WidevineCdmException("CDM reported initialization failure");
        Log?.Invoke($"ctor: initialized (interface {_cdmInterfaceVersion})");
    }

    private delegate IntPtr CreateCdmInstanceFunc(int version, IntPtr keySystem, uint keySystemSize,
        IntPtr getCdmHostFunc, IntPtr userData);

    private static IntPtr GetCdmHostThunk(int hostInterfaceVersion, IntPtr userData)
    {
        // userData is the registry token of the ChromeWidevineCdm instance; the
        // CDM stores it and passes it back on every host callback.
        lock (Instances)
        {
            if (!Instances.TryGetValue((long)userData, out var cdm))
                return IntPtr.Zero;
            Log?.Invoke($"  [host] GetCdmHost requested version {hostInterfaceVersion}");
            return cdm.BuildHostForVersion(hostInterfaceVersion);
        }
    }

    /// <summary>Builds the Host object for the requested host interface version
    /// (10, 11 or 12). MSVC ABI: the object's first field is a pointer to the
    /// vtable (a separate array of function pointers); the CDM calls the host
    /// virtuals with this = the object pointer.</summary>
    // Keep every host-callback delegate alive for the lifetime of this CDM
    // instance: when a delegate is collected, the native thunk its vtable slot
    // points to is freed too (and the CDM later calls into freed memory).
    private Delegate[] _hostDelegates = Array.Empty<Delegate>();
    private GetCdmHostFuncDelegate? _getCdmHostDelegate;

    private void InitHostDelegates()
    {
        _hostDelegates = new Delegate[]
        {
            (HostAllocateDelegate)Host_Allocate,
            (HostSetTimerDelegate)Host_SetTimer,
            (HostGetCurrentWallTimeDelegate)Host_GetCurrentWallTime,
            (HostOnInitializedDelegate)Host_OnInitialized,
            (HostOnResolveKeyStatusPromiseDelegate)Host_OnResolveKeyStatusPromise,
            (HostOnResolveNewSessionPromiseDelegate)Host_OnResolveNewSessionPromise,
            (HostOnResolvePromiseDelegate)Host_OnResolvePromise,
            (HostOnRejectPromiseDelegate)Host_OnRejectPromise,
            (HostOnSessionMessageDelegate)Host_OnSessionMessage,
            (HostOnSessionKeysChangeDelegate)Host_OnSessionKeysChange,
            (HostOnExpirationChangeDelegate)Host_OnExpirationChange,
            (HostOnSessionClosedDelegate)Host_OnSessionClosed,
            (HostSendPlatformChallengeDelegate)Host_SendPlatformChallenge,
            (HostEnableOutputProtectionDelegate)Host_EnableOutputProtection,
            (HostQueryOutputProtectionStatusDelegate)Host_QueryOutputProtectionStatus,
            (HostOnDeferredInitializationDoneDelegate)Host_OnDeferredInitializationDone,
            (HostCreateFileIODelegate)Host_CreateFileIO,
            (HostRequestStorageIdDelegate)Host_RequestStorageId,
            (HostReportMetricsDelegate)Host_ReportMetrics,
        };
        _getCdmHostDelegate = GetCdmHostThunk;
    }

    private IntPtr BuildHostForVersion(int version)
    {
        var vtbl = Marshal.AllocHGlobal((HostVtbl.ReportMetrics + 1) * IntPtr.Size);
        for (var i = 0; i < _hostDelegates.Length; i++)
            Marshal.WriteIntPtr(vtbl, i * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_hostDelegates[i]));

        // The object handed to the CDM: vptr at offset 0.
        var obj = Marshal.AllocHGlobal(IntPtr.Size);
        Marshal.WriteIntPtr(obj, 0, vtbl);
        return obj;
    }

    /// <summary>
    /// Windows VMP ("blessed" signature) requires the CDM's host-file list to
    /// contain the process's own executable. Our app is not VMP-signed, so when
    /// we hand the CDM Chrome's genuinely signed host files, the CDM compares
    /// GetModuleFileNameW(NULL) with them and reports PLATFORM_TAMPERED.
    /// Rewriting the PEB's ImagePathName makes that API report the blessed
    /// chrome.exe path. Only used for the diagnostic experiment.
    /// </summary>
    private static class ProcessImagePath
    {
        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr h, int cls, byte[] info, int len, out int retLen);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr addr, IntPtr size, uint prot, out uint oldProtect);

        public static bool TryPatchTo(string target)
        {
            try
            {
                var pbi = new byte[48];
                NtQueryInformationProcess(new IntPtr(-1), 0, pbi, 48, out _);
                var peb = (IntPtr)BitConverter.ToInt64(pbi, 8);
                var pp = Marshal.ReadIntPtr(peb + 0x20);
                var buf = Marshal.ReadIntPtr(pp + 0x68);
                var max = Marshal.ReadInt16(pp + 0x62);
                var nb = System.Text.Encoding.Unicode.GetBytes(target);
                if (nb.Length + 2 > max) return false;
                VirtualProtect(buf, (IntPtr)max + 2, 4 /*PAGE_READWRITE*/, out _);
                Marshal.Copy(nb, 0, buf, nb.Length);
                Marshal.WriteInt16(buf, nb.Length, 0);
                VirtualProtect(pp + 0x60, (IntPtr)16, 4, out _);
                Marshal.WriteInt16(pp + 0x60, (short)nb.Length);
                Marshal.WriteInt16(pp + 0x62, (short)(nb.Length + 2));
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    // ── module loading ──

    private static void EnsureModule(string cdmPath)
    {
        lock (ModuleGate)
        {
            if (_module != IntPtr.Zero) return;
            _module = WidevineNative.LoadLibraryW(cdmPath);
            if (_module == IntPtr.Zero)
                throw new WidevineCdmException($"LoadLibrary failed for {cdmPath} (Win32 error {Marshal.GetLastWin32Error()})");

            // Chromium loads dxva2.dll before the CDM uses Output Protection Manager.
            WidevineNative.LoadLibraryA("dxva2.dll");

            _initializeModule = WidevineNative.GetInitialize(_module);
            _deinitializeModule = WidevineNative.GetDeinitialize(_module);
            if (_initializeModule is null)
                throw new WidevineCdmException("widevinecdm.dll does not export InitializeCdmModule_4");
            _cdmVersion = WidevineNative.GetVersionString(_module);
            Log?.Invoke($"  [module] version={_cdmVersion}");

            // VMP host verification (Chromium: CdmHostFiles::InitVerification),
            // before the module init: the CDM checks the signatures of the host
            // browser files so the license server trusts the environment.
            var (exe, dll, exeSig, dllSig) = WidevineCdmHost.BrowserHostFiles();
            Log?.Invoke($"  [module] VMP host files: exe={exe ?? "(null)"} dll={dll ?? "(null)"} exeSig={exeSig ?? "(null)"} dllSig={dllSig ?? "(null)"}");
            // VerifyCdmHost_0 marks this host (a custom .NET app, not a
            // Chrome-signed binary) as PLATFORM_TAMPERED and DRMToday then
            // rejects the license with HTTP 403 / x-dt-resp-code 10001.
            // Kodi's inputstream.adaptive likewise skips the VMP check.
            // Default: skip. Set X1X_ENABLE_VMP=1 to try host verification.
            var skipVmp = Environment.GetEnvironmentVariable("X1X_SKIP_VMP") == "1"
                || Environment.GetEnvironmentVariable("X1X_ENABLE_VMP") != "1";
            var fakeImage = Environment.GetEnvironmentVariable("X1X_FAKE_IMAGE_PATH");
            if (!string.IsNullOrEmpty(fakeImage))
            {
                var ok = ProcessImagePath.TryPatchTo(fakeImage);
                Log?.Invoke($"  [module] PEB ImagePathName -> {fakeImage} ({ok})");
            }
            var verified = skipVmp ? false : WidevineCdmHost.VerifyHost(_module, cdmPath, exe, dll, exeSig, dllSig);
            Log?.Invoke($"  [module] VerifyCdmHost_0 -> {verified}{(skipVmp ? " (skipped)" : "")}");

            // Module-level init, once per process (Chromium: CdmModule::InitializeCdmModule).
            _initializeModule.Invoke();
            Log?.Invoke("  [module] InitializeCdmModule_4 done");
        }
    }

    // ── Host callbacks ──

    private IntPtr Host_Allocate(IntPtr self, uint capacity)
    {
        var buf = new CdmBufferImpl(capacity);
        Log?.Invoke($"  [host] Allocate({capacity}) -> {buf.Self}");
        return buf.Self;
    }

    private void Host_SetTimer(IntPtr self, long delayMs, IntPtr context)
    {
        Log?.Invoke($"  [host] SetTimer delay={delayMs}ms context={context}");
        var delay = delayMs < 0 ? 0 : delayMs;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > 0)
                    await Task.Delay((int)Math.Min(delay, int.MaxValue)).ConfigureAwait(false);
            }
            catch { /* ignore */ }
            try { RunOnCdmThread(() => TimerExpiredCore(context), "TimerExpired"); }
            catch (Exception ex) { Log?.Invoke($"  [host] TimerExpired failed: {ex.Message}"); }
        });
    }

    private void TimerExpiredCore(IntPtr context)
    {
        if (_disposed || _cdm == IntPtr.Zero) return;
        var expired = VtblSlot<CdmTimerExpiredDelegate>(_cdm, CdmVtbl.TimerExpired);
        expired(_cdm, context);
    }

    private double Host_GetCurrentWallTime(IntPtr self) =>
        (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

    private void Host_OnInitialized(IntPtr self, bool success) => _initTcs.TrySetResult(success);

    private void Host_OnResolveKeyStatusPromise(IntPtr self, uint promiseId, CdmKeyStatus keyStatus) { }

    private void Host_OnResolveNewSessionPromise(IntPtr self, uint promiseId, IntPtr sessionId, uint sessionIdSize)
    {
        var id = NativeStrings.FromAnsiPtr(sessionId);
        Log?.Invoke($"  [host] OnResolveNewSessionPromise promise={promiseId} sessionId='{id}' (size={sessionIdSize})");
        lock (_lock)
        {
            if (_pending.TryGetValue(promiseId, out var tcs))
            {
                _pending.Remove(promiseId);
                tcs.TrySetResult(id);
            }
        }
    }

    private void Host_OnResolvePromise(IntPtr self, uint promiseId)
    {
        Log?.Invoke($"  [host] OnResolvePromise promise={promiseId}");
        lock (_lock)
        {
            if (_pending.TryGetValue(promiseId, out var tcs))
            {
                _pending.Remove(promiseId);
                tcs.TrySetResult("");
            }
        }
    }

    private void Host_OnRejectPromise(IntPtr self, uint promiseId, CdmException exception, uint systemCode,
        IntPtr errorMessage, uint errorMessageSize)
    {
        var msg = NativeStrings.FromAnsiPtr(errorMessage);
        Log?.Invoke($"  [host] OnRejectPromise promise={promiseId} exception={(uint)exception} systemCode={systemCode} message='{msg}' (size={errorMessageSize})");
        lock (_lock)
        {
            if (_pending.TryGetValue(promiseId, out var tcs))
            {
                _pending.Remove(promiseId);
                tcs.TrySetException(new WidevineCdmException(
                    $"CDM rejected promise {promiseId}: {msg} (exception {(uint)exception}, system code {systemCode})"));
            }
        }
    }

    private void Host_OnSessionMessage(IntPtr self, IntPtr sessionId, uint sessionIdSize,
        CdmMessageType messageType, IntPtr message, uint messageSize)
    {
        var data = new byte[messageSize];
        if (messageSize > 0 && message != IntPtr.Zero) Marshal.Copy(message, data, 0, (int)messageSize);
        Log?.Invoke($"  [host] OnSessionMessage session='{NativeStrings.FromAnsiPtr(sessionId)}' type={(int)messageType} size={messageSize} head={Convert.ToHexString(data.AsSpan(0, Math.Min(16, data.Length)).ToArray())}");
        lock (_lock)
        {
            _messages.Enqueue(data);
        }
    }

    private void Host_OnSessionKeysChange(IntPtr self, IntPtr sessionId, uint sessionIdSize,
        bool hasAdditionalUsableKey, IntPtr keysInfo, uint keysInfoCount)
    {
        Log?.Invoke($"  [host] OnSessionKeysChange session='{NativeStrings.FromAnsiPtr(sessionId)}' hasAdditionalUsableKey={hasAdditionalUsableKey} keys={keysInfoCount}");
        // Dump each key id + status.
        if (keysInfo != IntPtr.Zero && keysInfoCount > 0)
        {
            for (uint i = 0; i < keysInfoCount; i++)
            {
                var info = Marshal.PtrToStructure<CdmKeyInformation>(keysInfo + (nint)(i * Marshal.SizeOf<CdmKeyInformation>()));
                var kid = new byte[info.KeyIdSize];
                if (info.KeyId != IntPtr.Zero && info.KeyIdSize > 0) Marshal.Copy(info.KeyId, kid, 0, (int)info.KeyIdSize);
                Log?.Invoke($"    key[{i}] kid={Convert.ToHexString(kid)} status={(int)info.Status} systemCode={info.SystemCode}");
                if (info.Status == CdmKeyStatus.Usable && kid.Length > 0)
                    lock (_lock) { if (!_usableKeyIds.Any(k => k.AsSpan().SequenceEqual(kid))) _usableKeyIds.Add(kid); }
            }
        }
    }

    private readonly List<byte[]> _usableKeyIds = new();

    /// <summary>KIDs the CDM reported as usable after the last Update.</summary>
    public IReadOnlyList<byte[]> UsableKeyIds { get { lock (_lock) return _usableKeyIds.ToArray(); } }

    private void Host_OnExpirationChange(IntPtr self, IntPtr sessionId, uint sessionIdSize, double newExpiryTime) { }

    private void Host_OnSessionClosed(IntPtr self, IntPtr sessionId, uint sessionIdSize) { }

    private void Host_SendPlatformChallenge(IntPtr self, IntPtr serviceId, uint serviceIdSize,
        IntPtr challenge, uint challengeSize) { }

    private void Host_EnableOutputProtection(IntPtr self, uint desiredProtectionMask)
    {
        Log?.Invoke($"  [host] EnableOutputProtection mask=0x{desiredProtectionMask:X8}");
        Host_QueryOutputProtectionStatus(self);
    }

    private void Host_QueryOutputProtectionStatus(IntPtr self)
    {
        // Report a successful query with an internal link and HDCP protection
        // (matches Kodi: kQuerySucceeded, kLinkTypeInternal, kProtectionHDCP).
        var fn = VtblSlot<CdmOnQueryOutputProtectionStatusDelegate>(_cdm, CdmVtbl.OnQueryOutputProtectionStatus);
        fn(_cdm, 0 /*kQuerySucceeded*/, 2 /*kLinkTypeInternal*/, 1 /*kProtectionHDCP*/);
        Log?.Invoke("  [host] QueryOutputProtectionStatus -> OnQueryOutputProtectionStatus(succeeded, internal, HDCP)");
    }

    private void Host_OnDeferredInitializationDone(IntPtr self, CdmStreamType streamType, CdmStatus decoderStatus) { }

    private IntPtr Host_CreateFileIO(IntPtr self, IntPtr client)
    {
        var io = new CdmFileIoImpl(_cdmBasePath, client);
        Log?.Invoke($"  [host] CreateFileIO client={client} -> {io.Self} (base={_cdmBasePath})");
        return io.Self;
    }

    private void Host_RequestStorageId(IntPtr self, uint version)
    {
        // Hand the CDM an empty storage id (matches Kodi: OnStorageId(version, nullptr, 0)).
        var fn = VtblSlot<CdmOnStorageIdDelegate>(_cdm, CdmVtbl.OnStorageId);
        fn(_cdm, version, IntPtr.Zero, 0);
        Log?.Invoke($"  [host] RequestStorageId version={version} -> OnStorageId");
    }

    private void Host_ReportMetrics(IntPtr self, uint metricName, ulong value) { }

    // ── IWidevineCdm ──

    /// <summary>Builds the license challenge for a PSSH box. Returns the raw
    /// challenge bytes to POST to the license server.</summary>
    public byte[] Challenge(ReadOnlySpan<byte> psshBox)
    {
        var pssh = psshBox.ToArray();
        return RunOnCdmThread(() => ChallengeCore(pssh), "Challenge");
    }

    private byte[] ChallengeCore(byte[] psshBox)
    {
        var promiseId = _nextPromiseId++;
        var sessionTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _pending[promiseId] = sessionTcs;
        }

        var initData = Marshal.AllocHGlobal(psshBox.Length);
        Marshal.Copy(psshBox, 0, initData, psshBox.Length);

        var create = VtblSlot<CdmCreateSessionDelegate>(_cdm, CdmVtbl.CreateSessionAndGenerateRequest);
        Log?.Invoke($"Challenge: CreateSessionAndGenerateRequest promise={promiseId} pssh={psshBox.Length} bytes head={Convert.ToHexString(psshBox.AsSpan(0, Math.Min(16, psshBox.Length)).ToArray())}");
        create(_cdm, promiseId, CdmSessionType.Temporary, CdmInitDataType.Cenc, initData, (uint)psshBox.Length);

        // The CDM resolves the session (OnResolveNewSessionPromise) and then
        // emits the license request (OnSessionMessage) — wait for both.
        var sessionId = Wait(sessionTcs.Task, "session resolution");
        _sessionId = sessionId;
        var challenge = WaitMessage("license request message");
        Log?.Invoke($"Challenge: session='{sessionId}' challenge={challenge.Length} bytes");
        return challenge;
    }

    /// <summary>Feeds the license server response to the CDM and loads the keys.
    /// Returns the next challenge when the CDM emits a follow-up session message
    /// (e.g. the license request after a certificate round), or null when no
    /// further round is pending.</summary>
    public byte[]? Update(ReadOnlySpan<byte> licenseResponse)
    {
        var response = licenseResponse.ToArray();
        return RunOnCdmThread(() => UpdateCore(response), "Update");
    }

    private byte[]? UpdateCore(byte[] licenseResponse)
    {
        if (_sessionId is null)
            throw new WidevineCdmException("no CDM session — call Challenge first");

        var promiseId = _nextPromiseId++;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _pending[promiseId] = tcs;

        var sidBytes = System.Text.Encoding.UTF8.GetBytes(_sessionId);
        var sidPtr = Marshal.AllocHGlobal(sidBytes.Length + 1);
        Marshal.Copy(sidBytes, 0, sidPtr, sidBytes.Length);
        Marshal.WriteByte(sidPtr, sidBytes.Length, 0);

        var respPtr = Marshal.AllocHGlobal(licenseResponse.Length);
        Marshal.Copy(licenseResponse, 0, respPtr, licenseResponse.Length);

        Log?.Invoke($"Update: UpdateSession promise={promiseId} session='{_sessionId}' (len={sidBytes.Length}) response={licenseResponse.Length} bytes head={Convert.ToHexString(licenseResponse.AsSpan(0, Math.Min(16, licenseResponse.Length)).ToArray())}");
        var update = VtblSlot<CdmUpdateSessionDelegate>(_cdm, CdmVtbl.UpdateSession);
        update(_cdm, promiseId, sidPtr, (uint)sidBytes.Length, respPtr, (uint)licenseResponse.Length);

        Wait(tcs.Task, "license update");
        Log?.Invoke("Update: license update resolved");

        // The CDM may emit a follow-up session message (e.g. the license request
        // that follows a certificate/individualization round). Peek the queue
        // without consuming it so the caller can decide whether to continue.
        lock (_lock)
        {
            if (_messages.Count > 0)
            {
                var next = _messages.Peek();
                Log?.Invoke($"Update: follow-up session message pending ({next.Length} bytes)");
                return next;
            }
        }
        return null;
    }

    /// <summary>Waits for the next queued session message (OnSessionMessage).</summary>
    private byte[] WaitMessage(string what)
    {
        // Fast path: a message is already queued.
        lock (_lock)
        {
            if (_messages.Count > 0) return _messages.Dequeue();
        }
        // Slow path: wait up to the callback timeout for one to arrive.
        var deadline = DateTime.UtcNow + CallbackTimeout;
        while (true)
        {
            lock (_lock)
            {
                if (_messages.Count > 0) return _messages.Dequeue();
            }
            if (DateTime.UtcNow >= deadline)
                throw new WidevineCdmException($"CDM timed out waiting for {what}");
            Thread.Sleep(10);
        }
    }

    /// <summary>Decrypts one CENC sample. <paramref name="subsamples"/> describes
    /// the clear/encrypted spans inside the sample (empty = whole sample).</summary>
    public byte[] Decrypt(ReadOnlySpan<byte> sample, ReadOnlySpan<byte> keyId, ReadOnlySpan<byte> iv,
        ReadOnlySpan<CencSubsample> subsamples)
    {
        var sampleArr = sample.ToArray();
        var keyIdArr = keyId.ToArray();
        var ivArr = iv.ToArray();
        var subsArr = subsamples.ToArray();
        return RunOnCdmThread(() => DecryptCore(sampleArr, keyIdArr, ivArr, subsArr), "Decrypt");
    }

    private byte[] DecryptCore(byte[] sample, byte[] keyId, byte[] iv, CencSubsample[] subsamples)
    {
        var subs = subsamples.Length > 0
            ? subsamples
            : new[] { new CencSubsample(0, sample.Length) };
        var subsPtr = Marshal.AllocHGlobal(subs.Length * 8);
        for (var i = 0; i < subs.Length; i++)
        {
            Marshal.WriteInt32(subsPtr, i * 8, subs[i].ClearBytes);
            Marshal.WriteInt32(subsPtr, i * 8 + 4, subs[i].EncryptedBytes);
        }

        var dataPtr = Marshal.AllocHGlobal(sample.Length);
        Marshal.Copy(sample, 0, dataPtr, sample.Length);
        var kidPtr = keyId.Length > 0 ? Marshal.AllocHGlobal(keyId.Length) : IntPtr.Zero;
        if (kidPtr != IntPtr.Zero) Marshal.Copy(keyId, 0, kidPtr, keyId.Length);
        var ivPtr = iv.Length > 0 ? Marshal.AllocHGlobal(iv.Length) : IntPtr.Zero;
        if (ivPtr != IntPtr.Zero) Marshal.Copy(iv, 0, ivPtr, iv.Length);

        var block = new CdmDecryptedBlockImpl();
        var buffer = new CdmInputBuffer2
        {
            Data = dataPtr,
            DataSize = (uint)sample.Length,
            EncryptionScheme = CdmEncryptionScheme.Cenc,
            KeyId = kidPtr,
            KeyIdSize = (uint)keyId.Length,
            Iv = ivPtr,
            IvSize = (uint)iv.Length,
            Subsamples = subsPtr,
            NumSubsamples = (uint)subs.Length,
            Pattern = new CdmPattern { CryptByteBlock = 0, SkipByteBlock = 0 },
            Timestamp = 0,
        };

        var decrypt = VtblSlot<CdmDecryptDelegate>(_cdm, CdmVtbl.Decrypt);
        var status = decrypt(_cdm, ref buffer, block.Self);
        if (status != CdmStatus.Success)
            throw new WidevineCdmException($"CDM Decrypt failed with status {(int)status}");

        // The CDM filled the DecryptedBlock with an allocated Buffer.
        var getBuffer = VtblSlot<DecryptedBlockGetBufferDelegate>(block.Self, 1);
        var outBuf = getBuffer(block.Self);
        if (outBuf == IntPtr.Zero)
            throw new WidevineCdmException("CDM Decrypt produced no output buffer");

        var sizeFn = VtblSlot<BufferSizeDelegate>(outBuf, 4);
        var dataFn = VtblSlot<BufferDataDelegate>(outBuf, 2);
        var size = (int)sizeFn(outBuf);
        var result = new byte[size];
        Marshal.Copy(dataFn(outBuf), result, 0, size);
        return result;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        RunOnCdmThread(() =>
        {
            if (_cdm != IntPtr.Zero)
            {
                var destroy = VtblSlot<CdmDestroyDelegate>(_cdm, CdmVtbl.Destroy);
                destroy(_cdm);
                _cdm = IntPtr.Zero;
            }
        }, "Destroy");
    }

    private static T Wait<T>(Task<T> task, string what)
    {
        if (!task.Wait(CallbackTimeout))
            throw new WidevineCdmException($"CDM timed out waiting for {what}");
        return task.Result;
    }

    /// <summary>Reads vtable slot <paramref name="index"/> of a C++ object:
    /// the object's first field is the vtable pointer, the slot is the
    /// function pointer at that index inside the vtable.</summary>
    private static T VtblSlot<T>(IntPtr obj, int index) where T : class
    {
        var vtbl = Marshal.ReadIntPtr(obj, 0);
        var ptr = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T
            ?? throw new InvalidOperationException("vtable slot cast failed");
    }
}