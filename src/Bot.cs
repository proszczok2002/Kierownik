using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kierownik;

internal sealed class Bot(AppStorage storage, Func<Settings, CancellationToken, Task<string>> restartNvda,
    Func<CancellationToken, Task<bool>> restartWindows, Func<BootStamp?>? readLastBoot = null,
    DiskMonitoring? diskMonitoring = null)
{
    private readonly Func<BootStamp?> lastBoot = readLastBoot ?? SystemActions.LastBoot;
    private readonly DiskMonitoring monitor = diskMonitoring ?? new DiskMonitoring(storage);
    private readonly UploadReceipts receipts = new();
    private (long SentAt, long Timestamp)? pendingRestart;
    private string? currentStatus;
    private long statusWritten;
    private string? commandProfile;
    private string? receiptProfile;

    public async Task Run(CancellationToken stop)
    {
        int failures = 0;
        using var localApi = new LocalBotServer(storage.ApiDirectory);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            try
            {
                var settings = storage.LoadSettings();
                if (!settings.Enabled)
                {
                    localApi.Stop();
                    pendingRestart = null;
                    commandProfile = null;
                    receipts.Clear();
                    Publish("Odbieranie poleceń wyłączone w ustawieniach.");
                    continue;
                }

                string token = settings.ReadToken();
                settings.ValidateForUse(token);
                if (settings.Mode == ApiMode.Managed)
                    await localApi.EnsureRunning(settings, stop);
                else
                    localApi.Stop();
                int? apiProcess = settings.Mode == ApiMode.Managed
                    ? localApi.ProcessId ?? throw new UserError("Lokalne Bot API zakończyło pracę.")
                    : null;
                using var api = new TelegramApi(settings.Endpoint, token, apiProcess);
                // Reset the offset when the bot, endpoint or owner changes.
                string profile = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes($"{token}:{settings.Endpoint}:{settings.Owner}")));
                if (receiptProfile != profile)
                {
                    receipts.Clear();
                    receiptProfile = profile;
                }
                string settingsProfile = $"{profile}:{settings.AllowNvda}:{settings.AllowRestart}:{settings.Inbox.Length > 0}";
                if (commandProfile != settingsProfile)
                {
                    pendingRestart = null;
                    try
                    {
                        await api.SetCommands(settings.Owner, settings.AllowNvda, settings.AllowRestart,
                            settings.Inbox.Length > 0, stop);
                    }
                    catch (TelegramError error) when (error.Code == 400)
                    {
                        // Telegram cannot attach a chat-specific menu until the owner opens the bot.
                        storage.Log("Menu Telegrama jest niedostępne dla ustawionego czatu.");
                    }
                    commandProfile = settingsProfile;
                }

                await NotifyRestart(api, settings.Owner, profile, stop);
                await monitor.Check(settings, profile, (text, cancellation) => api.Send(settings.Owner, text, cancellation), stop);
                var state = storage.LoadState();
                long? offset = state?.Profile == profile && state.SeenAt > DateTimeOffset.UtcNow.AddDays(-6)
                    ? state.NextUpdate : null;
                var updates = await api.Updates(offset, receipts.HasItems ? 3 : 20, stop);
                if (updates.ValueKind != JsonValueKind.Array)
                    throw new TelegramError(-1);
                failures = 0;
                Publish(settings.LocalApi ? "Połączono z lokalnym Bot API." : "Połączono z publicznym Bot API Telegrama.");
                bool settingsChanged = false;
                foreach (var update in updates.EnumerateArray())
                {
                    stop.ThrowIfCancellationRequested();
                    // A save during long polling must invalidate the previous owner's authorization.
                    if (settings != storage.LoadSettings())
                    {
                        pendingRestart = null;
                        commandProfile = null;
                        settingsChanged = true;
                        break;
                    }
                    if (update.Number("update_id") is not long id || id < 0 || id == long.MaxValue ||
                        (offset is long previous && id < previous))
                        continue;
                    offset = id + 1;
                    // Save before acting so an unclean shutdown cannot replay a restart.
                    storage.SaveState(new PollState(profile, offset.Value, DateTimeOffset.UtcNow));
                    var message = update.Get("message");
                    if (!IsOwnerMessage(message, settings.Owner, DateTimeOffset.UtcNow))
                        continue;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(TimeSpan.FromMinutes(40));
                    var effective = settings.Mode == ApiMode.Managed ? settings with { ApiFiles = localApi.MediaPath } : settings;
                    try { await Dispatch(api, effective, message, id, profile, deadline.Token); }
                    catch (UserError error) { await api.Send(settings.Owner, error.Message, stop); }
                    catch (Exception error) when (!stop.IsCancellationRequested)
                    {
                        storage.Log("Polecenie nie powiodło się. " + Explain(error));
                        await api.Send(settings.Owner, Explain(error), stop);
                    }
                }
                if (!settingsChanged && receipts.IsReady && settings == storage.LoadSettings())
                    await SendReceipts(api, settings.Owner, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                Publish(Explain(error));
                failures = Math.Min(5, failures + 1);
                var seconds = error is TelegramError { RetrySeconds: > 0 } telegram
                    ? telegram.RetrySeconds : 1 << failures;
                await Task.Delay(TimeSpan.FromSeconds(seconds), stop);
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    public static bool IsOwnerMessage(JsonElement message, long owner, DateTimeOffset now)
    {
        var chat = message.Get("chat");
        var sender = message.Get("from");
        return owner > 0 && chat.String("type") == "private" && chat.Number("id") == owner &&
            sender.Number("id") == owner && sender.Get("is_bot").ValueKind == JsonValueKind.False &&
            message.Get("sender_chat").ValueKind == JsonValueKind.Undefined &&
            message.Number("date") is long date && date >= now.AddMinutes(-10).ToUnixTimeSeconds() &&
            date <= now.AddMinutes(2).ToUnixTimeSeconds();
    }

    private async Task Dispatch(TelegramApi api, Settings settings, JsonElement message, long update, string profile,
        CancellationToken stop)
    {
        async Task Reply(string text) => await api.Send(settings.Owner, text, stop);
        string text = message.Get("forward_origin").ValueKind == JsonValueKind.Undefined
            ? message.String("text")?.Trim() ?? "" : "";
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string command = parts.ElementAtOrDefault(0)?.Split('@')[0].ToLowerInvariant() ?? "";
        string argument = parts.ElementAtOrDefault(1) ?? "";
        long receiveLimit = Math.Min(settings.TransferLimitMb, settings.LocalApi ? 2000 : 20) * 1_000_000L;
        long uploadLimit = Math.Min(settings.TransferLimitMb, settings.LocalApi ? 2000 : 50) * 1_000_000L;

        switch (command)
        {
            case "/start" or "/pomoc":
                var help = new StringBuilder("Kierownik\n/status – system, RAM i czas pracy\n/dyski – wolne miejsce\n" +
                    "/diagnoza – NVDA, dostępność Remote i błędy Windows");
                if (settings.AllowRestart)
                    help.Append("\n/restart – restart Windows po odpowiedzi „tak”");
                if (settings.AllowNvda)
                    help.Append("\n/nvda – uruchom ponownie NVDA");
                if (settings.Inbox.Length > 0)
                    help.Append($"\n/pliki – lista plików\n/pobierz nazwa – wyślij plik z serwera\n" +
                        $"Wyślij dokument, zdjęcie, film albo nagranie, a zapiszę je w ustawionym folderze. " +
                        $"Limity: odbiór {receiveLimit / 1_000_000} MB, wysyłka {uploadLimit / 1_000_000} MB.");
                await Reply(help.ToString());
                return;
            case "/status":
                await Reply(SystemActions.Status(settings, lastBoot()));
                return;
            case "/dyski":
                await Reply(SystemActions.Disks());
                return;
            case "/diagnoza":
                await Reply(await Diagnostics.Report(settings, stop));
                return;
            case "/restart":
                if (!settings.AllowRestart)
                    throw new UserError("Restart Windows jest wyłączony w ustawieniach.");
                pendingRestart = null;
                long sentAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var prompt = await api.Send(settings.Owner,
                    "Zrestartować Windows? Odpowiedz „tak” w ciągu 90 sekund albo „nie”, żeby anulować. " +
                    "Windows może zaczekać na zapisanie otwartych dokumentów.", stop);
                pendingRestart = (prompt.Number("date") ?? sentAt, Stopwatch.GetTimestamp());
                return;
            case "tak" or "nie" when argument.Length == 0 && text.Equals(command, StringComparison.OrdinalIgnoreCase)
                && pendingRestart is { } pending && message.Number("date") >= pending.SentAt:
                pendingRestart = null;
                if (!settings.AllowRestart || Stopwatch.GetElapsedTime(pending.Timestamp) > TimeSpan.FromSeconds(90))
                    throw new UserError("Potwierdzenie wygasło. Wpisz ponownie /restart.");
                if (command == "nie")
                {
                    await Reply("Restart Windows anulowany.");
                    return;
                }
                await SendReceipts(api, settings.Owner, stop);
                await Reply("Zlecam Windows restart. Dam znać, gdy Windows i Kierownik wrócą.");
                await RequestRestart(profile, stop);
                return;
            case "/nvda":
                if (!settings.AllowNvda)
                    throw new UserError("Restart NVDA jest wyłączony w ustawieniach.");
                await Reply(await restartNvda(settings, stop));
                storage.Log("Właściciel wywołał restart NVDA.");
                return;
            case "/pliki":
                RequireInbox(settings);
                int page = 1;
                if (argument.Length > 0 && (!int.TryParse(argument, out page) || page is < 1 or > 10000))
                    throw new UserError("Wpisz /pliki lub /pliki z numerem strony.");
                await Reply(Transfers.List(settings.Inbox, page));
                return;
            case "/pobierz":
                RequireInbox(settings);
                if (!FileNames.IsSafe(argument))
                    throw new UserError("Wpisz /pobierz i samą nazwę pliku z /pliki.");
                await api.Upload(settings.Owner, settings.Inbox, argument, uploadLimit, stop);
                return;
        }

        if (GetMedia(message) is { } media)
        {
            string name = FileNames.FromTelegram(media.Name, update, media.Extension);
            try
            {
                RequireInbox(settings);
                if (media.Size > receiveLimit)
                    throw new UserError($"Plik przekracza limit pobierania {receiveLimit / 1_000_000} MB.");
                string saved = await api.Receive(media.Id, name, settings, receiveLimit, stop);
                receipts.Add(saved);
            }
            catch (Exception error) when (!stop.IsCancellationRequested || error is OperationCanceledException)
            {
                receipts.Add(name, Explain(error));
            }
        }
        else if (command.StartsWith('/'))
            await Reply("Użyj /start, aby wyświetlić komendy.");
    }

    private async Task RequestRestart(string profile, CancellationToken stop)
    {
        storage.SaveRestartNotice(new RestartNotice(profile, lastBoot(), DateTimeOffset.UtcNow));
        try
        {
            storage.Log("Właściciel potwierdził restart Windows.");
            if (await restartWindows(stop))
                return;
        }
        catch (Exception) when (!stop.IsCancellationRequested)
        {
            storage.ClearRestartNotice();
            throw;
        }
        storage.ClearRestartNotice();
        throw new UserError("Windows odrzucił polecenie restartu. Szczegóły są w dzienniku Kierownika.");
    }

    private async Task NotifyRestart(TelegramApi api, long owner, string profile, CancellationToken stop)
    {
        var notice = storage.LoadRestartNotice();
        if (notice is null || notice.Profile != profile)
            return;
        var boot = lastBoot();
        if (boot is null || boot == notice.PreviousBoot ||
            (notice.PreviousBoot is null && boot.Time <= notice.RequestedAt))
            return;
        await api.Send(owner, $"{Environment.MachineName}: Windows uruchomił się ponownie. Kierownik jest online.", stop);
        storage.ClearRestartNotice();
    }

    private async Task SendReceipts(TelegramApi api, long owner, CancellationToken stop)
    {
        if (!receipts.HasItems)
            return;
        await api.Send(owner, receipts.Message(), stop);
        receipts.Clear();
    }

    private static void RequireInbox(Settings settings)
    {
        if (settings.Inbox.Length == 0)
            throw new UserError("Wybierz folder plików w ustawieniach Kierownika.");
    }

    private static Media? GetMedia(JsonElement message)
    {
        foreach (var (field, extension) in new[] { ("document", ".bin"), ("audio", ".mp3"),
                     ("voice", ".ogg"), ("video", ".mp4"), ("video_note", ".mp4"), ("animation", ".mp4") })
        {
            var file = message.Get(field);
            if (file.String("file_id") is string id)
                return new(id, file.String("file_name"), extension, file.Number("file_size"));
        }
        var photos = message.Get("photo");
        if (photos.ValueKind == JsonValueKind.Array && photos.GetArrayLength() > 0)
        {
            var photo = photos[photos.GetArrayLength() - 1];
            if (photo.String("file_id") is string photoId)
                return new(photoId, null, ".jpg", photo.Number("file_size"));
        }
        return null;
    }

    private sealed record Media(string Id, string? Name, string Extension, long? Size);

    private void Publish(string status)
    {
        if (currentStatus == status && Stopwatch.GetElapsedTime(statusWritten) < TimeSpan.FromSeconds(50))
            return;
        storage.SaveStatus(status);
        if (currentStatus != status)
            storage.Log(status);
        statusWritten = Stopwatch.GetTimestamp();
        currentStatus = status;
    }

    public static string Explain(Exception error) => error switch
    {
        TelegramError telegram => telegram.SafeMessage,
        UserError user => user.Message,
        OperationCanceledException => "Operacja przekroczyła limit czasu.",
        HttpRequestException => "Brak połączenia z Bot API. Sprawdź adres, certyfikat lub sieć.",
        UnauthorizedAccessException => "Windows odmówił dostępu do pliku lub folderu.",
        IOException => "Operacja na pliku lub folderze nie powiodła się. Sprawdź dostęp i miejsce.",
        _ => $"Operacja nie powiodła się ({error.GetType().Name})."
    };
}
