using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Kierownik;

internal static class SystemActions
{
    public static string Status(Settings settings, BootStamp? boot)
    {
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var ram = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        string memory = GlobalMemoryStatusEx(ref ram)
            ? $"RAM: {GiB(ram.Available)} GiB wolne z {GiB(ram.Total)} GiB\n" : "";
        string started = boot is null ? "" : $"Ostatni start Windows: {boot.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n";
        return $"{Environment.MachineName}\nWindows {Environment.OSVersion.Version}\n{started}" +
            $"Czas pracy: {uptime.Days} dni, {uptime.Hours} godz., {uptime.Minutes} min\n{memory}" +
            $"Bot API: {(settings.LocalApi ? "lokalne" : "publiczne Telegrama")}.";
    }

    public static BootStamp? LastBoot()
    {
        try
        {
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12]]")
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query);
            using var entry = reader.ReadEvent(TimeSpan.FromSeconds(2));
            return entry?.RecordId is long id && entry.TimeCreated is DateTime time
                ? new BootStamp(id, time.ToUniversalTime()) : null;
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException or TimeoutException)
        {
            return null;
        }
    }

    public static string Disks()
    {
        var disks = DiskMonitoring.ReadDisks();
        return disks.Count == 0 ? "Nie udało się odczytać dysków lokalnych." : string.Join("\n",
            disks.Select(disk => $"{disk.Volume}\\  {DiskMonitoring.GiB(disk.FreeBytes)} / {DiskMonitoring.GiB(disk.TotalBytes)} GiB wolne"));
    }

    public static string NvdaProcessStatus(string windowsSid)
    {
        var found = new List<int>();
        bool incomplete = false;
        var processes = Process.GetProcessesByName("nvda");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.HasExited || process.SessionId == 0)
                        continue;
                    if (windowsSid.Length > 0)
                    {
                        if (!OpenProcessToken(process.SafeHandle, 0x0008, out var token))
                        {
                            incomplete = true;
                            continue;
                        }
                        using (token)
                        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                        {
                            if (identity.User?.Value != windowsSid)
                                continue;
                        }
                    }
                    found.Add(process.SessionId);
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    incomplete = true;
                }
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
        if (found.Count > 0)
            return $"Proces NVDA: wykryty w sesji Windows {string.Join(", ", found.Distinct().Order())}.";
        if (incomplete)
            return "Proces NVDA: Windows nie udostępnił pełnego odczytu.";
        return windowsSid.Length == 0
            ? "Proces NVDA: brak w sesjach użytkowników."
            : "Proces NVDA: brak w sesjach konta wybranego w ustawieniach.";
    }

    public static async Task<bool> RestartWindows(CancellationToken stop)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
            ArgumentList = { "/r", "/t", "0", "/d", "p:0:0", "/c", "Kierownik – restart zatwierdzony przez właściciela" },
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (process is null)
            return false;
        await process.WaitForExitAsync(stop);
        if (process.ExitCode == 0)
            return true;
        AppStorage.Installed.Log($"Windows odrzucił restart (kod {process.ExitCode}).");
        return false;
    }

    public static Task<string> RestartNvda(Settings settings, CancellationToken stop) => Task.Run(() =>
    {
        if (!File.Exists(settings.NvdaExe))
            throw new UserError("Nie ma skonfigurowanego pliku nvda.exe. Sprawdź ustawienia.");
        string? configuration = string.IsNullOrEmpty(settings.NvdaConfig) ? null : ValidateNvdaConfig(settings.NvdaConfig);
        var target = FindUserSession(settings.WindowsSid);
        using var token = target.Token;
        if (token is null)
            throw new UserError("Wybrane konto nie ma zalogowanej sesji Windows.");
        stop.ThrowIfCancellationRequested();
        bool forced = StopOwnedNvda(settings, target.SessionId, token);
        return RunInSession(token, "--nvda-session", settings.NvdaExe, configuration) switch
        {
            0 => (forced ? "NVDA uruchomione po wymuszonym zamknięciu. Wczyta ostatni zapis konfiguracji. " :
                "NVDA uruchomione w sesji wskazanego użytkownika. ") +
                "Jeśli autopołączenie Remote było zapisane, NVDA podejmie próbę połączenia.",
            3 => "NVDA zakończyło się zaraz po uruchomieniu. Sprawdź jego log.",
            _ => "Nie udało się uruchomić ponownie NVDA. Sprawdź dziennik i ustawienia."
        };
    }, stop);

    public static string ValidateNvdaConfig(string path)
    {
        string folder = FolderLease.Normalize(path);
        if (!File.Exists(Path.Combine(folder, "nvda.ini")))
            throw new UserError("W wybranym folderze brakuje nvda.ini. Wskaż folder zapisanej konfiguracji NVDA.");
        return folder;
    }

    private static (SafeAccessTokenHandle? Token, uint SessionId) FindUserSession(string expectedSid)
    {
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var address, out int count))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        SafeAccessTokenHandle? selected = null;
        try
        {
            int size = Marshal.SizeOf<SessionInformation>();
            var sessions = new List<SessionInformation>();
            for (int i = 0; i < count; i++)
                sessions.Add(Marshal.PtrToStructure<SessionInformation>(IntPtr.Add(address, i * size)));
            uint selectedId = 0;
            int selectedState = -1;
            foreach (var session in sessions.Where(x => x.Id != 0 && x.State is 0 or 4).OrderBy(x => x.State))
            {
                if (selected is not null && session.State != selectedState)
                    break;
                if (!WTSQueryUserToken(session.Id, out var token))
                    continue;
                bool keep = false;
                try
                {
                    using var identity = new WindowsIdentity(token.DangerousGetHandle());
                    if (identity.User?.Value != expectedSid)
                        continue;
                    if (selected is not null)
                        throw new UserError("Na tym koncie jest kilka pasujących sesji Windows. Zostaw jedną sesję.");
                    selected = token;
                    selectedId = session.Id;
                    selectedState = session.State;
                    keep = true;
                }
                finally { if (!keep) token.Dispose(); }
            }
            var result = selected;
            selected = null;
            return (result, selectedId);
        }
        finally
        {
            selected?.Dispose();
            WTSFreeMemory(address);
        }
    }

    private static bool StopOwnedNvda(Settings settings, uint session, SafeAccessTokenHandle sessionToken)
    {
        var instances = Process.GetProcessesByName("nvda");
        try
        {
            var matching = new List<Process>();
            foreach (var process in instances)
            {
                if (process.HasExited || process.SessionId != session)
                    continue;
                if (!OpenProcessToken(process.SafeHandle, 0x0008, out var token))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                using (token)
                using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                {
                    if (identity.User?.Value != settings.WindowsSid)
                        continue;
                }
                var path = new StringBuilder(32768);
                int length = path.Capacity;
                if (!QueryFullProcessImageNameW(process.SafeHandle, 0, path, ref length))
                {
                    if (process.HasExited)
                        continue;
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                if (!string.Equals(path.ToString(), settings.NvdaExe, StringComparison.OrdinalIgnoreCase))
                    throw new UserError("W sesji działa NVDA z innej ścieżki. Dopasuj ścieżkę w ustawieniach.");
                matching.Add(process);
            }

            bool forced = false;
            foreach (var process in matching)
            {
                if (process.HasExited)
                    continue;
                try
                {
                    if (RunInSession(sessionToken, "--nvda-session-quit", process.Id.ToString()) == 0 &&
                        process.WaitForExit(4500))
                        continue;
                }
                catch (Win32Exception) { }
                if (process.HasExited)
                    continue;
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { continue; }
                forced = true;
                if (!process.WaitForExit(5000))
                    throw new UserError("Windows nie zakończył poprzedniej kopii NVDA.");
            }
            return forced;
        }
        finally
        {
            foreach (var instance in instances)
                instance.Dispose();
        }
    }

    private static int RunInSession(SafeAccessTokenHandle token, string action, string argument, string? configuration = null)
    {
        if (!CreateEnvironmentBlock(out var environment, token, false))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var startup = new StartupInformation
            {
                Size = Marshal.SizeOf<StartupInformation>(),
                Desktop = @"winsta0\default"
            };
            string executable = Environment.ProcessPath!;
            var command = new StringBuilder($"\"{executable}\" {action} \"{argument}\"");
            if (configuration is not null)
                command.Append($" \"{configuration}\"");
            const uint createUnicodeEnvironment = 0x400;
            if (!CreateProcessAsUserW(token, executable, command, IntPtr.Zero, IntPtr.Zero, false,
                    createUnicodeEnvironment, environment, AppContext.BaseDirectory, ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using var process = new SafeWaitHandle(info.Process, true);
            using var thread = new SafeWaitHandle(info.Thread, true);
            using var wait = new EventWaitHandle(false, EventResetMode.AutoReset);
            wait.SafeWaitHandle = process;
            if (!wait.WaitOne(TimeSpan.FromSeconds(12)) ||
                !GetExitCodeProcess(process, out uint exit))
                return 1;
            return (int)exit;
        }
        finally { DestroyEnvironmentBlock(environment); }
    }

    public static int StartNvdaInCurrentSession(string executable, string? configuration)
    {
        using var self = Process.GetCurrentProcess();
        if (self.SessionId == 0 || !Path.IsPathFullyQualified(executable) ||
            !Path.GetFileName(executable).Equals("nvda.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
            return 1;
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            };
            if (configuration is not null)
            {
                start.ArgumentList.Add("--config-path");
                start.ArgumentList.Add(ValidateNvdaConfig(configuration));
            }
            using var fresh = Process.Start(start);
            return fresh is not null && !fresh.WaitForExit(2500) ? 0 : 3;
        }
        catch (Win32Exception) { return 1; }
        catch (InvalidOperationException) { return 1; }
        catch (UserError) { return 1; }
    }

    public static int RequestNvdaExit(uint pid)
    {
        var window = FindWindowW("wxWindowClassNR", "NVDA");
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out uint windowProcess) == 0 ||
            windowProcess != pid)
            return 1;
        const uint quit = 0x0012;
        return PostMessageW(window, quit, IntPtr.Zero, IntPtr.Zero) ? 0 : 1;
    }

    private static string GiB(ulong bytes) => $"{bytes / (1024d * 1024 * 1024):0.0}";

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, ExtendedAvailable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInformation
    {
        public uint Id;
        public IntPtr StationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInformation
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedPointer, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out SafeAccessTokenHandle token);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr address);
    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, SafeAccessTokenHandle token, bool inherit);
    [DllImport("userenv.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string application,
        StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags,
        IntPtr environment, string directory, ref StartupInformation startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint code);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindWindowW(string className, string windowName);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
}
