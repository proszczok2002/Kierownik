using System.Diagnostics;

namespace Kierownik;

internal sealed class UploadReceipts
{
    private readonly List<string> lines = [];
    private int chars;
    private int saved;
    private int failed;
    private long lastChange;

    public bool HasItems => saved + failed > 0;
    public bool IsReady => HasItems && Stopwatch.GetElapsedTime(lastChange) >= TimeSpan.FromSeconds(5);

    public void Add(string name, string? error = null)
    {
        lastChange = Stopwatch.GetTimestamp();
        if (error is null)
            saved++;
        else
            failed++;

        string line = error is null ? name : $"{name} – {error}";
        line = (error is null ? "Zapisano " : "Błąd: ") + line;
        if (chars + line.Length + 1 <= 3600 && lines.Count == saved + failed - 1)
        {
            lines.Add(line);
            chars += line.Length + 1;
        }
    }

    public string Message()
    {
        if (saved + failed == 1)
            return lines[0];
        string omitted = saved + failed > lines.Count
            ? $"\nPozostałe pliki wliczono do podsumowania ({saved + failed - lines.Count})." : "";
        return $"Pliki zapisane: {saved}. Błędy: {failed}.\n{string.Join("\n", lines)}{omitted}";
    }

    public void Clear()
    {
        lines.Clear();
        chars = saved = failed = 0;
    }
}
