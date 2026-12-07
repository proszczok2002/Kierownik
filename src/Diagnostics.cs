using System.Diagnostics.Eventing.Reader;
using System.Net;
using System.Net.Sockets;

namespace Kierownik;

internal sealed record RemoteTarget(string Host, int Port)
{
    private const int DefaultPort = 6837;

    public override string ToString() => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public static RemoteTarget? Parse(string input)
    {
        string value = input.Trim();
        if (value.Length == 0)
            return null;
        if (value.Length > 253 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            value.IndexOfAny(['/', '\\', '?', '#', '@', '%']) >= 0)
            throw InvalidAddress();
        // IPAddress accepts a bracketed IPv6 endpoint and drops its port. Use the URI parser for endpoints.
        if (!value.StartsWith('[') && value.IndexOf(':') != value.LastIndexOf(':') &&
            IPAddress.TryParse(value, out var address))
            return new RemoteTarget(address.ToString(), DefaultPort);
        if (!Uri.TryCreate("tcp://" + value, UriKind.Absolute, out var uri) ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            uri.Port == 0 || value.EndsWith(':'))
            throw InvalidAddress();
        return new RemoteTarget(uri.IdnHost.Trim('[', ']'), uri.Port < 0 ? DefaultPort : uri.Port);
    }

    private static UserError InvalidAddress() =>
        new("Wpisz nazwę lub adres serwera NVDA Remote, opcjonalnie z portem, np. serwer.example:6837.");
}

internal static class Diagnostics
{
    public static async Task<string> Report(Settings settings, CancellationToken stop)
    {
        string remote = await ProbeRemote(settings.NvdaRemoteAddress, stop);
        stop.ThrowIfCancellationRequested();
        return $"Diagnoza komputera {Environment.MachineName}\n" +
            $"{SystemActions.NvdaProcessStatus(settings.WindowsSid)}\n{remote}\n\n{WindowsErrors()}";
    }

    private static async Task<string> ProbeRemote(string address, CancellationToken stop)
    {
        RemoteTarget? target;
        try { target = RemoteTarget.Parse(address); }
        catch (UserError error) { return $"NVDA Remote: {error.Message}"; }
        if (target is null)
            return "NVDA Remote: wpisz adres serwera w zakładce Diagnostyka.";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(target.Host, target.Port, timeout.Token);
            return $"NVDA Remote {target}: port TCP odpowiada.";
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return $"NVDA Remote {target}: port TCP nie odpowiedział w ciągu 4 sekund.";
        }
        catch (SocketException)
        {
            stop.ThrowIfCancellationRequested();
            return $"NVDA Remote {target}: nie udało się połączyć z portem TCP.";
        }
    }

    private static string WindowsErrors()
    {
        var lines = new List<string>();
        try
        {
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]")
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 5; i++)
            {
                using var entry = reader.ReadEvent(TimeSpan.FromSeconds(1));
                if (entry is null)
                    break;
                string text = $"{entry.TimeCreated:HH:mm} {entry.ProviderName} ({entry.Id})";
                string? detail = null;
                try { detail = entry.FormatDescription(); }
                catch (EventLogException) { }
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    string singleLine = string.Join(" ", detail.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    text += " – " + (singleLine.Length <= 200 ? singleLine : singleLine[..197] + "...");
                }
                lines.Add(text);
            }
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException or TimeoutException)
        {
            lines.Add("Odczyt dziennika systemowego niedostępny.");
        }
        return lines.Count == 0
            ? "Brak błędów i zdarzeń krytycznych w dzienniku System z ostatnich 24 godzin."
            : $"Błędy i zdarzenia krytyczne Windows z ostatnich 24 godzin:\n{string.Join("\n", lines)}";
    }
}
