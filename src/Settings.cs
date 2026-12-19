using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Kierownik;

internal sealed record Settings
{
    public const string CloudAddress = "https://api.telegram.org";
    public const string DefaultLocalAddress = "http://127.0.0.1:8087";
    public bool Enabled { get; init; }
    public long Owner { get; init; }
    public string ProtectedToken { get; init; } = "";
    public ApiMode Mode { get; init; }
    public int LocalPort { get; init; } = 8087;
    public int ApiId { get; init; }
    public string ProtectedApiHash { get; init; } = "";
    public string LocalAddress { get; init; } = DefaultLocalAddress;
    public string ApiFiles { get; init; } = "";
    public string Inbox { get; init; } = "";
    public int TransferLimitMb { get; init; } = 256;
    public bool AllowRestart { get; init; }
    public bool AllowShutdown { get; init; }
    public bool AllowNvda { get; init; }
    public string WindowsAccount { get; init; } = "";
    public string WindowsSid { get; init; } = "";
    public string NvdaExe { get; init; } = "";
    public string NvdaConfig { get; init; } = "";
    public string NvdaRemoteAddress { get; init; } = "";
    public string DiskAlertVolumes { get; init; } = "";
    public int DiskAlertMinimumGiB { get; init; } = DiskMonitoring.DefaultThresholdGiB;

    public bool LocalApi => Mode != ApiMode.Cloud;
    public Uri Endpoint => Mode switch
    {
        ApiMode.Managed => new($"http://127.0.0.1:{LocalPort}/"),
        ApiMode.Existing => ValidateEndpoint(LocalAddress),
        _ => new(CloudAddress)
    };

    public string ReadToken() => ReadSecret(ProtectedToken);
    public static string ReadSecret(string protectedValue) => protectedValue.Length == 0 ? "" :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue),
            null, DataProtectionScope.LocalMachine));

    public static string ProtectToken(string token) => token.Length == 0 ? "" : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.LocalMachine));

    public static bool TokenIsValid(string token) =>
        Regex.IsMatch(token, @"\A[0-9]{1,20}:[A-Za-z0-9_-]{20,128}\z", RegexOptions.CultureInvariant);

    public static Uri ValidateEndpoint(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var address) ||
            (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback)) ||
            address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
            throw new UserError("Wpisz adres HTTPS lub lokalny HTTP, np. http://127.0.0.1:8087.");

        return new(address.AbsoluteUri.TrimEnd('/') + "/");
    }

    public void ValidateForUse(string token)
    {
        if (!TokenIsValid(token))
            throw new UserError("Wklej token bota z BotFather.");
        if (Owner <= 0)
            throw new UserError("Wpisz dodatni identyfikator swojego prywatnego czatu Telegram.");

        _ = Endpoint;
        if (!Enum.IsDefined(Mode))
            throw new UserError("Wybierz tryb Bot API.");
        if (Mode == ApiMode.Managed && (LocalPort is < 1024 or > 65535 || ApiId <= 0 ||
            !Regex.IsMatch(ReadSecret(ProtectedApiHash), @"\A[0-9a-fA-F]{32}\z")))
            throw new UserError("Wpisz poprawny API ID, API hash i port od 1024 do 65535.");
        if (TransferLimitMb is < 1 or > 2000)
            throw new UserError("Limit transferu musi wynosić od 1 do 2000 MB.");
        if (DiskAlertMinimumGiB is < 1 or > DiskMonitoring.MaximumThresholdGiB)
            throw new UserError($"Próg wolnego miejsca musi wynosić od 1 do {DiskMonitoring.MaximumThresholdGiB} GiB.");
    }
}

internal enum ApiMode { Cloud, Managed, Existing }

internal sealed class UserError(string message) : Exception(message);

internal sealed record ServiceStatus(string Text, DateTimeOffset Time);
internal sealed record PollState(string Profile, long NextUpdate, DateTimeOffset SeenAt);
internal sealed record BootStamp(long RecordId, DateTimeOffset Time);
internal sealed record RestartNotice(string Profile, BootStamp? PreviousBoot, DateTimeOffset RequestedAt, uint DelaySeconds = 0);
internal sealed record DiskAlertState(string Profile, string[] BelowThreshold);

internal sealed class AppStorage(string home)
{
    public static AppStorage Installed { get; } = new(AppContext.BaseDirectory);
    public string PrivateDir => Path.Combine(home, "dane");
    public string LogPath => Path.Combine(PrivateDir, "kierownik.log");
    public string ApiDirectory => Path.Combine(PrivateDir, "telegram");
    public string Instructions => Path.Combine(home, "Instrukcja.txt");
    private string SettingsPath => Path.Combine(PrivateDir, "ustawienia.json");
    private string StatePath => Path.Combine(PrivateDir, "odbior.json");
    private string RestartPath => Path.Combine(PrivateDir, "restart.json");
    private string DiskAlertPath => Path.Combine(PrivateDir, "dyski.json");
    private string StatusPath => Path.Combine(home, "stan.json");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true
    };

    public void Initialize()
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        DirectorySecurity security = new();
        security.SetAccessRuleProtection(true, false);
        foreach (var identity in new[] { admins, system })
            security.AddAccessRule(new FileSystemAccessRule(identity, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
        var directory = new DirectoryInfo(PrivateDir);
        directory.Create(security);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Katalog danych Kierownika jest dowiązaniem.");
        directory.SetAccessControl(security);
    }

    public Settings LoadSettings() => Read<Settings>(SettingsPath) ?? new();
    public void SaveSettings(Settings settings) => Write(SettingsPath, settings);
    public PollState? LoadState() => Read<PollState>(StatePath);
    public void SaveState(PollState state) => Write(StatePath, state);
    public RestartNotice? LoadRestartNotice() => Read<RestartNotice>(RestartPath);
    public void SaveRestartNotice(RestartNotice notice) => Write(RestartPath, notice);
    public void ClearRestartNotice() => File.Delete(RestartPath);
    public DiskAlertState? LoadDiskAlerts() => Read<DiskAlertState>(DiskAlertPath);
    public void SaveDiskAlerts(DiskAlertState state) => Write(DiskAlertPath, state);
    public ServiceStatus? LoadStatus() => Read<ServiceStatus>(StatusPath);
    public void SaveStatus(string status) => Write(StatusPath, new ServiceStatus(status, DateTimeOffset.Now));

    public void Log(string message)
    {
        if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= 512 * 1024)
            File.Move(LogPath, Path.Combine(PrivateDir, "kierownik.poprzedni.log"), overwrite: true);
        File.AppendAllText(LogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {message}{Environment.NewLine}");
    }

    private static T? Read<T>(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(file, JsonOptions);
        }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
    }

    private static void Write<T>(string path, T value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value, JsonOptions);
                file.Flush(flushToDisk: true);
            }
            ReplaceSnapshot(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void ReplaceSnapshot(string temporary, string path)
    {
        const uint deleteAccess = 0x00010000;
        const uint openExisting = 3;
        const int fileRenameInfoEx = 22;
        const uint replaceIfExists = 1;
        const uint posixSemantics = 2;

        // FILE_RENAME_INFO contains flags, a pointer-aligned null RootDirectory, and a UTF-16 path.
        string destination = Path.GetFullPath(path);
        int lengthOffset = 2 * IntPtr.Size;
        int nameOffset = lengthOffset + sizeof(uint);
        int nameBytes = Encoding.Unicode.GetByteCount(destination);
        byte[] rename = new byte[nameOffset + nameBytes + sizeof(char)];
        BinaryPrimitives.WriteUInt32LittleEndian(rename, replaceIfExists | posixSemantics);
        BinaryPrimitives.WriteInt32LittleEndian(rename.AsSpan(lengthOffset), nameBytes);
        Encoding.Unicode.GetBytes(destination, rename.AsSpan(nameOffset));

        // Delete-only access keeps both the old snapshot and new opens readable across replacement.
        int error;
        using (var file = CreateFileW(Path.GetFullPath(temporary), deleteAccess, FileShare.ReadWrite | FileShare.Delete,
                   IntPtr.Zero, openExisting, 0, IntPtr.Zero))
        {
            if (file.IsInvalid)
                Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
            if (SetFileInformationByHandle(file, fileRenameInfoEx, rename, (uint)rename.Length))
                return;
            error = Marshal.GetLastPInvokeError();
        }

        // Some file systems do not support this rename mode. Preserve the ordinary same-directory move there.
        if (error is 1 or 50)
            File.Move(temporary, destination, overwrite: true);
        else
            Marshal.ThrowExceptionForHR(unchecked((int)0x80070000) | error);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, byte[] information, uint size);
}
