using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Pane.Services.Setup;

namespace Pane.Hosting;

// 捕获所有类型的崩溃：VEH first-chance + VCH second-chance + MiniDump 自己写，多通道备份。
internal static unsafe class SetupCrashDiagnostics
{
    static bool active;
    static nint veh, vch, uef;
    static int recording;
    internal static readonly string CrashLog = Path.Combine(Path.GetTempPath(), "pane-crash.log");
    internal static readonly string CrashDump = Path.Combine(Path.GetTempPath(), "pane-crash.dmp");
    public static void Install(string[] args)
    {
        active = true;
        veh = AddVectoredExceptionHandler(1, &NativeException);
        vch = AddVectoredContinueHandler(1, &NativeContinue);
        uef = SetUnhandledExceptionFilter(&UefHandler);
        TryLog($"VEH=0x{veh:X} VCH=0x{vch:X} UEF=0x{uef:X}");
    }
    public static void Attach(Microsoft.UI.Xaml.Application app) { }
    static void TryLog(string msg)
    {
        try { File.AppendAllText(CrashLog, $"[VEH {DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}"); } catch {}
    }
    static bool Read<T>(nint address, out T value) where T : unmanaged
    {
        value = default;
        fixed (T* target = &value) return ReadProcessMemory(new nint(-1), address, target, (nuint)sizeof(T), out var read) && read == (nuint)sizeof(T);
    }
    static void DumpRegs(nint ctx)
    {
        if (ctx == 0) return;
        TryLog("  --- CONTEXT x64 ---");
        if (Read(ctx + 0xF8, out ulong rip)) TryLog($"  RIP=0x{rip:X16}");
        if (Read(ctx + 0xD8, out ulong rsp)) TryLog($"  RSP=0x{rsp:X16}");
        if (Read(ctx + 0x80, out ulong rax)) TryLog($"  RAX=0x{rax:X16}");
        if (Read(ctx + 0x88, out ulong rbx)) TryLog($"  RBX=0x{rbx:X16}");
        if (Read(ctx + 0x90, out ulong rcx)) TryLog($"  RCX=0x{rcx:X16}");
        if (Read(ctx + 0x98, out ulong rdx)) TryLog($"  RDX=0x{rdx:X16}");
        if (Read(ctx + 0xA0, out ulong rsi)) TryLog($"  RSI=0x{rsi:X16}");
        if (Read(ctx + 0xA8, out ulong rdi)) TryLog($"  RDI=0x{rdi:X16}");
        if (Read(ctx + 0xB0, out ulong r8))  TryLog($"  R8 =0x{r8:X16}");
        if (Read(ctx + 0xB8, out ulong r9))  TryLog($"  R9 =0x{r9:X16}");
        if (Read(ctx + 0xC0, out ulong r10)) TryLog($"  R10=0x{r10:X16}");
        if (Read(ctx + 0xC8, out ulong r11)) TryLog($"  R11=0x{r11:X16}");
        if (Read(ctx + 0xD0, out ulong r12)) TryLog($"  R12=0x{r12:X16}");
        if (Read(ctx + 0xE0, out ulong r13)) TryLog($"  R13=0x{r13:X16}");
        if (Read(ctx + 0xE8, out ulong r14)) TryLog($"  R14=0x{r14:X16}");
        if (Read(ctx + 0xF0, out ulong r15)) TryLog($"  R15=0x{r15:X16}");
    }
    static void DumpRecord(nint record)
    {
        if (!Read(record, out uint code)) { TryLog("  <unreadable record>"); return; }
        TryLog($"SEH code=0x{code:X8} record=0x{record:X}");
        if (Read(record + 8, out nint address)) TryLog($"  ExceptionAddress=0x{address:X}");
        if (Read(record + 16, out uint flags)) TryLog($"  ExceptionFlags=0x{flags:X}");
        if (Read(record + 24, out uint count) && count >= 2 && Read(record + 32, out nuint p0) && Read(record + 40, out nint p1))
        {
            if (code == 0xC0000005)
                TryLog($"  ACCESS_VIOLATION: {(int)p0 switch {0=>"read",1=>"write",8=>"exec",_=>"unknown"}} Target=0x{p1:X}");
            else for (uint i = 0; i < Math.Min(count, 6u); i++)
                if (Read(record + 32 + (int)i * 8, out nuint p)) TryLog($"  Param[{i}]=0x{p:X}");
        }
        if (code == 0xC000027B && Read(record + 24, out count) && count >= 2 &&
            Read(record + 32, out nuint num) && Read(record + 40, out nint entries))
            for (int i = 0; i < (int)Math.Min(num, (nuint)6); i++)
            {
                if (!Read(entries + i * 8, out nint entry) || !Read(entry, out uint size) || size < 32) continue;
                if (!Read(entry + 4, out uint sig) || sig is not (0x53453031 or 0x53453032)) continue;
                if (!Read(entry + 8, out int hr) || !Read(entry + 12, out uint form)) continue;
                string msg = $"Stowed hr=0x{hr:X}";
                if ((form & 3) == 2 && Read(entry + 16, out nint text))
                {
                    var chars = new List<char>();
                    for (int j = 0; j < 1024 && Read(text + j * 2, out char c) && c != '\0'; j++) chars.Add(c);
                    if (chars.Count > 0) msg = new string(chars.ToArray());
                }
                TryLog($"  stowed[{i}] {msg}");
            }
    }
    static void DumpMini(nint pointers)
    {
        try
        {
            using var fs = new FileStream(CrashDump, FileMode.Create, FileAccess.Write, FileShare.Read);
            MINIDUMP_EXCEPTION_INFORMATION mei = new() { ThreadId = GetCurrentThreadId(), ExceptionPointers = pointers, ClientPointers = false };
            MiniDumpWriteDump(GetCurrentProcessId(), 0, fs.SafeFileHandle.DangerousGetHandle(),
                MINIDUMP_TYPE.Full, &mei, null, null);
        }
        catch { }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int NativeException(nint pointers)
    {
        if (pointers == 0 || Interlocked.Exchange(ref recording, 1) != 0) return 0;
        try
        {
            TryLog("=== VEH first-chance fired ===");
            if (Read(pointers, out nint record)) DumpRecord(record);
            if (Read(pointers + 8, out nint ctx)) DumpRegs(ctx);
            DumpMini(pointers);
            TryLog("========== END ==========");
        }
        catch { }
        finally { Volatile.Write(ref recording, 0); }
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int NativeContinue(nint pointers)
    {
        if (pointers == 0) return 0;
        if (Interlocked.Exchange(ref recording, 1) != 0) return 0;
        try
        {
            TryLog("=== VCH second-chance fired ===");
            if (Read(pointers, out nint record)) DumpRecord(record);
            if (Read(pointers + 8, out nint ctx)) DumpRegs(ctx);
            DumpMini(pointers);
            TryLog("========== END ==========");
        }
        catch { }
        finally { Volatile.Write(ref recording, 0); }
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int UefHandler(nint pointers)
    {
        if (Interlocked.Exchange(ref recording, 1) != 0) return 1;
        try
        {
            TryLog("=== SetUnhandledExceptionFilter fired ===");
            if (Read(pointers, out nint record)) DumpRecord(record);
            if (Read(pointers + 8, out nint ctx)) DumpRegs(ctx);
            DumpMini(pointers);
            TryLog("========== END ==========");
        }
        catch { }
        finally { Volatile.Write(ref recording, 0); }
        return 1;
    }

    // P/Invoke
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint AddVectoredExceptionHandler(uint first, delegate* unmanaged[Stdcall]<nint, int> callback);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint AddVectoredContinueHandler(uint first, delegate* unmanaged[Stdcall]<nint, int> callback);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint SetUnhandledExceptionFilter(delegate* unmanaged[Stdcall]<nint, int> callback);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint read);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern int GetCurrentProcessId();
    [DllImport("dbghelp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MiniDumpWriteDump(int processId, nint processHandle, nint fileHandle,
        MINIDUMP_TYPE dumpType, MINIDUMP_EXCEPTION_INFORMATION* mei, void* miniDumpStreamParameters, void* callback);

    [Flags] enum MINIDUMP_TYPE : uint { Normal = 0x00000000, WithDataSegs = 0x00000001, Full = 0x00000002, WithFullMemory = 0x00000004 }
    [StructLayout(LayoutKind.Sequential)]
    struct MINIDUMP_EXCEPTION_INFORMATION
    {
        public uint ThreadId;
        public nint ExceptionPointers;
        [MarshalAs(UnmanagedType.Bool)] public bool ClientPointers;
    }
}
