using System.Runtime.InteropServices;

namespace X1XPortalClient.Abstractions;

// ─────────────────────────────────────────────────────────────────────────────
// Managed port of the Widevine CDM ABI (Chromium media/cdm/api/
// content_decryption_module.h + content_decryption_module_ext.h).
//
// The CDM is a native DLL (widevinecdm.dll) exporting a pure C API plus three
// C++ interfaces laid out as Itanium-style vtables (one vtable pointer, then
// pure virtual methods in declaration order). The host implements the Host_10
// / Host_11 / Host_12 interfaces; the CDM instance implements one of
// ContentDecryptionModule_10/11/12 (created by version).
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>cdm::Status — CDM operation result.</summary>
internal enum CdmStatus : uint
{
    Success = 0,
    NeedMoreData = 1,
    NoKey = 2,
    SessionError = 3,
    DecryptError = 4,
    DecodeError = 5,
    DeferredInitialization = 6,
}

/// <summary>cdm::EncryptionScheme — ISO/IEC 23001-7.</summary>
internal enum CdmEncryptionScheme : uint
{
    Unencrypted = 0,
    Cenc = 1,
    Cbcs = 2,
}

/// <summary>cdm::SessionType.</summary>
internal enum CdmSessionType : uint
{
    Temporary = 0,
    PersistentLicense = 1,
}

/// <summary>cdm::InitDataType.</summary>
internal enum CdmInitDataType : uint
{
    Cenc = 0,
    KeyIds = 1,
    WebM = 2,
}

/// <summary>cdm::MessageType.</summary>
internal enum CdmMessageType : uint
{
    LicenseRequest = 0,
    LicenseRenewal = 1,
    LicenseRelease = 2,
    IndividualizationRequest = 3,
}

/// <summary>cdm::StreamType.</summary>
internal enum CdmStreamType : uint
{
    Audio = 0,
    Video = 1,
}

/// <summary>cdm::KeyStatus.</summary>
internal enum CdmKeyStatus : uint
{
    Usable = 0,
    InternalError = 1,
    Expired = 2,
    OutputRestricted = 3,
    OutputDownscaled = 4,
    StatusPending = 5,
    Released = 6,
}

/// <summary>cdm::Exception — promise rejection reasons.</summary>
internal enum CdmException : uint
{
    TypeError = 0,
    NotSupportedError = 1,
    InvalidStateError = 2,
    QuotaExceededError = 3,
}

/// <summary>cdm::SubsampleEntry — one clear/cipher span of a sample.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmSubsampleEntry
{
    public uint ClearBytes;
    public uint CipherBytes;
}

/// <summary>cdm::Pattern — pattern-encryption block layout.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmPattern
{
    public uint CryptByteBlock;
    public uint SkipByteBlock;
}

/// <summary>cdm::InputBuffer_2 — one encrypted input buffer.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmInputBuffer2
{
    public IntPtr Data;
    public uint DataSize;
    public CdmEncryptionScheme EncryptionScheme;
    public IntPtr KeyId;
    public uint KeyIdSize;
    public uint Pad1;
    public IntPtr Iv;
    public uint IvSize;
    public uint Pad2;
    public IntPtr Subsamples;
    public uint NumSubsamples;
    public uint Pad3;
    public CdmPattern Pattern;
    public long Timestamp;
}

/// <summary>cdm::KeyInformation (Host_10/11).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmKeyInformation
{
    public IntPtr KeyId;
    public uint KeyIdSize;
    public CdmKeyStatus Status;
    public uint SystemCode;
}

/// <summary>cdm::Size — video frame dimensions.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmSize
{
    public int Width;
    public int Height;
}

/// <summary>cdm::HostFile — one file handed to VerifyCdmHost_0 (Windows: HANDLE).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CdmHostFile
{
    public IntPtr FilePath;   // wchar_t* (UTF-16, NUL-terminated)
    public IntPtr File;       // HANDLE
    public IntPtr SigFile;    // HANDLE
}

/// <summary>Reads a NUL-terminated UTF-16 string from unmanaged memory.</summary>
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

// ── cdm::Buffer ── (virtuals: Destroy, Capacity, Data, SetSize, Size)
internal delegate void BufferDestroyDelegate(IntPtr self);
internal delegate uint BufferCapacityDelegate(IntPtr self);
internal delegate IntPtr BufferDataDelegate(IntPtr self);
internal delegate void BufferSetSizeDelegate(IntPtr self, uint size);
internal delegate uint BufferSizeDelegate(IntPtr self);

/// <summary>
/// A cdm::Buffer backed by an unmanaged block. MSVC ABI: the object's first
/// field is a pointer to the vtable (a separate array of function pointers);
/// virtual methods are called with this = the object pointer. The buffer state
/// (data pointer + capacity + current size) lives in the object block itself,
/// so the delegate methods are static and need no managed instance to stay alive.
///
/// Object layout: [vptr @0][dataPtr @8][capacity @16][size @20]
/// </summary>
internal sealed class CdmBufferImpl
{
    // Static delegate cache — rooted for the lifetime of the process, so the
    // function pointers written into every buffer's vtable stay valid.
    private static readonly BufferDestroyDelegate s_destroy = Destroy;
    private static readonly BufferCapacityDelegate s_capacity = Capacity_;
    private static readonly BufferDataDelegate s_data = Data_;
    private static readonly BufferSetSizeDelegate s_setSize = SetSize;
    private static readonly BufferSizeDelegate s_size = Size_;

    public readonly IntPtr Self;      // object pointer (vptr at offset 0)
    public readonly IntPtr DataPtr;   // unmanaged data block

    public CdmBufferImpl(uint capacity)
    {
        DataPtr = Marshal.AllocHGlobal((nint)capacity);

        var vtbl = Marshal.AllocHGlobal(5 * IntPtr.Size);
        Marshal.WriteIntPtr(vtbl, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_destroy));
        Marshal.WriteIntPtr(vtbl, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_capacity));
        Marshal.WriteIntPtr(vtbl, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_data));
        Marshal.WriteIntPtr(vtbl, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_setSize));
        Marshal.WriteIntPtr(vtbl, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_size));

        Self = Marshal.AllocHGlobal(24);
        Marshal.WriteIntPtr(Self, 0, vtbl);    // vptr at offset 0
        Marshal.WriteIntPtr(Self, 8, DataPtr); // data pointer
        Marshal.WriteInt32(Self, 16, (int)capacity); // capacity
        Marshal.WriteInt32(Self, 20, 0);            // current size (set by the CDM via SetSize)
    }

    private static void Destroy(IntPtr self) { /* buffer owned by the caller — no-op */ }
    private static uint Capacity_(IntPtr self) => (uint)Marshal.ReadInt32(self, 16);
    private static IntPtr Data_(IntPtr self) => Marshal.ReadIntPtr(self, 8);
    private static void SetSize(IntPtr self, uint size) => Marshal.WriteInt32(self, 20, (int)size);
    private static uint Size_(IntPtr self) => (uint)Marshal.ReadInt32(self, 20);
}

// ── cdm::DecryptedBlock ── (SetDecryptedBuffer, DecryptedBuffer, SetTimestamp, Timestamp)
internal delegate void DecryptedBlockSetBufferDelegate(IntPtr self, IntPtr buffer);
internal delegate IntPtr DecryptedBlockGetBufferDelegate(IntPtr self);
internal delegate void DecryptedBlockSetTimestampDelegate(IntPtr self, long timestamp);
internal delegate long DecryptedBlockTimestampDelegate(IntPtr self);

/// <summary>
/// A cdm::DecryptedBlock. Object layout: [vptr @0][buffer @8][timestamp @16].
/// The delegate methods are static and read/write the object block directly.
/// </summary>
internal sealed class CdmDecryptedBlockImpl
{
    private static readonly DecryptedBlockSetBufferDelegate s_setBuffer = SetBuffer;
    private static readonly DecryptedBlockGetBufferDelegate s_getBuffer = GetBuffer;
    private static readonly DecryptedBlockSetTimestampDelegate s_setTimestamp = SetTimestamp;
    private static readonly DecryptedBlockTimestampDelegate s_timestamp = Timestamp;

    public readonly IntPtr Self;   // object pointer (vptr at offset 0)

    public CdmDecryptedBlockImpl()
    {
        var vtbl = Marshal.AllocHGlobal(4 * IntPtr.Size);
        Marshal.WriteIntPtr(vtbl, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_setBuffer));
        Marshal.WriteIntPtr(vtbl, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_getBuffer));
        Marshal.WriteIntPtr(vtbl, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_setTimestamp));
        Marshal.WriteIntPtr(vtbl, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_timestamp));

        Self = Marshal.AllocHGlobal(24);
        Marshal.WriteIntPtr(Self, 0, vtbl);    // vptr at offset 0
        Marshal.WriteIntPtr(Self, 8, IntPtr.Zero); // buffer (set by the CDM)
        Marshal.WriteInt64(Self, 16, 0);          // timestamp
    }

    private static void SetBuffer(IntPtr self, IntPtr buffer) => Marshal.WriteIntPtr(self, 8, buffer);
    private static IntPtr GetBuffer(IntPtr self) => Marshal.ReadIntPtr(self, 8);
    private static void SetTimestamp(IntPtr self, long timestamp) => Marshal.WriteInt64(self, 16, timestamp);
    private static long Timestamp(IntPtr self) => Marshal.ReadInt64(self, 16);
}

// ── cdm::FileIOClient ── (OnOpenComplete, OnReadComplete, OnWriteComplete)
internal delegate void FileIOClientOnOpenCompleteDelegate(IntPtr self, uint status);
internal delegate void FileIOClientOnReadCompleteDelegate(IntPtr self, uint status, IntPtr data, uint dataSize);
internal delegate void FileIOClientOnWriteCompleteDelegate(IntPtr self, uint status);

// ── cdm::FileIO ── (Open, Read, Write, Close)
internal delegate void FileIOOpenDelegate(IntPtr self, IntPtr fileName, uint fileNameSize);
internal delegate void FileIOReadDelegate(IntPtr self);
internal delegate void FileIOWriteDelegate(IntPtr self, IntPtr data, uint dataSize);
internal delegate void FileIOCloseDelegate(IntPtr self);

/// <summary>
/// A cdm::FileIO backed by the file system. MSVC ABI: the object's first field
/// is a pointer to the vtable (Open, Read, Write, Close); the CDM calls the
/// FileIO virtuals with this = the object pointer, and the host calls the
/// FileIOClient virtuals (passed to CreateFileIO) to deliver the results.
///
/// Object layout: [vptr @0][clientPtr @8][basePathPtr @16][filePathPtr @24]
/// [opened @32][fileDescriptor @40 (FILE*)][dataBuffer @48][dataSize @56]
///
/// The static delegate methods read/write the object block directly, so the
/// delegate instances need no managed object to stay alive.
/// </summary>
internal sealed class CdmFileIoImpl
{
    private static readonly FileIOOpenDelegate s_open = Open;
    private static readonly FileIOReadDelegate s_read = Read;
    private static readonly FileIOWriteDelegate s_write = Write;
    private static readonly FileIOCloseDelegate s_close = Close;

    public readonly IntPtr Self;      // object pointer (vptr at offset 0)
    public readonly IntPtr Client;    // cdm::FileIOClient* handed by the CDM
    private readonly string _basePath;

    public CdmFileIoImpl(string basePath, IntPtr client)
    {
        _basePath = basePath;
        Client = client;

        var vtbl = Marshal.AllocHGlobal(4 * IntPtr.Size);
        Marshal.WriteIntPtr(vtbl, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_open));
        Marshal.WriteIntPtr(vtbl, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_read));
        Marshal.WriteIntPtr(vtbl, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_write));
        Marshal.WriteIntPtr(vtbl, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(s_close));

        Self = Marshal.AllocHGlobal(64);
        Marshal.WriteIntPtr(Self, 0, vtbl);          // vptr
        Marshal.WriteIntPtr(Self, 8, client);        // client (FileIOClient*)
        Marshal.WriteIntPtr(Self, 16, NativeStrings.ToUtf16(basePath)); // base path (UTF-16)
        Marshal.WriteIntPtr(Self, 24, IntPtr.Zero);  // file path (set by Open)
        Marshal.WriteInt32(Self, 32, 0);             // opened flag
        Marshal.WriteIntPtr(Self, 40, IntPtr.Zero);  // file descriptor (FILE*)
        Marshal.WriteIntPtr(Self, 48, IntPtr.Zero);  // data buffer
        Marshal.WriteInt32(Self, 56, 0);             // data size
    }

    private static void Open(IntPtr self, IntPtr fileName, uint fileNameSize)
    {
        var opened = Marshal.ReadInt32(self, 32) != 0;
        if (opened)
        {
            // kInUse = 1
            FileIOClientOnOpenComplete(Marshal.ReadIntPtr(self, 8), 1);
            return;
        }
        var name = NativeStrings.FromAnsiPtr(fileName);
        var basePath = NativeStrings.FromUtf16Ptr(Marshal.ReadIntPtr(self, 16));
        var fullPath = basePath + name;
        Marshal.WriteIntPtr(self, 24, NativeStrings.ToUtf16(fullPath));
        Marshal.WriteInt32(self, 32, 1);
        // kSuccess = 0
        FileIOClientOnOpenComplete(Marshal.ReadIntPtr(self, 8), 0);
    }

    private static void Read(IntPtr self)
    {
        var path = NativeStrings.FromUtf16Ptr(Marshal.ReadIntPtr(self, 24));
        var client = Marshal.ReadIntPtr(self, 8);
        IntPtr file = IntPtr.Zero;
        try
        {
            file = Win32.CreateFileW(path, Win32.GENERIC_READ, Win32.FILE_SHARE_READ, IntPtr.Zero,
                Win32.OPEN_EXISTING, Win32.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (file == IntPtr.Zero || file == new IntPtr(-1))
            {
                // kSuccess with empty data (matches Kodi: fopen failure → kSuccess, sz=0)
                FileIOClientOnReadComplete(client, 0, IntPtr.Zero, 0);
                return;
            }
            var size = (uint)Win32.GetFileSize(file, IntPtr.Zero);
            if (size == 0)
            {
                FileIOClientOnReadComplete(client, 0, IntPtr.Zero, 0);
                return;
            }
            var buf = Marshal.AllocHGlobal((nint)size);
            uint read = 0;
            if (!Win32.ReadFile(file, buf, size, out read, IntPtr.Zero) || read != size)
            {
                Marshal.FreeHGlobal(buf);
                // kError = 2
                FileIOClientOnReadComplete(client, 2, IntPtr.Zero, 0);
                return;
            }
            Marshal.WriteIntPtr(self, 40, file);   // keep the handle for Close
            Marshal.WriteIntPtr(self, 48, buf);
            Marshal.WriteInt32(self, 56, (int)size);
            // kSuccess = 0
            FileIOClientOnReadComplete(client, 0, buf, size);
        }
        catch
        {
            if (file != IntPtr.Zero) Win32.CloseHandle(file);
            // kError = 2
            FileIOClientOnReadComplete(client, 2, IntPtr.Zero, 0);
        }
    }

    private static void Write(IntPtr self, IntPtr data, uint dataSize)
    {
        var path = NativeStrings.FromUtf16Ptr(Marshal.ReadIntPtr(self, 24));
        var client = Marshal.ReadIntPtr(self, 8);
        // Ensure the base directory exists (Kodi: CreateDirs).
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);
        }
        catch { /* best effort */ }

        IntPtr file = IntPtr.Zero;
        try
        {
            file = Win32.CreateFileW(path, Win32.GENERIC_WRITE, Win32.FILE_SHARE_READ, IntPtr.Zero,
                Win32.CREATE_ALWAYS, Win32.FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (file == IntPtr.Zero || file == new IntPtr(-1))
            {
                // kError = 2
                FileIOClientOnWriteComplete(client, 2);
                return;
            }
            if (dataSize > 0 && data != IntPtr.Zero)
            {
                uint written = 0;
                if (!Win32.WriteFile(file, data, dataSize, out written, IntPtr.Zero) || written != dataSize)
                {
                    Win32.CloseHandle(file);
                    // kError = 2
                    FileIOClientOnWriteComplete(client, 2);
                    return;
                }
            }
            Win32.CloseHandle(file);
            // kSuccess = 0
            FileIOClientOnWriteComplete(client, 0);
        }
        catch
        {
            if (file != IntPtr.Zero) Win32.CloseHandle(file);
            // kError = 2
            FileIOClientOnWriteComplete(client, 2);
        }
    }

    private static void Close(IntPtr self)
    {
        var fd = Marshal.ReadIntPtr(self, 40);
        if (fd != IntPtr.Zero) { Win32.CloseHandle(fd); Marshal.WriteIntPtr(self, 40, IntPtr.Zero); }
        var buf = Marshal.ReadIntPtr(self, 48);
        if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); Marshal.WriteIntPtr(self, 48, IntPtr.Zero); }
        // The CDM owns the FileIO object; it calls Close() then deletes it.
        // We just release our resources (the object block is freed by the CDM).
    }

    private static void FileIOClientOnOpenComplete(IntPtr client, uint status)
    {
        var fn = VtblSlot<FileIOClientOnOpenCompleteDelegate>(client, 0);
        fn(client, status);
    }

    private static void FileIOClientOnReadComplete(IntPtr client, uint status, IntPtr data, uint dataSize)
    {
        var fn = VtblSlot<FileIOClientOnReadCompleteDelegate>(client, 1);
        fn(client, status, data, dataSize);
    }

    private static void FileIOClientOnWriteComplete(IntPtr client, uint status)
    {
        var fn = VtblSlot<FileIOClientOnWriteCompleteDelegate>(client, 2);
        fn(client, status);
    }

    private static T VtblSlot<T>(IntPtr obj, int index) where T : class
    {
        var vtbl = Marshal.ReadIntPtr(obj, 0);
        var ptr = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T
            ?? throw new InvalidOperationException("vtable slot cast failed");
    }

    private static class Win32
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 0x1;
        public const uint OPEN_EXISTING = 3;
        public const uint CREATE_ALWAYS = 2;
        public const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern long GetFileSize(IntPtr file, IntPtr highSize);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(IntPtr file, IntPtr buffer, uint size, out uint read, IntPtr overlapped);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(IntPtr file, IntPtr buffer, uint size, out uint written, IntPtr overlapped);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}