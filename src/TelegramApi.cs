using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kierownik;

internal sealed class TelegramApi : IDisposable
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly Uri endpoint;
    private readonly string token;
    private readonly HttpClient client;

    public TelegramApi(Uri endpoint, string token, int? managedProcess = null)
    {
        this.endpoint = endpoint;
        this.token = token;
        client = managedProcess is int pid ? new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectCallback = (_, stop) => LocalBotServer.Connect(endpoint.Port, pid, stop)
        }) { Timeout = Timeout.InfiniteTimeSpan } : Http;
    }

    public void Dispose()
    {
        if (client != Http)
            client.Dispose();
    }

    public Task<JsonElement> GetMe(CancellationToken stop) => Call("getMe", new { }, stop);
    public Task<JsonElement> Logout(CancellationToken stop) => Call("logOut", new { }, stop);
    public Task<JsonElement> Updates(long? offset, int timeout, CancellationToken stop) => Call("getUpdates",
        new { offset, timeout, limit = 20, allowed_updates = new[] { "message" } },
        stop, TimeSpan.FromSeconds(35));

    public Task<JsonElement> Send(long owner, string text, CancellationToken stop) =>
        Call("sendMessage", new { chat_id = owner, text }, stop);

    public async Task SetCommands(Settings settings, CancellationToken stop)
    {
        var commands = new List<object>
        {
            new { command = "start", description = "Pokaż komendy Kierownika" },
            new { command = "status", description = "Sprawdź system i czas pracy" },
            new { command = "dyski", description = "Sprawdź miejsce na dyskach" },
            new { command = "diagnoza", description = "Sprawdź NVDA, serwer Remote i błędy Windows" }
        };
        if (settings.AllowNvda)
            commands.Add(new { command = "nvda", description = "Uruchom ponownie NVDA" });
        if (settings.AllowRestart)
        {
            commands.Add(new { command = "restart", description = "Restart Windows po odpowiedzi tak" });
            commands.Add(new { command = "restartpo", description = "Restart po podanej liczbie sekund" });
        }
        if (settings.AllowShutdown)
        {
            commands.Add(new { command = "wylacz", description = "Wyłącz komputer po odpowiedzi tak" });
            commands.Add(new { command = "wylaczpo", description = "Wyłącz komputer po podanej liczbie sekund" });
        }
        if (settings.Inbox.Length > 0)
        {
            commands.Add(new { command = "pliki", description = "Pokaż pliki ze wspólnego folderu" });
            commands.Add(new { command = "pobierz", description = "Pobierz plik z listy" });
        }
        await Call("setMyCommands", new { commands, scope = new { type = "chat", chat_id = settings.Owner } }, stop);
    }

    public async Task<string> Receive(string fileId, string name, Settings settings, long maxBytes,
        CancellationToken stop)
    {
        var info = await Call("getFile", new { file_id = fileId }, stop);
        if (info.Number("file_size") > maxBytes)
            throw new UserError("Plik przekracza limit pobierania.");
        string path = info.String("file_path") ?? throw new UserError("Telegram nie udostępnił pliku.");
        if (Path.IsPathRooted(path) || path.StartsWith('/'))
        {
            if (!settings.LocalApi || string.IsNullOrEmpty(settings.ApiFiles) || !Path.IsPathFullyQualified(path))
                throw new UserError("Bot API zwróciło ścieżkę lokalną. Ustaw jego katalog danych na tym komputerze albo użyj serwera zwracającego względne ścieżki.");
            string full = Path.GetFullPath(path);
            string root = FolderLease.Normalize(settings.ApiFiles);
            if (!FolderLease.IsInside(full, root) || full.Equals(root, StringComparison.OrdinalIgnoreCase))
                throw new UserError("Plik Bot API jest poza ustawionym katalogiem danych.");
            using var folder = new FolderLease(Path.GetDirectoryName(full)!);
            await using var source = folder.OpenFile(Path.GetFileName(full));
            if (source.Length > maxBytes)
                throw new UserError("Plik przekracza limit pobierania.");
            return await Transfers.SaveAsync(source, settings.Inbox, name, maxBytes, stop);
        }

        string[] segments = path.Split('/');
        if (segments.Any(x => !FileNames.IsSafe(x)))
            throw new UserError("Bot API zwróciło nieprawidłową ścieżkę pliku.");
        var uri = new Uri(endpoint, $"file/bot{token}/" + string.Join("/", segments.Select(Uri.EscapeDataString)));
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, stop);
        CheckStatus(response.StatusCode);
        if (response.Content.Headers.ContentLength > maxBytes)
            throw new UserError("Plik przekracza limit pobierania.");
        await using var input = await response.Content.ReadAsStreamAsync(stop);
        return await Transfers.SaveAsync(input, settings.Inbox, name, maxBytes, stop);
    }

    public async Task Upload(long owner, string folderPath, string name, long maxBytes, CancellationToken stop)
    {
        using var folder = new FolderLease(folderPath);
        await using var input = folder.OpenFile(name);
        if (input.Length > maxBytes)
            throw new UserError("Plik przekracza limit wysyłania.");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(owner.ToString(CultureInfo.InvariantCulture)), "chat_id");
        form.Add(new StreamContent(input), "document", name);
        await Post("sendDocument", form, stop);
    }

    private async Task<JsonElement> Call(string method, object parameters, CancellationToken stop,
        TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        using var body = JsonContent.Create(parameters);
        return await Post(method, body, deadline.Token);
    }

    private async Task<JsonElement> Post(string method, HttpContent body, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, $"./bot{token}/{method}"));
        request.Content = body;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        if ((int)response.StatusCode is >= 300 and < 400)
            CheckStatus(response.StatusCode);
        long responseLimit = method == "getUpdates" ? 5_000_000 : 400_000;
        if (!response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType != "application/json")
            CheckStatus(response.StatusCode);
        if (response.Content.Headers.ContentLength > responseLimit)
            throw new TelegramError(-1);
        await response.Content.LoadIntoBufferAsync(responseLimit, stop);
        await using var stream = await response.Content.ReadAsStreamAsync(stop);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: stop);
        var root = json.RootElement;
        if (root.Get("ok").ValueKind != JsonValueKind.True)
            throw new TelegramError((int)(root.Number("error_code") ?? (int)response.StatusCode),
                (int)(root.Get("parameters").Number("retry_after") ?? 0));
        CheckStatus(response.StatusCode);
        if (!root.TryGetProperty("result", out var result))
            throw new TelegramError(-1);
        return result.Clone();
    }

    private static void CheckStatus(HttpStatusCode code)
    {
        if ((int)code is < 200 or >= 300)
            throw new TelegramError((int)code);
    }
}

internal sealed class TelegramError(int code, int wait = 0) : Exception
{
    public int Code => code;
    public int RetrySeconds => Math.Clamp(wait, 0, 3600);
    public string SafeMessage => Code switch
    {
        401 or 404 => $"Bot API ({Code}). Sprawdź token oraz adres.",
        409 => "Bot API (409). Sprawdź, czy ten bot ma webhook lub drugi proces odbierający aktualizacje.",
        429 => "Bot API (429). Telegram ograniczył liczbę wywołań.",
        413 => "Bot API (413). Serwer odrzucił rozmiar przesyłanego pliku.",
        -1 => "Bot API zwróciło nieprawidłową odpowiedź.",
        _ => $"Bot API zwróciło błąd {Code}."
    };
}

internal static class JsonFields
{
    public static JsonElement Get(this JsonElement item, string field) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(field, out var value) ? value : default;
    public static string? String(this JsonElement item, string field)
    {
        var value = item.Get(field);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
    public static long? Number(this JsonElement item, string field)
    {
        var value = item.Get(field);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
    }
}
