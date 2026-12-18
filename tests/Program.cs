using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Kierownik;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

const long Owner = 123456789987;
const string Token = "123456789:TEST_TOKEN_FIKCYJNY_123456789";
string root = Path.GetFullPath(args[0]);
string inbox = Path.Combine(root, "inbox");
string apiRoot = Path.Combine(root, "api");
Directory.CreateDirectory(inbox);
Directory.CreateDirectory(apiRoot);
var storage = new AppStorage(root);
Directory.CreateDirectory(storage.PrivateDir);
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(110));
var builder = WebApplication.CreateSlimBuilder([]);
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
ConcurrentQueue<(long Id, object Value)> updates = new();
ConcurrentQueue<string> replies = new();
ConcurrentQueue<PowerRequest> powerRequests = new();
int nvda = 0;
int uploads = 0;
int polls = 0;
int updateBatchLimit = 20;
int failedReturnNotices = 0;
int returnNoticeAttempts = 0;
bool failNextReturnNotice = false;
int powerError = 0;
bool disableShutdownOnAcknowledgment = false;
long nextId = 0;
string[] menu = [];
bool redirectTarget = false;

app.MapPost($"/bot{Token}/{{method}}", async (string method, HttpContext context) =>
{
    if (method == "sendDocument")
    {
        var form = await context.Request.ReadFormAsync();
        Equal(Owner.ToString(), form["chat_id"].ToString(), "adresat wysyłki");
        var file = form.Files.GetFile("document")!;
        Equal("zażółć.txt", file.FileName, "nazwa dokumentu");
        using var reader = new StreamReader(file.OpenReadStream());
        Equal("dokument testowy", await reader.ReadToEndAsync(), "dane wysyłki");
        Interlocked.Increment(ref uploads);
        return Results.Json(new { ok = true, result = true });
    }

    using var body = await JsonDocument.ParseAsync(context.Request.Body);
    var data = body.RootElement;
    switch (method)
    {
        case "getMe":
            return Results.Json(new { ok = true, result = new { username = "kierownik_fixture" } });
        case "setMyCommands":
            Equal(Owner, data.GetProperty("scope").GetProperty("chat_id").GetInt64(), "prywatny zakres menu");
            Volatile.Write(ref menu, data.GetProperty("commands").EnumerateArray().Select(x => x.String("command")!).ToArray());
            return Results.Json(new { ok = true, result = true });
        case "getUpdates":
            Interlocked.Increment(ref polls);
            long offset = data.Number("offset") ?? 0;
            var items = updates.Where(update => update.Id >= offset).Take(Volatile.Read(ref updateBatchLimit))
                .Select(update => update.Value).ToArray();
            if (items.Length == 0)
                await Task.Delay(150, context.RequestAborted);
            return Results.Json(new { ok = true, result = items });
        case "sendMessage":
            Equal(Owner, data.GetProperty("chat_id").GetInt64(), "adresat odpowiedzi");
            string reply = data.String("text")!;
            if (reply == "Zlecam Windows wyłączenie komputera." && Volatile.Read(ref disableShutdownOnAcknowledgment))
                storage.SaveSettings(storage.LoadSettings() with { AllowShutdown = false });
            if (reply.Contains("Kierownik jest online."))
            {
                Interlocked.Increment(ref returnNoticeAttempts);
                if (Volatile.Read(ref failNextReturnNotice))
                {
                    Volatile.Write(ref failNextReturnNotice, false);
                    Interlocked.Increment(ref failedReturnNotices);
                    return Results.Json(new { ok = false, error_code = 500 }, statusCode: 500);
                }
            }
            replies.Enqueue(reply);
            return Results.Json(new { ok = true, result = true });
        case "getFile":
            string path = data.String("file_id") switch
            {
                "local" => Path.Combine(apiRoot, "zdjecie.jpg"),
                "outside" => Path.Combine(root, "outside.txt"),
                "large" => "documents/large.bin",
                "redirect" => "documents/redirect.bin",
                _ => "documents/file_1.txt"
            };
            return Results.Json(new { ok = true, result = new { file_path = path } });
        default:
            return Results.NotFound();
    }
});
app.MapGet($"/file/bot{Token}/documents/file_1.txt", () => Results.Text("dokument testowy"));
app.MapGet($"/file/bot{Token}/documents/large.bin", async (HttpContext http) =>
{
    var chunk = new byte[250_000];
    for (int i = 0; i < 5; i++)
    {
        await http.Response.Body.WriteAsync(chunk);
        await http.Response.Body.FlushAsync();
    }
});
app.MapGet($"/file/bot{Token}/documents/redirect.bin", () => Results.Redirect("/forward-target"));
app.MapGet("/forward-target", () => { redirectTarget = true; return Results.Ok(); });
await app.StartAsync(stop.Token);
string url = app.Urls.Single();
await File.WriteAllTextAsync(Path.Combine(apiRoot, "zdjecie.jpg"), "lokalna ścieżka", stop.Token);
await File.WriteAllTextAsync(Path.Combine(root, "outside.txt"), "poza folderem", stop.Token);
var config = new Settings
{
    Enabled = true, Owner = Owner, ProtectedToken = Settings.ProtectToken(Token), Mode = ApiMode.Existing,
    LocalAddress = url, AllowRestart = true, AllowShutdown = true, AllowNvda = true,
    Inbox = inbox, ApiFiles = apiRoot, TransferLimitMb = 1,
    NvdaRemoteAddress = new Uri(url).Authority, DiskAlertVolumes = "X:"
};
storage.SaveSettings(config);
Check(config == storage.LoadSettings(), "odczyt ustawień");
CheckStateReplacement();
Check(Token == storage.LoadSettings().ReadToken(), "DPAPI");
Check(!File.ReadAllText(Path.Combine(storage.PrivateDir, "ustawienia.json")).Contains(Token), "brak jawnego tokenu");
string customNvda = Path.Combine(root, "NVDA profil testowy");
Directory.CreateDirectory(customNvda);
Throws<UserError>(() => SystemActions.ValidateNvdaConfig(customNvda), "odrzuca nowy, pusty folder profilu");
const string nvdaSettings = "[general]\r\nsaveConfigurationOnExit = True\r\n";
File.WriteAllText(Path.Combine(customNvda, "nvda.ini"), nvdaSettings);
Equal(customNvda, SystemActions.ValidateNvdaConfig(customNvda), "obsługa własnego folderu konfiguracji NVDA");
Equal(nvdaSettings, File.ReadAllText(Path.Combine(customNvda, "nvda.ini")), "ustawienia NVDA bez zmian");
Equal(1, SystemActions.RequestNvdaExit(0), "polecenie zamknięcia wymaga właściwego PID");

Check(!FileNames.IsSafe("..\\outside.txt") && !FileNames.IsSafe("nul.txt") && !FileNames.IsSafe("a.txt:secret"),
    "blokada ścieżek, nazw urządzeń i strumieni NTFS");
Check(!FileNames.IsSafe("a\u202Eb.txt"), "blokada znaków zmieniających kierunek tekstu");
Check(Settings.ValidateEndpoint(url).IsLoopback, "loopback HTTP");
Throws<UserError>(() => Settings.ValidateEndpoint("http://192.0.2.1:8087"), "wymagany HTTPS poza loopback");
Throws<UserError>(() => Settings.ValidateEndpoint("https://name:password@example.com"), "odrzucanie danych w adresie");
Equal(6837, RemoteTarget.Parse("serwer.example")!.Port, "domyślny port NVDA Remote");
Equal("[::1]:6850", RemoteTarget.Parse("[::1]:6850")!.ToString(), "adres IPv6 z portem NVDA Remote");
Equal("[::1]:6837", RemoteTarget.Parse("::1")!.ToString(), "adres IPv6 bez portu NVDA Remote");
Throws<UserError>(() => RemoteTarget.Parse("https://localhost"), "ustawienia Remote odrzucają adres URL");
Throws<UserError>(() => RemoteTarget.Parse("localhost:0"), "ustawienia Remote odrzucają nieprawidłowy port");
Check((await Diagnostics.Report(new Settings(), stop.Token)).Contains("wpisz adres serwera"),
    "diagnoza z pustym adresem pomija próbę Remote");
await CheckDiskAlerts();
using (var api = new TelegramApi(config.Endpoint, Token, Environment.ProcessId))
    Equal("kierownik_fixture", (await api.GetMe(stop.Token)).String("username"), "weryfikacja właściciela TCP");
using (var api = new TelegramApi(config.Endpoint, Token, -1))
    await ThrowsAsync<HttpRequestException>(() => api.GetMe(stop.Token), "obcy właściciel TCP odrzucony");
using (var probe = new TcpListener(IPAddress.Loopback, 0))
{
    probe.Start();
    int port = ((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    using var bundled = new LocalBotServer(Path.Combine(root, "bundled"));
    var bundledSettings = config with
    {
        Mode = ApiMode.Managed, LocalPort = port, ApiId = 123456,
        ProtectedApiHash = Settings.ProtectToken("00000000000000000000000000000000")
    };
    await bundled.EnsureRunning(bundledSettings, stop.Token);
    int pid = bundled.ProcessId ?? throw new InvalidOperationException("Brak procesu lokalnego Bot API");
    using (var connection = await LocalBotServer.Connect(port, pid, stop.Token))
        Check(connection.CanRead, "proces dołączonego Bot API nasłuchuje i przyjmuje połączenie");
    bundled.Stop();
    Check(bundled.ProcessId is null && IPGlobalPropertiesHasNoListener(port), "zatrzymanie zwalnia lokalny port");
    string unavailable = await Diagnostics.Report(config with { NvdaRemoteAddress = $"127.0.0.1:{port}" }, stop.Token);
    Check(unavailable.Contains("nie udało się połączyć z portem TCP") ||
        unavailable.Contains("port TCP nie odpowiedział"), "diagnoza rozpoznaje zamknięty port");
}

Check(SystemActions.LastBoot() is { RecordId: > 0 }, "odczyt zdarzenia rozruchu z rzeczywistego dziennika Windows");
CheckShutdownPrivilege();
BootStamp currentBoot = new(111, DateTimeOffset.UtcNow.AddHours(-2));
var confirmationClock = new TestClock();
Bot CreateBot() => new(storage, (_, _) =>
{
    Interlocked.Increment(ref nvda);
    return Task.FromResult("NVDA w testowej sesji.");
}, request =>
{
    if (request.Restart)
    {
        var notice = storage.LoadRestartNotice();
        Check(notice is not null && notice.PreviousBoot == Volatile.Read(ref currentBoot) && notice.DelaySeconds == request.DelaySeconds,
            "oczekiwanie na nowy rozruch i opóźnienie zapisano przed zleceniem restartu");
    }
    int error = Volatile.Read(ref powerError);
    if (error != 0)
        throw new Win32Exception(error);
    powerRequests.Enqueue(request);
}, () => Volatile.Read(ref currentBoot),
    new DiskMonitoring(storage, () => [new DiskSpace("X:", 5L << 30, 30L << 30)]), confirmationClock);
var workerStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
Task worker = CreateBot().Run(workerStop.Token);
try
{
    Enqueue("/nvda", owner: Owner - 1);
    Enqueue("/nvda", chat: Owner - 1);
    Enqueue("/nvda", type: "group");
    Enqueue("/nvda", old: true);
    Enqueue("/nvda", bot: true);
    Enqueue("/nvda", forwarded: true);
    Enqueue("/status");
    Enqueue("/dyski");
    Enqueue("/diagnoza serwer-z-polecenia.example");
    Enqueue("/nvda");
    await Until(() => replies.Any(x => x.Contains("NVDA w testowej sesji")));
    Equal(1, nvda, "tylko prywatny czat właściciela uruchamia NVDA");
    Check(new[] { "restart", "restartpo", "wylacz", "wylaczpo" }.All(Volatile.Read(ref menu).Contains),
        "prawidłowe komendy zasilania w prywatnym menu");
    Check(replies.Any(x => x.Contains("Czas pracy:") && x.Contains("Ostatni start Windows:")) &&
        replies.Any(x => x.Contains("GiB wolne")), "odczyt systemu, rozruchu i dysków");
    var report = replies.Single(x => x.StartsWith("Diagnoza komputera"));
    Check(report.Contains("Proces NVDA:") && report.Contains($"{config.NvdaRemoteAddress}: port TCP odpowiada.") &&
        report.Contains("24 godzin") && !report.Contains("Odczyt dziennika systemowego niedostępny.") &&
        !report.Contains("serwer-z-polecenia"),
        "komenda diagnozy sprawdza procesy, wyłącznie zapisany serwer Remote i dziennik Windows");
    Check(replies.Any(x => x.StartsWith("X: ma mało miejsca.")), "automatyczny alert dyskowy trafia na czat właściciela");

    Enqueue("tak");
    Enqueue("/restart");
    await Until(() => replies.Any(x => x.Contains("Odpowiedz „tak”")));
    Enqueue("tak", owner: Owner - 1);
    Enqueue("tak", forwarded: true);
    Enqueue("tak dobrze");
    Enqueue("/potwierdz 123456");
    Enqueue("nie");
    Enqueue("tak");
    await Until(() => replies.Contains("Restart Windows anulowany.") && storage.LoadState()?.NextUpdate == nextId + 1);
    Check(powerRequests.IsEmpty, "obca wiadomość, przekazany tekst i potwierdzenie po anulowaniu nie restartują Windows");
    Enqueue("/restart");
    await Until(() => replies.Count(x => x.Contains("Odpowiedz „tak”")) == 2);
    Enqueue(" TAK ");
    Enqueue("tak");
    await Until(() => !powerRequests.IsEmpty && storage.LoadState()?.NextUpdate == nextId + 1);
    Check(powerRequests.ToArray().SequenceEqual([new PowerRequest(true, 0)]), "właściciel może raz potwierdzić restart zwykłym tak");
    Check(storage.LoadRestartNotice() is not null, "powiadomienie czeka na ponowny rozruch");

    await RestartWorker();
    Equal(0, returnNoticeAttempts, "sam restart usługi nie potwierdza rozruchu Windows");
    Equal(1, replies.Count(x => x.StartsWith("X: ma mało miejsca.")), "usługa pamięta wysłany alert dyskowy");
    Volatile.Write(ref currentBoot, new BootStamp(222, DateTimeOffset.UtcNow));
    Volatile.Write(ref failNextReturnNotice, true);
    await RestartWorker();
    await Until(() => storage.LoadRestartNotice() is null);
    Equal(1, failedReturnNotices, "symulowane opóźnienie powrotu Telegrama");
    Equal(2, returnNoticeAttempts, "ponowiono wysyłkę po błędzie");
    Equal(1, replies.Count(x => x.Contains("Kierownik jest online.")), "jeden komunikat po nowym rozruchu");
    await RestartWorker();
    Equal(2, returnNoticeAttempts, "kolejny start usługi nie powiela wysłanego komunikatu");

    Volatile.Write(ref powerError, 5);
    Enqueue("/restart");
    await Until(() => replies.Count(x => x.Contains("Odpowiedz „tak”")) == 3);
    Enqueue("tak");
    await Until(() => replies.Any(x => x.Contains("Windows odrzucił polecenie restartu")));
    Check(storage.LoadRestartNotice() is null, "odrzucony restart nie zostawia oczekującej wiadomości");
    Volatile.Write(ref powerError, 0);

    Enqueue("/pomoc");
    Enqueue("/restart 300");
    Enqueue("/wylaczpo");
    Enqueue("/wylaczpo 0");
    Enqueue("/wylaczpo -3");
    Enqueue("/restartpo 315360001");
    Enqueue("/restartpo 4294967296");
    Enqueue("tak");
    await Until(() => storage.LoadState()?.NextUpdate == nextId + 1);
    Check(replies.Any(x => x.Contains("/wylaczpo 300 –") && x.Contains("/restartpo 300 –")), "pomoc podaje jednostkę i przykłady");
    Check(replies.Count(x => x.Contains("liczbę sekund od 1 do")) == 5 &&
        replies.Any(x => x.Contains("/restart bez argumentów")) && powerRequests.Count == 1,
        "odrzucanie braku czasu, zera, wartości ujemnych, przepełnień i argumentu natychmiastowego restartu");

    Enqueue("/wylaczpo 300");
    await Until(() => replies.Any(x => x.StartsWith("Wyłączyć komputer za 300 s?")));
    Enqueue("/restartpo 600");
    Enqueue("tak", owner: Owner - 1);
    Enqueue("tak", forwarded: true);
    Enqueue("tak");
    await Until(() => replies.Contains("Windows przyjął wyłączenie komputera za 300 s."));
    Check(replies.Any(x => x.StartsWith("Czekam na odpowiedź na poprzednie")) &&
        powerRequests.ToArray().SequenceEqual([new PowerRequest(true, 0), new(false, 300)]),
        "druga komenda nie podmienia potwierdzenia wyłączenia z opóźnieniem");
    Check(storage.LoadRestartNotice() is null, "wyłączenie nie zapisuje powiadomienia po restarcie");

    Enqueue("/restartpo\t600");
    await Until(() => replies.Any(x => x.StartsWith("Zrestartować Windows za 600 s?")));
    Enqueue("tak");
    await Until(() => replies.Any(x => x.StartsWith("Windows przyjął restart za 600 s.")));
    Equal(new PowerRequest(true, 600), powerRequests.Last(), "opóźnienie restartu przekazano w sekundach");
    var scheduledNotice = storage.LoadRestartNotice()!;

    Volatile.Write(ref powerError, 1115);
    Enqueue("/restartpo 601");
    await Until(() => replies.Any(x => x.StartsWith("Zrestartować Windows za 601 s?")));
    Enqueue("tak");
    await Until(() => replies.Any(x => x.Contains("ma już rozpoczętą operację")));
    Equal(scheduledNotice, storage.LoadRestartNotice(), "odrzucenie drugiej operacji zachowuje powiadomienie o pierwszym restarcie");
    Volatile.Write(ref powerError, 0);

    Volatile.Write(ref currentBoot, new BootStamp(333, scheduledNotice.RequestedAt.AddSeconds(1)));
    await RestartWorker();
    Check(storage.LoadRestartNotice() is null && returnNoticeAttempts == 2,
        "rozruch przed zaplanowanym czasem nie potwierdza restartu po czasie");
    Enqueue("/restartpo 1");
    await Until(() => replies.Any(x => x.StartsWith("Zrestartować Windows za 1 s?")));
    Enqueue("tak");
    await Until(() => replies.Any(x => x.StartsWith("Windows przyjął restart za 1 s.")));
    scheduledNotice = storage.LoadRestartNotice()!;
    Volatile.Write(ref currentBoot, new BootStamp(444, scheduledNotice.RequestedAt.AddSeconds(2)));
    await RestartWorker();
    Check(storage.LoadRestartNotice() is null && returnNoticeAttempts == 3,
        "rozruch po odliczeniu wysyła powiadomienie o powrocie");

    Enqueue("/wylaczpo 315360000");
    await Until(() => replies.Any(x => x.StartsWith("Wyłączyć komputer za 315360000 s?")));
    int confirmationPoll = Volatile.Read(ref polls);
    await Until(() => Volatile.Read(ref polls) > confirmationPoll);
    confirmationClock.Advance(TimeSpan.FromSeconds(90));
    Enqueue("tak");
    await Until(() => replies.Any(x => x.StartsWith("Potwierdzenie wygasło.")));
    Equal(4, powerRequests.Count, "po 90 sekundach potwierdzenie wygasa");

    Volatile.Write(ref disableShutdownOnAcknowledgment, true);
    Enqueue("/wylacz");
    await Until(() => replies.Count(x => x.StartsWith("Wyłączyć komputer?")) == 1);
    Enqueue("tak");
    await Until(() => replies.Any(x => x.StartsWith("Ustawienia zmieniły się podczas potwierdzania.")));
    Equal(4, powerRequests.Count, "zapis ustawień podczas potwierdzenia blokuje wykonanie");
    Volatile.Write(ref disableShutdownOnAcknowledgment, false);
    await Until(() => !Volatile.Read(ref menu).Contains("wylaczpo"));
    Enqueue("/wylaczpo 300");
    await Until(() => replies.Any(x => x.StartsWith("Wyłączenie komputera jest wyłączone")));

    storage.SaveSettings(config);
    await Until(() => Volatile.Read(ref menu).Contains("wylaczpo"));
    Enqueue("/wylacz");
    await Until(() => replies.Count(x => x.StartsWith("Wyłączyć komputer?")) == 2);
    Enqueue("tak");
    await Until(() => powerRequests.Count == 5);
    Equal(new PowerRequest(false, 0), powerRequests.Last(), "wyłączenie bez opóźnienia");

    Volatile.Write(ref updateBatchLimit, 2);
    Enqueue(null, file: "normal", name: "zażółć.txt");
    Enqueue(null, file: "normal", name: "zażółć.txt");
    Enqueue(null, file: "local", name: "lokalny.jpg", forwarded: true);
    Enqueue(null, file: "outside", name: "outside.txt");
    Enqueue(null, file: "large", name: "large.bin");
    Enqueue(null, file: "redirect", name: "redirect.bin");
    Enqueue("/pliki");
    Enqueue("/pobierz zażółć.txt");
    Enqueue("/pobierz ..\\outside.txt");
    await Until(() => replies.Any(x => x.Contains("Wpisz /pobierz i samą nazwę")));
    await Until(() => replies.Any(x => x.StartsWith("Pliki zapisane:")));
    Equal(1, replies.Count(x => x.StartsWith("Pliki zapisane:") || x.StartsWith("Zapisano plik")),
        "kilka wąskich odczytów Telegrama daje jedną wiadomość o plikach");
    string receipt = replies.Single(x => x.StartsWith("Pliki zapisane:"));
    Check(receipt.Contains("Pliki zapisane: 3. Błędy: 3.") && receipt.Contains("Zapisano zażółć (1).txt") &&
        receipt.Contains("Błąd: large.bin"), "podsumowanie obejmuje zapisane pliki, kolizje i błędy");
    Equal(1, uploads, "multipart wysłany raz");
    Equal("dokument testowy", File.ReadAllText(Path.Combine(inbox, "zażółć.txt")), "dokument pobrany przez HTTP");
    Equal("dokument testowy", File.ReadAllText(Path.Combine(inbox, "zażółć (1).txt")), "kolizja nazw zachowuje oba pliki");
    Equal("lokalna ścieżka", File.ReadAllText(Path.Combine(inbox, "lokalny.jpg")), "pobranie ze ścieżki bezwzględnej");
    Check(!File.Exists(Path.Combine(inbox, "outside.txt")), "odrzucono ścieżkę poza katalogiem Bot API");
    Check(!File.Exists(Path.Combine(inbox, "large.bin")) && !Directory.EnumerateFiles(inbox, "*.part").Any(),
        "limit strumienia i usunięcie pliku tymczasowego");
    Check(!redirectTarget, "odrzucono przekierowanie pliku");
    Check(replies.Any(x => x.Contains("Pliki, strona 1") && x.Contains("zażółć.txt (16 B)")), "lista plików z rozmiarami");
    Equal(nextId + 1, storage.LoadState()!.NextUpdate, "trwały offset");
    Equal("Połączono z lokalnym Bot API.", storage.LoadStatus()!.Text, "status usługi");
    CheckSettingsWindow();
    Console.WriteLine("OK: zasilanie Windows, diagnostyka, alerty dyskowe, uprawnienia Telegrama i transfer plików.");
}
finally
{
    stop.Cancel();
    try { await worker; } catch (OperationCanceledException) { }
    workerStop.Dispose();
    await app.StopAsync();
}

async Task CheckDiskAlerts()
{
    const long GiB = 1L << 30;
    var alertStore = new AppStorage(Path.Combine(root, "dyski-test"));
    Directory.CreateDirectory(alertStore.PrivateDir);
    File.WriteAllText(Path.Combine(alertStore.PrivateDir, "ustawienia.json"), """{"Owner":123}""");
    var previousSettings = alertStore.LoadSettings();
    Check(previousSettings.DiskAlertVolumes.Length == 0 && previousSettings.NvdaRemoteAddress.Length == 0 &&
        previousSettings.DiskAlertMinimumGiB == 10 && !previousSettings.AllowShutdown,
        "ustawienia ze starszej wersji wczytują nowe wartości domyślne");

    var clock = new TestClock();
    IReadOnlyList<DiskSpace> samples = [new("C:", 9 * GiB, 100 * GiB), new("D:", 30 * GiB, 40 * GiB)];
    var monitor = new DiskMonitoring(alertStore, () => samples, clock);
    var monitored = previousSettings with { DiskAlertVolumes = "C:,D:" };
    var messages = new List<string>();
    bool fail = false;
    Task Deliver(string text, CancellationToken _)
    {
        if (fail)
            throw new HttpRequestException("test outage");
        messages.Add(text);
        return Task.CompletedTask;
    }

    await monitor.Check(monitored, "konto", Deliver, stop.Token);
    Check(messages.Count == 1 && messages[0].StartsWith("C: ma mało miejsca."), "pierwszy spadek wysyła jeden alert");
    samples = [new("C:", 11 * GiB, 100 * GiB), new("D:", 8 * GiB, 40 * GiB)];
    await monitor.Check(monitored, "konto", Deliver, stop.Token);
    Equal(1, messages.Count, "monitor zachowuje jednominutowy odstęp");
    samples = [new("D:", 12 * GiB, 40 * GiB)];
    clock.Advance();
    await monitor.Check(monitored, "konto", Deliver, stop.Token);
    Check(messages.Count == 1 && alertStore.LoadDiskAlerts()!.BelowThreshold.Contains("C:"),
        "niedostępny dysk zachowuje stan ostrzeżenia");
    samples = [new("C:", 10 * GiB, 100 * GiB), new("D:", 8 * GiB, 40 * GiB)];
    clock.Advance();
    fail = true;
    await ThrowsAsync<HttpRequestException>(() => monitor.Check(monitored, "konto", Deliver, stop.Token),
        "przerwana wysyłka nie potwierdza zmiany");
    Check(alertStore.LoadDiskAlerts()!.BelowThreshold.SequenceEqual(["C:"]), "nieudana wysyłka zachowuje poprzedni stan");
    fail = false;
    await monitor.Check(monitored, "konto", Deliver, stop.Token);
    Check(messages.Count == 2 && messages[1].Contains("C: ma znów") && messages[1].Contains("D: ma mało"),
        "odzyskanie miejsca i kolejny spadek trafiają do jednej wiadomości");
    var reopened = new DiskMonitoring(alertStore, () => samples, clock);
    await reopened.Check(monitored, "konto", Deliver, stop.Token);
    Equal(2, messages.Count, "nowy proces nie ponawia wysłanych alertów");
    var onlyC = monitored with { DiskAlertVolumes = "C:" };
    await reopened.Check(onlyC, "konto", Deliver, stop.Token);
    Check(messages.Count == 2 && alertStore.LoadDiskAlerts()!.BelowThreshold.Length == 0,
        "odznaczenie dysku czyści stan bez wiadomości o rzekomym odzyskaniu miejsca");
}

async Task RestartWorker()
{
    workerStop.Cancel();
    try { await worker; } catch (OperationCanceledException) { }
    workerStop.Dispose();
    int previousPolls = Volatile.Read(ref polls);
    workerStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
    worker = CreateBot().Run(workerStop.Token);
    await Until(() => Volatile.Read(ref polls) > previousPolls);
}

void CheckSettingsWindow()
{
    Exception? failure = null;
    var ui = new Thread(() =>
    {
        try
        {
            using var window = new SettingsWindow("TEST\\Użytkownik", storage);
            var widgets = Descendants(window).ToArray();
            var tabs = widgets.OfType<TabControl>().Single();
            Check(tabs.AccessibilityObject.Name == "Kategorie ustawień" && tabs.TabPages.Count == 5,
                "dostępna nazwa i pięć zakładek");
            var diagnostics = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Diagnostyka");
            var windows = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Windows");
            var shutdown = Descendants(windows).OfType<CheckBox>().Single(box => box.Text.Contains("wyłączenie"));
            Check(shutdown.Checked && shutdown.TabStop &&
                shutdown.AccessibilityObject.Name == "Zezwól na zdalne wyłączenie komputera",
                "dostępna nazwa, fokus klawiatury i zapisany stan zgody na wyłączenie");
            var volumes = Descendants(diagnostics).OfType<CheckedListBox>().Single();
            Check(volumes.AccessibilityObject.Name == "Monitorowane dyski" && volumes.CheckedItems.Contains("X:"),
                "lista monitorowanych dysków ma dostępną nazwę i pokazuje zapisany wybór");
            var modes = widgets.OfType<ComboBox>().Single();
            Check(modes.AccessibilityObject.Name == "Tryb połączenia Bot API" && modes.Items.Count == 3,
                "dostępna nazwa i trzy tryby Bot API");
            var tokens = widgets.OfType<TextBox>().Where(x => x.UseSystemPasswordChar).ToArray();
            Check(tokens.Length == 2 && tokens.All(x => x.AccessibilityObject.Name?.Length > 0),
                "maskowanie i nazwy pól z sekretami");
            Check(widgets.OfType<TextBox>().All(x => x.AccessibilityObject.Name?.Length > 0),
                "każde pole tekstowe ma dostępną nazwę");
        }
        catch (Exception error) { failure = error; }
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    if (!ui.Join(10000))
        throw new TimeoutException("Odczyt ustawień przez WinForms.");
    if (failure is not null)
        ExceptionDispatchInfo.Capture(failure).Throw();

    static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}

static bool IPGlobalPropertiesHasNoListener(int port) =>
    !System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
        .GetActiveTcpListeners().Any(x => x.Port == port);

void CheckStateReplacement()
{
    var isolated = new AppStorage(Path.Combine(root, "odbior-test"));
    Directory.CreateDirectory(isolated.PrivateDir);
    var before = new PollState("test", 10, DateTimeOffset.UtcNow);
    var after = before with { NextUpdate = 11 };
    isolated.SaveState(before);
    using (var reader = File.Open(Path.Combine(isolated.PrivateDir, "odbior.json"), FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete))
    {
        isolated.SaveState(after);
        Equal(before, JsonSerializer.Deserialize<PollState>(reader), "otwarty odczyt zachowuje poprzednią migawkę offsetu");
        Equal(after, isolated.LoadState(), "kolejny odczyt widzi atomowo zapisany nowy offset");
    }

    const int writes = 200;
    using var start = new Barrier(2);
    Parallel.Invoke(() =>
    {
        start.SignalAndWait(stop.Token);
        for (int i = 1; i <= writes; i++)
            isolated.SaveState(after with { NextUpdate = after.NextUpdate + i });
    }, () =>
    {
        start.SignalAndWait(stop.Token);
        for (int i = 0; i < writes * 10; i++)
        {
            var snapshot = isolated.LoadState();
            if (snapshot is null || snapshot.Profile != after.Profile || snapshot.SeenAt != after.SeenAt ||
                snapshot.NextUpdate < after.NextUpdate || snapshot.NextUpdate > after.NextUpdate + writes)
                throw new InvalidOperationException("Równoległy odczyt zwrócił nieprawidłowy offset.");
        }
    });
    Equal(after.NextUpdate + writes, isolated.LoadState()!.NextUpdate, "równoległy odczyt i zapis offsetu");
}

static void CheckShutdownPrivilege()
{
    using var original = WindowsIdentity.GetCurrent();
    try
    {
        WindowsPower.WithShutdownPrivilege(() =>
        {
            using var impersonated = WindowsIdentity.GetCurrent(ifImpersonating: true);
            Check(impersonated is not null && impersonated.User == original.User &&
                impersonated.ImpersonationLevel == TokenImpersonationLevel.Impersonation,
                "Win32 włącza uprawnienie do wyłączania wyłącznie w kopii tokenu używanej przez wątek");
        });
    }
    catch (Win32Exception error) when (error.NativeErrorCode == 1300)
    {
        Console.WriteLine("Konto testowe nie ma uprawnienia SeShutdownPrivilege.");
    }
    using var restored = WindowsIdentity.GetCurrent(ifImpersonating: true);
    Check(restored is null, "po próbie włączenia uprawnienia wątek wraca do tokenu procesu");
}

void Enqueue(string? command, long owner = Owner, long chat = Owner, string type = "private", bool old = false,
    bool bot = false, bool forwarded = false, string? file = null, string? name = null)
{
    var message = new Dictionary<string, object?>
    {
        ["date"] = DateTimeOffset.UtcNow.AddMinutes(old ? -20 : 0).ToUnixTimeSeconds(),
        ["chat"] = new { id = chat, type }, ["from"] = new { id = owner, is_bot = bot }
    };
    if (forwarded)
        message["forward_origin"] = new { type = "user" };
    if (command is not null)
        message["text"] = command;
    if (file is not null)
        message["document"] = new { file_id = file, file_name = name };
    long id = ++nextId;
    updates.Enqueue((id, new { update_id = id, message }));
}

async Task Until(Func<bool> ready)
{
    while (!ready())
        await Task.Delay(40, stop.Token);
}

static void Equal<T>(T expected, T actual, string name) =>
    Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{name} (oczekiwano {expected}, otrzymano {actual})");

static void Check(bool success, string name)
{
    if (!success)
        throw new InvalidOperationException(name);
    Console.WriteLine("OK " + name);
}

static void Throws<T>(Action action, string name) where T : Exception
{
    try { action(); }
    catch (T) { Check(true, name); return; }
    Check(false, name);
}

static async Task ThrowsAsync<T>(Func<Task> action, string name) where T : Exception
{
    try { await action(); }
    catch (T) { Check(true, name); return; }
    Check(false, name);
}

sealed class TestClock : TimeProvider
{
    private long timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref timestamp);
    public void Advance() => Advance(TimeSpan.FromMinutes(1));
    public void Advance(TimeSpan elapsed) => Interlocked.Add(ref timestamp, elapsed.Ticks);
}
