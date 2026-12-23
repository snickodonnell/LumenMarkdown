using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LumenMarkdown.UiTests;

/// <summary>
/// A separate Windows desktop that is never shown. Windows opened there can't appear on the user's screen or take
/// their keyboard focus, so the tests can run while someone is working.
/// </summary>
internal sealed class HiddenDesktop : IDisposable
{
    private const uint GenericAll = 0x10000000;
    private const uint CreateNoWindow = 0x08000000;
    private readonly string _name = $"LumenUiTests-{Environment.ProcessId}";
    private readonly IntPtr _desktop;

    public HiddenDesktop()
    {
        _desktop = CreateDesktop(_name, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (_desktop == IntPtr.Zero) throw new Win32Exception();
    }

    /// <summary>Runs a program there and returns its exit code, or null if it had to be stopped.</summary>
    public int? Run(string executable, string arguments, TimeSpan timeout)
    {
        var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = _name };
        if (!CreateProcess(executable, $"\"{executable}\" {arguments}", IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow,
                IntPtr.Zero, null, ref startup, out var process)) throw new Win32Exception();
        try
        {
            if (WaitForSingleObject(process.hProcess, (uint)timeout.TotalMilliseconds) != 0)
            {
                TerminateProcess(process.hProcess, 1);
                return null;
            }
            GetExitCodeProcess(process.hProcess, out var code);
            return code;
        }
        finally
        {
            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
        }
    }

    public void Dispose() => CloseDesktop(_desktop);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, string commandLine, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
