using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIUsageOverview;

// A child process attached to a hidden pseudo console. Disposing kills its whole process tree.
internal sealed class ConPty : IDisposable
{
    private const uint ExtendedStartupInfoPresent = 0x00080000, CreateUnicodeEnvironment = 0x00000400;
    private const int UseStdHandles = 0x100;
    private static readonly IntPtr PseudoConsoleAttribute = 0x00020016;

    private readonly object _gate = new();
    private readonly List<byte> _output = [];
    private long _lastOutput = Stopwatch.GetTimestamp();
    private IntPtr _console;
    private Process? _process;
    private FileStream? _input, _read;
    private Thread? _reader;
    private bool _disposed;

    private ConPty() { }

    public bool HasOutput { get { lock (_gate) return _output.Count > 0; } }
    public TimeSpan Quiet { get { lock (_gate) return Stopwatch.GetElapsedTime(_lastOutput); } }
    public bool Exited => _process is not { HasExited: false };

    public static ConPty Start(string commandLine, string directory, short columns, short rows)
    {
        var pty = new ConPty();
        try { pty.Launch(commandLine, directory, columns, rows); return pty; }
        catch { pty.Dispose(); throw; }
    }

    public string Text()
    {
        byte[] bytes;
        lock (_gate) bytes = _output.ToArray();
        return Encoding.UTF8.GetString(bytes);
    }

    public void Write(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (_gate)
        {
            _input!.Write(bytes, 0, bytes.Length);
            _input.Flush();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); }
        catch (Exception) { } // Cleanup must not throw; the tree may already be gone or partly unreachable.
        _process?.Dispose();
        if (_console != IntPtr.Zero) ClosePseudoConsole(_console);
        _reader?.Join(TimeSpan.FromSeconds(1));
        _input?.Dispose();
        _read?.Dispose();
    }

    private void Launch(string commandLine, string directory, short columns, short rows)
    {
        SafeFileHandle? inRead = null, inWrite = null, outRead = null, outWrite = null;
        try
        {
            Pipe(out inRead, out inWrite);
            Pipe(out outRead, out outWrite);
            var result = CreatePseudoConsole(new COORD { X = columns, Y = rows }, inRead, outWrite, 0, out _console);
            if (result != 0) throw new Win32Exception(result);
            _input = new FileStream(inWrite, FileAccess.Write, 1, false);
            inWrite = null;
            _read = new FileStream(outRead, FileAccess.Read, 4096, false);
            outRead = null;
        }
        finally
        {
            inRead?.Dispose();
            outWrite?.Dispose();
            inWrite?.Dispose();
            outRead?.Dispose();
        }
        StartProcess(commandLine, directory);
        _reader = new Thread(ReadOutput) { IsBackground = true };
        _reader.Start();

        static void Pipe(out SafeFileHandle read, out SafeFileHandle write)
        {
            if (!CreatePipe(out read, out write, IntPtr.Zero, 0)) throw new Win32Exception();
        }
    }

    private void StartProcess(string commandLine, string directory)
    {
        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        var environment = IntPtr.Zero;
        var initialized = false;
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception();
            initialized = true;
            if (!UpdateProcThreadAttribute(attributes, 0, PseudoConsoleAttribute, _console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();
            var info = new STARTUPINFOEX { lpAttributeList = attributes };
            info.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            // Without this the child inherits this process's redirected standard handles instead of the pseudo console.
            info.StartupInfo.dwFlags = UseStdHandles;
            environment = Marshal.StringToHGlobalUni(EnvironmentBlock());
            if (!CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent | CreateUnicodeEnvironment,
                    environment, directory, ref info, out var process))
                throw new Win32Exception();
            CloseHandle(process.hThread);
            try { _process = Process.GetProcessById(process.dwProcessId); }
            finally { CloseHandle(process.hProcess); }
        }
        finally
        {
            if (environment != IntPtr.Zero) Marshal.FreeHGlobal(environment);
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
        }
    }

    // A nested Claude Code session must not inherit the identity of the one that launched this app.
    private static string EnvironmentBlock()
    {
        var block = new StringBuilder();
        foreach (var entry in Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                     .Select(entry => (Name: (string)entry.Key, Value: (string?)entry.Value))
                     .Where(entry => entry.Name is not ("CLAUDECODE" or "CLAUDE_PID") &&
                         !entry.Name.StartsWith("CLAUDE_CODE_", StringComparison.OrdinalIgnoreCase) &&
                         !entry.Name.StartsWith("CLAUDE_AGENT_", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
            block.Append(entry.Name).Append('=').Append(entry.Value).Append('\0');
        return block.Append('\0').ToString();
    }

    private void ReadOutput()
    {
        var buffer = new byte[8192];
        try
        {
            int count;
            while ((count = _read!.Read(buffer, 0, buffer.Length)) > 0)
            {
                lock (_gate)
                {
                    _output.AddRange(buffer.AsSpan(0, count));
                    _lastOutput = Stopwatch.GetTimestamp();
                }
                // Answer cursor position queries so the terminal UI does not stall waiting for a reply.
                var text = Encoding.UTF8.GetString(buffer, 0, count);
                for (var at = text.IndexOf("\x1b[6n", StringComparison.Ordinal); at >= 0; at = text.IndexOf("\x1b[6n", at + 4, StringComparison.Ordinal))
                {
                    try { Write("\x1b[1;1R"); }
                    catch (IOException) { }
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    [StructLayout(LayoutKind.Sequential)] private struct COORD { public short X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)] private struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);
    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(COORD size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inherit, uint flags, IntPtr environment, string? directory, ref STARTUPINFOEX info, out PROCESS_INFORMATION process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
