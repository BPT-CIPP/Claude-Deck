using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClaudeDeck;

/// <summary>
/// A program running in a Windows pseudo-console (ConPTY), the same thing Windows Terminal uses:
/// keystrokes go down <see cref="Input"/>, the screen comes back up <see cref="Output"/> as VT
/// sequences, and the program sees a real console.
/// </summary>
public sealed class PseudoConsole : IDisposable
{
    private readonly object gate = new();
    private IntPtr console;
    private readonly SafeProcessHandle process;
    private readonly ManualResetEvent exited = new(false);
    private RegisteredWaitHandle? exitWait;

    /// <summary>Keystrokes for the program.</summary>
    public Stream Input { get; }

    /// <summary>The screen, as VT sequences. Ends once the program has exited and the console closed.</summary>
    public Stream Output { get; }

    public int ProcessId { get; }

    /// <summary>Completes with the program's exit code.</summary>
    public Task<int> Exit { get; }

    private PseudoConsole(IntPtr console, SafeProcessHandle process, int pid, Stream input, Stream output)
    {
        this.console = console;
        this.process = process;
        ProcessId = pid;
        Input = input;
        Output = output;

        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exit = done.Task;
        exited.SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
        exitWait = ThreadPool.RegisterWaitForSingleObject(exited, (_, _) =>
        {
            GetExitCodeProcess(process, out var code);
            // The console holds the output pipe open; closing it lets Output reach its end.
            CloseConsole();
            done.TrySetResult(unchecked((int)code));
        }, null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>Starts a command line in a new pseudo-console of the given size.</summary>
    /// <param name="commandLine">The full command line, quoted for CreateProcess (<see cref="Args.CommandLine"/>).</param>
    /// <param name="environment">The program's whole environment.</param>
    public static PseudoConsole Start(string commandLine, string cwd, IDictionary<string, string> environment, int cols, int rows)
    {
        SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
        var console = IntPtr.Zero;
        var attributes = IntPtr.Zero;
        var environmentBlock = IntPtr.Zero;
        try
        {
            if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0)) throw new Win32Exception();
            if (!CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0)) throw new Win32Exception();
            var result = CreatePseudoConsole(new Coord(cols, rows), inputRead, outputWrite, 0, out console);
            if (result != 0) throw new Win32Exception(result);

            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributePseudoConsole, console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();

            var startup = new StartupInfoEx { lpAttributeList = attributes };
            startup.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            // With no standard handles of its own, the program takes the pseudo-console's. Without
            // this it would inherit Claude Deck's own redirected ones when there are any.
            startup.StartupInfo.dwFlags = StartfUseStdHandles;

            var block = string.Concat(environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Key}={e.Value}\0")) + "\0";
            environmentBlock = Marshal.AllocHGlobal(block.Length * sizeof(char));
            Marshal.Copy(block.ToCharArray(), 0, environmentBlock, block.Length);

            var command = (commandLine + "\0").ToCharArray(); // CreateProcessW may write to it
            if (!CreateProcessW(null, command, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent | CreateUnicodeEnvironment,
                    environmentBlock, cwd, ref startup, out var info))
                throw new Win32Exception();
            CloseHandle(info.hThread);

            // The console keeps its own copies of these two ends.
            inputRead.Dispose();
            outputWrite.Dispose();
            var created = new PseudoConsole(console, new SafeProcessHandle(info.hProcess, ownsHandle: true), info.dwProcessId,
                new FileStream(inputWrite, FileAccess.Write, 1, isAsync: false),
                new FileStream(outputRead, FileAccess.Read, 1, isAsync: false));
            console = IntPtr.Zero;
            inputWrite = outputRead = null;
            return created;
        }
        finally
        {
            if (console != IntPtr.Zero) ClosePseudoConsole(console);
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
            if (environmentBlock != IntPtr.Zero) Marshal.FreeHGlobal(environmentBlock);
            inputRead?.Dispose();
            outputWrite?.Dispose();
            inputWrite?.Dispose();
            outputRead?.Dispose();
        }
    }

    /// <summary>Tells the program its window is now this size; it draws the screen again to fit.</summary>
    public void Resize(int cols, int rows)
    {
        lock (gate)
        {
            if (console == IntPtr.Zero) return;
            var result = ResizePseudoConsole(console, new Coord(cols, rows));
            if (result != 0) throw new Win32Exception(result);
        }
    }

    /// <summary>Ends the program and everything it started.</summary>
    public void KillTree()
    {
        try
        {
            using var p = Process.GetProcessById(ProcessId);
            p.Kill(entireProcessTree: true);
        }
        catch { /* already gone */ }
        CloseConsole();
    }

    private void CloseConsole()
    {
        IntPtr handle;
        lock (gate)
        {
            handle = console;
            console = IntPtr.Zero;
        }
        if (handle != IntPtr.Zero) ClosePseudoConsole(handle);
    }

    public void Dispose()
    {
        exitWait?.Unregister(null);
        exitWait = null;
        CloseConsole();
        try { Input.Dispose(); } catch { /* the console closed it first */ }
        try { Output.Dispose(); } catch { /* the console closed it first */ }
        exited.Dispose();
        process.Dispose();
    }

    // ---- kernel32 ------------------------------------------------------------------------------
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const int StartfUseStdHandles = 0x00000100;
    private static readonly IntPtr ProcThreadAttributePseudoConsole = 0x00020016;

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord(int x, int y)
    {
        public short X = (short)x;
        public short Y = (short)y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(IntPtr console, Coord size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? application, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? cwd, ref StartupInfoEx startup, out ProcessInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
