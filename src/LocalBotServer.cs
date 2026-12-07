using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kierownik;

internal sealed class LocalBotServer(string dataPath) : IDisposable
{
    private Process? process;
    private SafeFileHandle? job;
    private (int Port, int Id, string Hash) credentials;

    public int? ProcessId => process is { HasExited: false } ? process.Id : null;
    public string MediaPath => Path.Combine(dataPath, "media");

    public async Task EnsureRunning(Settings settings, CancellationToken stop)
    {
        var target = (settings.LocalPort, settings.ApiId, settings.ProtectedApiHash);
        if (credentials == target && ProcessId is not null)
            return;

        Stop();
        string exe = Path.Combine(AppContext.BaseDirectory, "telegram-api", "telegram-bot-api.exe");
        if (!File.Exists(exe))
            throw new UserError("Brak lokalnego Bot API. Zainstaluj ponownie Kierownika.");
        string database = Path.Combine(dataPath, "db");
        string temporary = Path.Combine(dataPath, "temp");
        foreach (string directory in new[] { dataPath, database, temporary, MediaPath })
        {
            Directory.CreateDirectory(directory);
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new UserError("Folder danych Bot API zawiera dowiązanie.");
        }
        ProcessStartInfo start = new(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        };
        foreach (string arg in new[]
        {
            "--local", "--http-ip-address=127.0.0.1", $"--http-port={settings.LocalPort}",
            $"--dir={database}", $"--files-dir={MediaPath}", $"--temp-dir={temporary}",
            "--verbosity=0", "--log-max-file-size=1048576", $"--log={Path.Combine(dataPath, "bot-api.log")}"
        })
            start.ArgumentList.Add(arg);
        start.Environment["TELEGRAM_API_ID"] = settings.ApiId.ToString(CultureInfo.InvariantCulture);
        start.Environment["TELEGRAM_API_HASH"] = Settings.ReadSecret(settings.ProtectedApiHash);

        job = CreateJobObjectW(IntPtr.Zero, null);
        try
        {
            if (job.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimitInformation { Basic = new BasicLimitInformation { Flags = 0x2000 } };
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            process = Process.Start(start) ?? throw new UserError("Windows nie uruchomił lokalnego Bot API.");
            if (!AssignProcessToJobObject(job, process.SafeHandle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            for (int attempt = 0; attempt < 75 && !process.HasExited; attempt++)
            {
                if (OwnsSocket(settings.LocalPort, 0, process.Id, listen: true))
                {
                    credentials = target;
                    return;
                }
                await Task.Delay(200, stop);
            }
            throw new UserError($"Lokalne Bot API nie otworzyło portu {settings.LocalPort}. Sprawdź port i dziennik Bot API.");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        job?.Dispose();
        job = null;
        if (process is null)
            return;
        try
        {
            if (!process.WaitForExit(1500))
            {
                process.Kill();
                process.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException) { }
        finally
        {
            process.Dispose();
            process = null;
        }
    }

    public void Dispose() => Stop();

    public static async ValueTask<Stream> Connect(int port, int pid, CancellationToken stop)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, stop);
            int clientPort = ((IPEndPoint)socket.LocalEndPoint!).Port;
            // Confirm who accepted this exact TCP connection before sending the bot token.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (OwnsSocket(port, clientPort, pid, listen: false))
                    return new NetworkStream(socket, ownsSocket: true);
                await Task.Delay(25, stop);
            }
            throw new HttpRequestException("Port nie należy do procesu Bot API Kierownika.");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool OwnsSocket(int port, int clientPort, int pid, bool listen)
    {
        const int addressFamily = 2;
        int table = listen ? 3 : 5;
        uint size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, table, 0);
        if (size == 0)
            return false;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, addressFamily, table, 0) != 0)
                return false;
            int count = Marshal.ReadInt32(buffer);
            for (int i = 0; i < count; i++)
            {
                var row = IntPtr.Add(buffer, 4 + i * 24);
                if (Marshal.ReadInt32(row, 20) != pid || Marshal.ReadInt32(row, 0) != (listen ? 2 : 5))
                    continue;
                int localPort = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row, 8));
                int remotePort = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row, 16));
                if (localPort == port && (listen || remotePort == clientPort))
                    return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass,
        ref ExtendedLimitInformation information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref uint size, bool sort, int family, int kind, uint reserved);
}
