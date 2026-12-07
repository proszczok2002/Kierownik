using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Kierownik;

internal sealed class FolderLease : IDisposable
{
    private readonly List<SafeFileHandle> handles = [];
    public string FullPath { get; }

    public FolderLease(string path)
    {
        FullPath = Normalize(path);
        string current = Path.GetPathRoot(FullPath)!;
        try
        {
            // Hold each directory open without delete sharing for the full file operation.
            foreach (string part in FullPath[current.Length..].Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                var handle = Open(current, 0x80, FileShare.ReadWrite, directory: true);
                handles.Add(handle);
                var info = Inspect(handle);
                if (!info.Attributes.HasFlag(FileAttributes.Directory) ||
                    info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new UserError("Folder plików musi mieć zwykłą lokalną ścieżkę bez dowiązań.");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 4 || path[1] != ':' ||
            path[3..].Contains(':'))
            throw new UserError("Wybierz folder na dysku lokalnym, np. D:\\Kierownik-Pliki.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length <= 3 || new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Fixed)
            throw new UserError("Wybierz osobny folder na dysku lokalnym.");
        return full;
    }

    public static bool IsInside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static string ValidateInbox(string path)
    {
        using var folder = new FolderLease(path);
        foreach (var location in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            string special = Environment.GetFolderPath(location);
            if (special.Length > 0 && (IsInside(folder.FullPath, special) || IsInside(special, folder.FullPath)))
                throw new UserError("Wybierz osobny folder poza katalogami systemu, programów i ProgramData.");
        }
        return folder.FullPath;
    }

    public FileStream OpenFile(string name)
    {
        if (!FileNames.IsSafe(name))
            throw new UserError("Podaj samą nazwę pliku z listy.");
        var handle = Open(Path.Combine(FullPath, name), 0x80000000, FileShare.Read, directory: false);
        try
        {
            var info = Inspect(handle);
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                FileAttributes.Device)) != 0 || info.NumberOfLinks != 1)
                throw new UserError("Można przesyłać zwykłe pliki z wybranego folderu.");
            return new FileStream(handle, FileAccess.Read, 81920, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var handle in handles.AsEnumerable().Reverse())
            handle.Dispose();
        handles.Clear();
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share, bool directory)
    {
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000;
        const uint overlapped = 0x40000000;
        var handle = CreateFileW(path, access, share, IntPtr.Zero, 3,
            openReparsePoint | (directory ? backupSemantics : overlapped), IntPtr.Zero);
        if (!handle.IsInvalid)
            return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (error is 2 or 3)
            throw new UserError("Nie ma takiego pliku lub folderu.");
        throw new IOException("Windows odmówił otwarcia pliku lub folderu.", new Win32Exception(error));
    }

    private static FileInformation Inspect(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var information) ? information :
        throw new IOException("Windows nie zwrócił informacji o pliku.");

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}

internal static class FileNames
{
    public static bool IsSafe(string name) =>
        name.Length is > 0 and <= 240 &&
        !name.EndsWith(' ') && !name.EndsWith('.') && !name.StartsWith(".") &&
        !name.Any(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) &&
        !Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"\A(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string FromTelegram(string? name, long update, string extension)
    {
        if (name is not null && IsSafe(name) && name.Length <= 180)
            return name;
        return $"telegram-{update}{extension}";
    }
}

internal static class Transfers
{
    public static async Task<string> SaveAsync(Stream source, string destination, string name, long maxBytes,
        CancellationToken stop)
    {
        using var folder = new FolderLease(destination);
        string temporary = Path.Combine(folder.FullPath, $".kierownik-{Guid.NewGuid():N}.part");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                long total = 0;
                int count;
                while ((count = await source.ReadAsync(buffer, stop)) != 0)
                {
                    total += count;
                    if (total > maxBytes)
                        throw new UserError("Plik przekracza limit pobierania.");
                    await file.WriteAsync(buffer.AsMemory(0, count), stop);
                }
                file.Flush(flushToDisk: true);
            }
            stop.ThrowIfCancellationRequested();
            for (int copy = 0; copy < 1000; copy++)
            {
                string finalName = copy == 0 ? name :
                    $"{Path.GetFileNameWithoutExtension(name)} ({copy}){Path.GetExtension(name)}";
                string target = Path.Combine(folder.FullPath, finalName);
                try
                {
                    File.Move(temporary, target);
                    return finalName;
                }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { }
            }
            throw new UserError("W folderze jest za dużo plików o tej nazwie.");
        }
        finally { File.Delete(temporary); }
    }

    public static string List(string path, int page)
    {
        using var folder = new FolderLease(path);
        const int pageSize = 12;
        var names = Directory.EnumerateFiles(folder.FullPath).Select(Path.GetFileName).OfType<string>()
            .Where(FileNames.IsSafe)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Skip((page - 1) * pageSize).Take(pageSize + 1).ToArray();
        if (names.Length == 0)
            return "Na tej stronie nie ma plików.";
        string next = names.Length > pageSize ? $"\nNastępna strona: /pliki {page + 1}" : "";
        return $"Pliki, strona {page}\n{string.Join("\n", names.Take(pageSize).Select(Describe))}\n" +
            $"Aby pobrać plik, wpisz /pobierz i jego nazwę.{next}";

        string Describe(string name)
        {
            try
            {
                using var file = folder.OpenFile(name);
                long bytes = file.Length;
                string size = bytes switch
                {
                    < 1024 => $"{bytes} B",
                    < 1048576 => $"{bytes / 1024d:0.#} KiB",
                    < 1073741824 => $"{bytes / 1048576d:0.#} MiB",
                    _ => $"{bytes / 1073741824d:0.##} GiB"
                };
                return $"{name} ({size})";
            }
            catch (Exception error) when (error is UserError or IOException or UnauthorizedAccessException)
            {
                return $"{name} (rozmiar niedostępny)";
            }
        }
    }
}
