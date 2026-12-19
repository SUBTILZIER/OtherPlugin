using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AutomationStudioWpf.Services;

internal sealed class OwnedProcessHandle : IDisposable
{
    private readonly StreamReader? _standardOutput;
    private readonly StreamReader? _standardError;
    private IDisposable? _registration;
    private bool _disposed;

    internal OwnedProcessHandle(
        Process process,
        FileStream? standardInput,
        StreamReader? standardOutput,
        StreamReader? standardError,
        IntPtr primaryThreadHandle)
    {
        Process = process;
        StandardInput = standardInput;
        _standardOutput = standardOutput;
        _standardError = standardError;
        PrimaryThreadHandle = primaryThreadHandle;
    }

    public Process Process { get; }

    public FileStream? StandardInput { get; }

    public StreamReader? StandardOutput => _standardOutput;

    public StreamReader? StandardError => _standardError;

    private IntPtr PrimaryThreadHandle { get; }

    internal void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint result = ResumeThread(PrimaryThreadHandle);
        if (result == uint.MaxValue)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法恢复子进程主线程。");
    }

    internal void AttachRegistration(IDisposable registration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _registration = registration;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _registration?.Dispose();
        _registration = null;
        StandardInput?.Dispose();
        _standardOutput?.Dispose();
        _standardError?.Dispose();
        Process.Dispose();
        CloseHandle(PrimaryThreadHandle);
    }

    internal static OwnedProcessHandle Launch(ProcessStartInfo startInfo)
    {
        if (startInfo.UseShellExecute)
            throw new InvalidOperationException("OwnedProcessLauncher 仅支持 UseShellExecute=false。");

        if (string.IsNullOrWhiteSpace(startInfo.FileName))
            throw new ArgumentException("子进程文件名为空。", nameof(startInfo));

        SafeFileHandle? stdinRead = null;
        SafeFileHandle? stdinWrite = null;
        SafeFileHandle? stdoutRead = null;
        SafeFileHandle? stdoutWrite = null;
        SafeFileHandle? stderrRead = null;
        SafeFileHandle? stderrWrite = null;
        IntPtr primaryThread = IntPtr.Zero;
        PROCESS_INFORMATION processInfo = default;
        bool processCreated = false;
        bool primaryThreadTransferred = false;

        try
        {
            if (startInfo.RedirectStandardInput)
            {
                CreatePipePair(out stdinRead, out stdinWrite);
                SetNonInheritable(stdinWrite);
            }
            if (startInfo.RedirectStandardOutput)
                CreatePipePair(out stdoutRead, out stdoutWrite);
            if (startInfo.RedirectStandardError)
                CreatePipePair(out stderrRead, out stderrWrite);

            if (stdoutRead is not null)
                SetNonInheritable(stdoutRead);
            if (stderrRead is not null)
                SetNonInheritable(stderrRead);

            var startupInfo = new STARTUPINFOEX
            {
                cb = Marshal.SizeOf<STARTUPINFOEX>(),
                dwFlags = STARTF_USESTDHANDLES,
                hStdInput = (stdinRead ??= CreateNullHandle()).DangerousGetHandle(),
                hStdOutput = (stdoutWrite ??= CreateNullHandle()).DangerousGetHandle(),
                hStdError = (stderrWrite ??= CreateNullHandle()).DangerousGetHandle(),
            };

            processInfo = CreateSuspendedChild(startInfo, startupInfo);
            processCreated = true;
            primaryThread = processInfo.hThread;
            processInfo.hThread = IntPtr.Zero;
            CloseHandle(processInfo.hProcess);
            processInfo.hProcess = IntPtr.Zero;

            stdinRead.Dispose();
            stdinRead = null;
            stdoutWrite?.Dispose();
            stdoutWrite = null;
            stderrWrite?.Dispose();
            stderrWrite = null;

            var process = Process.GetProcessById((int)processInfo.dwProcessId);
            var output = stdoutRead is null ? null : CreateReader(stdoutRead);
            stdoutRead = null;
            var error = stderrRead is null ? null : CreateReader(stderrRead);
            stderrRead = null;
            var input = stdinWrite is null ? null : new FileStream(stdinWrite, FileAccess.Write, 1, isAsync: false);
            stdinWrite = null;
            var owned = new OwnedProcessHandle(process, input, output, error, primaryThread);
            primaryThreadTransferred = true;
            return owned;
        }
        catch
        {
            if (processCreated && processInfo.dwProcessId != 0)
            {
                try
                {
                    using Process process = Process.GetProcessById((int)processInfo.dwProcessId);
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
                catch
                {
                }
            }

            throw;
        }
        finally
        {
            if (processInfo.hThread != IntPtr.Zero)
                CloseHandle(processInfo.hThread);
            if (processInfo.hProcess != IntPtr.Zero)
                CloseHandle(processInfo.hProcess);
            if (primaryThread != IntPtr.Zero && !primaryThreadTransferred)
                CloseHandle(primaryThread);
            stdinRead?.Dispose();
            stdinWrite?.Dispose();
            stdoutRead?.Dispose();
            stdoutWrite?.Dispose();
            stderrRead?.Dispose();
            stderrWrite?.Dispose();
        }
    }

    // Unrestricted inheritance lets a concurrent worker keep another
    // request's pipe open after its owner exits. Pass exactly this child's
    // three standard handles; no global lock or serialised execution.
    private static PROCESS_INFORMATION CreateSuspendedChild(ProcessStartInfo info, STARTUPINFOEX startup)
    {
        nuint bytes = 0;
        _ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref bytes);
        if (bytes == 0) throw new Win32Exception(Marshal.GetLastWin32Error());

        IntPtr list = Marshal.AllocHGlobal(checked((nint)bytes));
        GCHandle pinned = default;
        try
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref bytes))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            startup.lpAttributeList = list;

            IntPtr[] handles = [startup.hStdInput, startup.hStdOutput, startup.hStdError];
            pinned = GCHandle.Alloc(handles, GCHandleType.Pinned);
            if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                    pinned.AddrOfPinnedObject(), (nuint)(handles.Length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法隔离子进程标准管道。");

            uint flags = CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT;
            if (info.CreateNoWindow) flags |= CREATE_NO_WINDOW;
            if (!CreateProcessW(null, new StringBuilder(BuildCommandLine(info)), IntPtr.Zero, IntPtr.Zero,
                    inheritHandles: true, flags, BuildEnvironmentBlock(info.Environment),
                    string.IsNullOrWhiteSpace(info.WorkingDirectory) ? AppContext.BaseDirectory : info.WorkingDirectory,
                    ref startup, out var process))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法启动子进程：{info.FileName}");
            return process;
        }
        finally
        {
            if (startup.lpAttributeList != IntPtr.Zero) DeleteProcThreadAttributeList(list);
            if (pinned.IsAllocated) pinned.Free();
            Marshal.FreeHGlobal(list);
        }
    }

    private static StreamReader CreateReader(SafeFileHandle handle) =>
        // CreatePipe returns a synchronous handle. Using an async FileStream here
        // throws on packaged Windows builds before stdout/stderr can be drained.
        new(new FileStream(handle, FileAccess.Read, 64 * 1024, isAsync: false), new UTF8Encoding(false), true);

    private static void CreatePipePair(out SafeFileHandle read, out SafeFileHandle write)
    {
        var securityAttributes = new SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
            bInheritHandle = 1,
        };
        if (!CreatePipe(out read, out write, ref securityAttributes, 64 * 1024))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建子进程输出管道。");
    }

    private static void SetNonInheritable(SafeFileHandle handle)
    {
        if (!SetHandleInformation(handle, HANDLE_FLAG_INHERIT, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法设置子进程输出管道属性。");
    }

    private static SafeFileHandle CreateNullHandle()
    {
        var securityAttributes = new SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
            bInheritHandle = 1,
        };
        SafeFileHandle handle = CreateFileW(
            "NUL",
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            ref securityAttributes,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 NUL 设备。");
        return handle;
    }

    private static string BuildCommandLine(ProcessStartInfo startInfo)
    {
        var parts = new List<string> { QuoteArgument(startInfo.FileName) };
        parts.AddRange(startInfo.ArgumentList.Select(QuoteArgument));
        return string.Join(' ', parts);
    }

    private static string BuildEnvironmentBlock(IDictionary<string, string?> environment)
    {
        var entries = environment
            .Where(pair => pair.Key.Length > 0 && pair.Value is not null)
            .Select(pair => $"{pair.Key}={pair.Value}")
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return string.Join('\0', entries) + "\0\0";
    }

    private static string QuoteArgument(string value)
    {
        if (value.Length == 0)
            return "\"\"";
        if (!value.Any(char.IsWhiteSpace) && !value.Contains('"'))
            return value;

        var builder = new StringBuilder(value.Length + 2).Append('"');
        int slashCount = 0;
        foreach (char character in value)
        {
            if (character == '\\')
            {
                slashCount++;
                continue;
            }

            if (character == '"')
                builder.Append('\\', slashCount * 2 + 1);
            else
                builder.Append('\\', slashCount);
            slashCount = 0;
            builder.Append(character);
        }

        builder.Append('\\', slashCount * 2).Append('"');
        return builder.ToString();
    }

    private const uint CREATE_SUSPENDED = 0x00000004;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const nuint PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint STARTF_USESTDHANDLES = 0x00000100;
    private const uint HANDLE_FLAG_INHERIT = 0x00000001;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOEX
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(
        string? applicationName,
        StringBuilder commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        bool inheritHandles,
        uint creationFlags,
        string environment,
        string currentDirectory,
        ref STARTUPINFOEX startupInfo,
        out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, uint count, uint flags, ref nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute,
        IntPtr value, nuint bytes, IntPtr previous, IntPtr size);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(
        out SafeFileHandle readPipe,
        out SafeFileHandle writePipe,
        ref SECURITY_ATTRIBUTES pipeAttributes,
        int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        ref SECURITY_ATTRIBUTES securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr threadHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
