namespace Kierownik;

internal sealed record DiskSpace(string Volume, long FreeBytes, long TotalBytes);

internal sealed class DiskMonitoring(AppStorage storage, Func<IReadOnlyList<DiskSpace>>? measure = null,
    TimeProvider? timeProvider = null)
{
    public const int DefaultThresholdGiB = 10;
    public const int MaximumThresholdGiB = 100000;
    private const long BytesPerGiB = 1024L * 1024 * 1024;
    private readonly Func<IReadOnlyList<DiskSpace>> readDisks = measure ?? ReadDisks;
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private (string Profile, string Volumes, int Threshold)? previousCheck;
    private long checkedAt;

    public async Task Check(Settings settings, string profile, Func<string, CancellationToken, Task> send,
        CancellationToken stop)
    {
        var target = (profile, settings.DiskAlertVolumes, settings.DiskAlertMinimumGiB);
        if (target == previousCheck && time.GetElapsedTime(checkedAt) < TimeSpan.FromMinutes(1))
            return;

        var selected = SelectedVolumes(settings.DiskAlertVolumes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var state = storage.LoadDiskAlerts();
        bool sameProfile = state?.Profile == profile;
        var below = new HashSet<string>(sameProfile ? state!.BelowThreshold : [], StringComparer.OrdinalIgnoreCase);
        var updated = below.Where(selected.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var messages = new List<string>();
        if (selected.Count > 0)
        {
            long threshold = settings.DiskAlertMinimumGiB * BytesPerGiB;
            foreach (var disk in readDisks().Where(disk => selected.Contains(disk.Volume)))
            {
                if (disk.FreeBytes < threshold && updated.Add(disk.Volume))
                    messages.Add($"{disk.Volume} ma mało miejsca. Wolne {GiB(disk.FreeBytes)} GiB, próg {settings.DiskAlertMinimumGiB} GiB.");
                else if (disk.FreeBytes >= threshold && updated.Remove(disk.Volume))
                    messages.Add($"{disk.Volume} ma znów wystarczająco miejsca. Wolne {GiB(disk.FreeBytes)} GiB.");
            }
        }

        if (messages.Count > 0)
            await send(string.Join("\n", messages), stop);
        if (!below.SetEquals(updated) || (!sameProfile && state is not null))
            storage.SaveDiskAlerts(new DiskAlertState(profile, [.. updated.Order(StringComparer.OrdinalIgnoreCase)]));
        previousCheck = target;
        checkedAt = time.GetTimestamp();
    }

    public static IEnumerable<string> SelectedVolumes(string saved) =>
        saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.Length == 2 && char.IsAsciiLetter(item[0]) && item[1] == ':')
            .Select(item => item.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<DriveInfo> FixedDrives() =>
        DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed);

    public static IReadOnlyList<DiskSpace> ReadDisks()
    {
        var disks = new List<DiskSpace>();
        foreach (var drive in FixedDrives())
        {
            try
            {
                if (drive.IsReady)
                    disks.Add(new DiskSpace(drive.Name.TrimEnd('\\'), drive.AvailableFreeSpace, drive.TotalSize));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return disks;
    }

    public static string GiB(long bytes) => $"{bytes / (double)BytesPerGiB:0.0}";
}
