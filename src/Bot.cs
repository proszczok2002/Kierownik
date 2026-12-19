using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kierownik;

internal sealed class Bot(AppStorage storage, Func<Settings, CancellationToken, Task<string>> restartNvda,
    Action<PowerRequest> requestPower, Func<BootStamp?>? readLastBoot = null,
    DiskMonitoring? diskMonitoring = null, TimeProvider? timeProvider = null)
{
    private static readonly TimeSpan ConfirmationWindow = TimeSpan.FromSeconds(90);
    private readonly Func<BootStamp?> lastBoot = readLastBoot ?? SystemActions.LastBoot;
    private readonly DiskMonitoring monitor = diskMonitoring ?? new DiskMonitoring(storage);
    private readonly UploadReceipts receipts = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private PendingPower? pendingPower;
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
                    pendingPower = null;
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
                string settingsProfile = $"{profile}:{settings.AllowNvda}:{settings.AllowRestart}:{settings.AllowShutdown}:{settings.Inbox.Length > 0}";
                if (commandProfile != settingsProfile)
                {
                    pendingPower = null;
                    try
                    {
                        await api.SetCommands(settings, stop);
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
                        pendingPower = null;
                        commandProfile = null;
                        settingsChanged = true;
                        break;
                    }
                    if (update.Number("update_id") is not long id || id < 0 || id == long.MaxValue ||
                        (offset is long previous && id < previous))
                        continue;
                    offset = id + 1;
                    // Save before acting so an unclean shutdown cannot replay a power command.
                    storage.SaveState(new PollState(profile, offset.Value, DateTimeOffset.UtcNow));
                    var message = update.Get("message");
                    if (!IsOwnerMessage(message, settings.Owner, DateTimeOffset.UtcNow))
                        continue;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(TimeSpan.FromMinutes(40));
                    string? managedMediaPath = settings.Mode == ApiMode.Managed ? localApi.MediaPath : null;
                    try { await Dispatch(api, settings, message, id, profile, managedMediaPath, deadline.Token); }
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
        string? managedMediaPath, CancellationToken stop)
    {
        async Task Reply(string text) => await api.Send(settings.Owner, text, stop);
        string text = message.Get("forward_origin").ValueKind == JsonValueKind.Undefined
            ? message.String("text")?.Trim() ?? "" : "";
        var parts = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
                    help.Append("\n/restart – restart Windows\n/restartpo 300 – restart po 300 sekundach");
                if (settings.AllowShutdown)
                    help.Append("\n/wylacz – wyłączenie komputera\n/wylaczpo 300 – wyłączenie po 300 sekundach");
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
            case "/restart" or "/restartpo" or "/wylacz" or "/wylaczpo":
                var request = ReadPowerRequest(command, argument, settings);
                if (pendingPower is { } waiting && clock.GetElapsedTime(waiting.Timestamp) < ConfirmationWindow)
                    throw new UserError("Czekam na odpowiedź na poprzednie polecenie zasilania. Napisz „nie”, aby je anulować.");
                pendingPower = null;
                long sentAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var prompt = await api.Send(settings.Owner,
                    $"{request.Question}? Odpowiedz „tak” w ciągu 90 sekund albo „nie”, żeby anulować. " +
                    "Windows może zaczekać na zapisanie otwartych dokumentów.", stop);
                pendingPower = new(request, prompt.Number("date") ?? sentAt, clock.GetTimestamp());
                return;
            case "tak" or "nie" when argument.Length == 0 && text.Equals(command, StringComparison.OrdinalIgnoreCase)
                && pendingPower is { } pending && message.Number("date") >= pending.SentAt:
                pendingPower = null;
                if (clock.GetElapsedTime(pending.Timestamp) >= ConfirmationWindow)
                    throw new UserError("Potwierdzenie wygasło. Wyślij polecenie ponownie.");
                if (command == "nie")
                {
                    await Reply(pending.Request.Restart ? "Restart Windows anulowany." : "Wyłączenie komputera anulowane.");
                    return;
                }
                await SendReceipts(api, settings.Owner, stop);
                if (pending.Request.DelaySeconds == 0)
                    await Reply(pending.Request.Restart
                        ? "Zlecam Windows restart. Dam znać, gdy Windows i Kierownik wrócą."
                        : "Zlecam Windows wyłączenie komputera.");
                SubmitPowerRequest(pending.Request, settings, profile, stop);
                if (pending.Request.DelaySeconds > 0)
                    await Reply(pending.Request.Restart
                        ? $"Windows przyjął restart za {pending.Request.DelaySeconds} s. Dam znać, gdy Windows i Kierownik wrócą."
                        : $"Windows przyjął wyłączenie komputera za {pending.Request.DelaySeconds} s.");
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
                var transferSettings = managedMediaPath is null ? settings : settings with { ApiFiles = managedMediaPath };
                string saved = await api.Receive(media.Id, name, transferSettings, receiveLimit, stop);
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

    private static PowerRequest ReadPowerRequest(string command, string argument, Settings settings)
    {
        bool restart = command is "/restart" or "/restartpo";
        if (restart ? !settings.AllowRestart : !settings.AllowShutdown)
            throw new UserError(restart ? "Restart Windows jest wyłączony w ustawieniach." :
                "Wyłączenie komputera jest wyłączone w ustawieniach.");

        if (command is "/restartpo" or "/wylaczpo")
        {
            if (!uint.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out uint seconds) ||
                seconds is 0 or > PowerRequest.MaximumDelaySeconds)
                throw new UserError($"Wpisz {command} i liczbę sekund od 1 do {PowerRequest.MaximumDelaySeconds}, np. {command} 300.");
            return new(restart, seconds);
        }

        if (argument.Length > 0)
            throw new UserError($"Wpisz {command} bez argumentów albo {command}po z liczbą sekund.");
        return new(restart, 0);
    }

    private void SubmitPowerRequest(PowerRequest request, Settings settings, string profile, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var previousNotice = storage.LoadRestartNotice();
        string action = request.Restart ? "restartu" : "wyłączenia komputera";
        storage.Log($"Właściciel potwierdził polecenie {action} (opóźnienie: {request.DelaySeconds} s).");
        if (request.Restart)
        {
            var boot = lastBoot();
            var requestedAt = DateTimeOffset.UtcNow;
            storage.SaveRestartNotice(new(profile, boot, requestedAt, request.DelaySeconds));
        }
        else if (previousNotice is not null)
            storage.ClearRestartNotice();

        try
        {
            if (settings != storage.LoadSettings())
                throw new UserError("Ustawienia zmieniły się podczas potwierdzania. Wyślij polecenie ponownie.");
            stop.ThrowIfCancellationRequested();
            requestPower(request);
        }
        catch (Exception error)
        {
            if (previousNotice is null)
                storage.ClearRestartNotice();
            else
                storage.SaveRestartNotice(previousNotice);
            if (error is Win32Exception windowsError)
            {
                storage.Log($"Windows odrzucił polecenie {action} (kod {windowsError.NativeErrorCode}).");
                throw new UserError(windowsError.NativeErrorCode == 1115
                    ? "Windows ma już rozpoczętą operację wyłączenia lub restartu."
                    : $"Windows odrzucił polecenie {action}. Szczegóły są w dzienniku Kierownika.");
            }
            throw;
        }
    }

    private async Task NotifyRestart(TelegramApi api, long owner, string profile, CancellationToken stop)
    {
        var notice = storage.LoadRestartNotice();
        if (notice is null || notice.Profile != profile)
            return;
        var boot = lastBoot();
        if (boot is null || boot == notice.PreviousBoot || boot.Time <= notice.RequestedAt)
            return;
        if (boot.Time < notice.RequestedAt.AddSeconds(notice.DelaySeconds))
        {
            storage.ClearRestartNotice();
            return;
        }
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
    private sealed record PendingPower(PowerRequest Request, long SentAt, long Timestamp);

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
