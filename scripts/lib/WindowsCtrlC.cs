// Test helper for scripts/backup-restore-test.mjs, on Windows only. The test compiles it with Windows PowerShell's Add-Type.
//
//   ctrlc.exe TRIGGER RESULT COMMAND ARG...
//
// Runs COMMAND in a hidden console of its own and presses Ctrl+C in that console when the file TRIGGER appears, as a person
// at the keyboard would: every process in the console, the command's docker.exe children included, receives it. Writes the
// command's exit code and output to RESULT. A compiled program, not a script, because PowerShell's own Ctrl+C handling
// would end the helper too.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

public static class WindowsCtrlC
{
    [DllImport("kernel32.dll")] static extern bool AllocConsole();
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int show);
    [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll")] static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroup);

    static string Quote(string arg) { return "\"" + arg.Replace("\"", "\\\"") + "\""; }

    public static int Main(string[] args)
    {
        string trigger = args[0], result = args[1];
        // Started detached by the test: no console, and Ctrl+C disabled. The command gets a console, with Ctrl+C enabled.
        AllocConsole();
        ShowWindow(GetConsoleWindow(), 0);
        SetConsoleCtrlHandler(IntPtr.Zero, false);
        var start = new ProcessStartInfo(args[2], string.Join(" ", args.Skip(3).Select(Quote)))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var process = Process.Start(start);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        // This helper ignores the Ctrl+C it sends.
        SetConsoleCtrlHandler(IntPtr.Zero, true);
        bool pressed = false;
        while (!process.WaitForExit(200))
        {
            if (!pressed && File.Exists(trigger))
            {
                GenerateConsoleCtrlEvent(0, 0);
                pressed = true;
            }
        }
        process.WaitForExit();
        File.WriteAllText(result, "exit=" + process.ExitCode + "\npressed=" + pressed + "\n--- stdout ---\n" + stdout.Result
            + "\n--- stderr ---\n" + stderr.Result);
        return process.ExitCode;
    }
}
