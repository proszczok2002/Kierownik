using System.Security.Principal;

namespace Kierownik;

internal sealed class SettingsWindow : Form
{
    private readonly CheckBox enabled = new() { Text = "&Odbieraj polecenia przez Telegram", AutoSize = true };
    private readonly TextBox token = new() { UseSystemPasswordChar = true };
    private readonly TextBox owner = new();
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox address = new();
    private readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535 };
    private readonly TextBox apiId = new();
    private readonly TextBox apiHash = new() { UseSystemPasswordChar = true };
    private readonly TextBox apiFiles = new();
    private readonly TextBox inbox = new();
    private readonly NumericUpDown transfer = new() { Minimum = 1, Maximum = 2000 };
    private readonly CheckBox restart = new() { Text = "Zezwól na zdalny &restart Windows", AutoSize = true };
    private readonly CheckBox shutdown = new() { Text = "Zezwól na zdalne &wyłączenie komputera", AutoSize = true };
    private readonly CheckBox nvda = new() { Text = "Zezwól na zdalny restart &NVDA", AutoSize = true };
    private readonly TextBox account = new();
    private readonly TextBox executable = new();
    private readonly TextBox nvdaConfig = new();
    private readonly TextBox remoteAddress = new();
    private readonly CheckedListBox alertVolumes = new() { CheckOnClick = true, Height = 96 };
    private readonly NumericUpDown diskThreshold = new()
    {
        Minimum = 1, Maximum = DiskMonitoring.MaximumThresholdGiB
    };
    private readonly Button test = new() { Text = "Sprawdź połączenie", AutoSize = true };
    private readonly Button migrate = new() { Text = "Przenieś bota z publicznego API", AutoSize = true };
    private readonly Button save = new() { Text = "&Zapisz", AutoSize = true };
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, AccessibleName = "Kategorie ustawień" };
    private readonly AppStorage storage;
    private bool busy;

    public SettingsWindow(string defaultAccount, AppStorage? store = null)
    {
        storage = store ?? AppStorage.Installed;
        Text = "Kierownik – ustawienia";
        AccessibleName = "Ustawienia Kierownika";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new(665, 540);
        ClientSize = new(720, 535);

        var general = AddTab("Ogólne");
        AddWide(general, enabled);
        AddField(general, "&Token bota z BotFather", token);
        AddField(general, "&Identyfikator prywatnego czatu", owner);
        AddNote(general, "Użyj ID własnego konta Telegram. Kierownik przyjmuje polecenia tylko z Twojego prywatnego czatu.");

        var telegram = AddTab("Telegram");
        mode.Items.AddRange(["Publiczne API Telegrama", "Lokalne API uruchamiane przez Kierownika", "Istniejący serwer Bot API"]);
        AddField(telegram, "&Tryb połączenia Bot API", mode);
        AddField(telegram, "P&ort lokalnego API", port);
        AddField(telegram, "API &ID", apiId);
        AddField(telegram, "API &hash", apiHash);
        AddField(telegram, "&Adres istniejącego Bot API", address);
        AddField(telegram, "&Katalog danych istniejącego API", apiFiles,
            Button("Wybierz katalog API", () => BrowseFolder(apiFiles)));
        AddWide(telegram, Buttons(test, migrate));
        AddNote(telegram, "API ID i hash wpisz dla instancji Kierownika. Istniejące API używa adresu HTTPS lub HTTP na tym komputerze. Katalog danych wpisz, jeśli istniejące API zwraca lokalne ścieżki Windows.");
        mode.SelectedIndexChanged += (_, _) => UpdateControls();
        test.Click += async (_, _) => await TestConnection();
        migrate.Click += async (_, _) => await Migrate();

        var files = AddTab("Pliki");
        AddField(files, "&Folder wymiany plików", inbox, Button("Wybierz folder plików", () => BrowseFolder(inbox)));
        AddField(files, "&Limit transferu w MB", transfer);
        AddNote(files, "Telegram zapisze plik w tym folderze. /pliki pokazuje jego zawartość, a /pobierz odsyła wybrany plik. Pusty folder wyłącza transfery. Publiczne API ma własne limity 20 MB odbioru i 50 MB wysyłki.");

        var system = AddTab("Windows");
        AddWide(system, restart);
        AddWide(system, shutdown);
        AddWide(system, nvda);
        AddField(system, "&Konto Windows dla NVDA", account);
        AddField(system, "Ścieżka do nvda.&exe", executable, Button("Wybierz nvda.exe", BrowseNvda));
        AddField(system, "Opcjonalny &folder konfiguracji NVDA", nvdaConfig,
            Button("Wybierz konfigurację NVDA", () => BrowseFolder(nvdaConfig)));
        AddNote(system, "Folder konfiguracji podaj dla NVDA uruchamianego z opcją -c. Do powrotu połączenia w ustawieniach NVDA włącz „Automatycznie łącz po uruchomieniu NVDA” i zapisz konfigurację.");
        nvda.CheckedChanged += (_, _) => UpdateControls();

        var diagnostics = AddTab("Diagnostyka");
        AddField(diagnostics, "Adres serwera NVDA &Remote", remoteAddress);
        AddNote(diagnostics, "Wpisz adres NVDA Remote, opcjonalnie z portem. Puste pole pomija próbę TCP w /diagnoza.");
        AddField(diagnostics, "Monitorowane &dyski", alertVolumes);
        AddField(diagnostics, "P&róg wolnego miejsca w GiB", diskThreshold);
        AddNote(diagnostics, "Naciśnij Spację, aby zaznaczyć dysk. Kierownik powiadamia przy spadku poniżej progu i ponownie po odzyskaniu miejsca. Pusta lista zaznaczeń wyłącza alerty.");

        var cancel = new Button { Text = "&Anuluj", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        save.Click += (_, _) => Save();
        var footer = Buttons(save, cancel);
        footer.Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(10) };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(tabs, 0, 0);
        layout.Controls.Add(footer, 0, 1);
        Controls.Add(layout);

        var current = storage.LoadSettings();
        enabled.Checked = current.Enabled;
        token.Text = current.ReadToken();
        owner.Text = current.Owner > 0 ? current.Owner.ToString() : "";
        mode.SelectedIndex = Enum.IsDefined(current.Mode) ? (int)current.Mode : 0;
        address.Text = current.LocalAddress;
        port.Value = Math.Clamp(current.LocalPort, 1024, 65535);
        apiId.Text = current.ApiId > 0 ? current.ApiId.ToString() : "";
        apiHash.Text = Settings.ReadSecret(current.ProtectedApiHash);
        apiFiles.Text = current.ApiFiles;
        inbox.Text = current.Inbox;
        transfer.Value = Math.Clamp(current.TransferLimitMb, 1, 2000);
        restart.Checked = current.AllowRestart;
        shutdown.Checked = current.AllowShutdown;
        nvda.Checked = current.AllowNvda;
        account.Text = current.WindowsAccount.Length == 0 ? defaultAccount : current.WindowsAccount;
        executable.Text = current.NvdaExe.Length == 0 ? DefaultNvda() : current.NvdaExe;
        nvdaConfig.Text = current.NvdaConfig;
        remoteAddress.Text = current.NvdaRemoteAddress;
        var selectedVolumes = DiskMonitoring.SelectedVolumes(current.DiskAlertVolumes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var volumes = DiskMonitoring.FixedDrives().Select(drive => drive.Name.TrimEnd('\\'))
            .Concat(selectedVolumes).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        foreach (string volume in volumes)
            alertVolumes.Items.Add(volume, selectedVolumes.Contains(volume));
        diskThreshold.Value = Math.Clamp(current.DiskAlertMinimumGiB, 1, DiskMonitoring.MaximumThresholdGiB);
        UpdateControls();
        FormClosing += (_, e) => { if (busy) e.Cancel = true; };
    }

    private static string DefaultNvda() => new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
        .Select(x => Path.Combine(Environment.GetFolderPath(x), "NVDA", "nvda.exe")).FirstOrDefault(File.Exists) ?? "";

    private void UpdateControls()
    {
        var selection = (ApiMode)mode.SelectedIndex;
        port.Enabled = apiId.Enabled = apiHash.Enabled = selection == ApiMode.Managed;
        address.Enabled = apiFiles.Enabled = selection == ApiMode.Existing;
        account.Enabled = executable.Enabled = nvdaConfig.Enabled = nvda.Checked;
        test.Enabled = !busy;
        migrate.Enabled = !busy && selection is ApiMode.Managed or ApiMode.Existing;
        save.Enabled = !busy;
    }

    private Settings ReadForm()
    {
        string entered = token.Text.Trim();
        if (entered.Length > 0 && !Settings.TokenIsValid(entered))
            throw new UserError("Sprawdź format tokena z BotFather.");
        if (!long.TryParse(owner.Text.Trim(), out long ownerId) || ownerId < 1)
        {
            if (owner.Text.Trim().Length > 0)
                throw new UserError("Wpisz dodatni, liczbowy identyfikator swojego prywatnego czatu Telegram.");
            ownerId = 0;
        }
        var selection = (ApiMode)mode.SelectedIndex;
        string folder = inbox.Text.Trim();
        string localData = apiFiles.Text.Trim();
        if (folder.Length > 0)
            folder = FolderLease.ValidateInbox(folder);
        if (selection == ApiMode.Existing && localData.Length > 0)
        {
            using var lease = new FolderLease(localData);
            localData = lease.FullPath;
        }

        string sid = "";
        string nvdaPath = executable.Text.Trim();
        string configuration = nvdaConfig.Text.Trim();
        if (nvda.Checked)
        {
            if (!Path.IsPathFullyQualified(nvdaPath) ||
                !Path.GetFileName(nvdaPath).Equals("nvda.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(nvdaPath))
                throw new UserError("Wybierz istniejący plik nvda.exe.");
            nvdaPath = Path.GetFullPath(nvdaPath);
            if (configuration.Length > 0)
                configuration = SystemActions.ValidateNvdaConfig(configuration);
            try { sid = new NTAccount(account.Text.Trim()).Translate(typeof(SecurityIdentifier)).Value; }
            catch (Exception error) when (error is IdentityNotMappedException or ArgumentException)
            {
                throw new UserError("Windows nie znalazł podanego konta. Wpisz nazwę w formacie KOMPUTER\\Użytkownik.");
            }
        }

        var settings = new Settings
        {
            Enabled = enabled.Checked,
            Owner = ownerId,
            ProtectedToken = Settings.ProtectToken(entered),
            Mode = selection,
            LocalAddress = address.Text.Trim(),
            LocalPort = (int)port.Value,
            ApiId = int.TryParse(apiId.Text.Trim(), out int id) ? id : 0,
            ProtectedApiHash = Settings.ProtectToken(apiHash.Text.Trim()),
            ApiFiles = localData,
            Inbox = folder,
            TransferLimitMb = (int)transfer.Value,
            AllowRestart = restart.Checked,
            AllowShutdown = shutdown.Checked,
            AllowNvda = nvda.Checked,
            WindowsAccount = account.Text.Trim(),
            WindowsSid = sid,
            NvdaExe = nvdaPath,
            NvdaConfig = configuration,
            NvdaRemoteAddress = RemoteTarget.Parse(remoteAddress.Text)?.ToString() ?? "",
            DiskAlertVolumes = string.Join(",", alertVolumes.CheckedItems.OfType<string>()),
            DiskAlertMinimumGiB = (int)diskThreshold.Value
        };
        if (settings.Enabled)
            settings.ValidateForUse(entered);
        return settings;
    }

    private void Save()
    {
        try
        {
            storage.SaveSettings(ReadForm());
            MessageBox.Show(this, "Ustawienia zapisane. Usługa zastosuje je przy najbliższym odbiorze aktualizacji.",
                "Kierownik", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task TestConnection()
    {
        await RunNetworkOperation(async entered =>
        {
            if (mode.SelectedIndex == (int)ApiMode.Managed)
            {
                var status = storage.LoadStatus();
                return "Własne Bot API uruchamia usługa po zapisaniu i włączeniu ustawień.\n" +
                    $"Ostatni stan usługi: {status?.Text ?? "brak odczytu"}";
            }
            var endpoint = mode.SelectedIndex == (int)ApiMode.Cloud ? new Uri(Settings.CloudAddress) :
                Settings.ValidateEndpoint(address.Text);
            using var api = new TelegramApi(endpoint, entered);
            var bot = await api.GetMe(CancellationToken.None);
            return $"Odpowiedział bot @{bot.String("username")}. Dostęp właściciela sprawdzisz przez /start w prywatnym czacie.";
        });
    }

    private async Task Migrate()
    {
        await RunNetworkOperation(async entered =>
        {
            var current = storage.LoadSettings();
            if (current.Enabled && current.Mode == ApiMode.Cloud && current.ReadToken() == entered)
                throw new UserError("Najpierw wyłącz odbieranie poleceń w zakładce Ogólne i zapisz ustawienia. Potem otwórz je ponownie.");
            if (MessageBox.Show(this, "Wylogować tego bota z publicznego API Telegrama? Przez 10 minut nie będzie mógł wrócić do publicznego API.",
                    "Przeniesienie bota", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes)
                return null;
            using var api = new TelegramApi(new Uri(Settings.CloudAddress), entered);
            await api.Logout(CancellationToken.None);
            return "Telegram potwierdził wylogowanie. Włącz odbieranie poleceń i zapisz ustawienia lokalnego Bot API.";
        });
    }

    private async Task RunNetworkOperation(Func<string, Task<string?>> operation)
    {
        busy = true;
        UpdateControls();
        try
        {
            string entered = token.Text.Trim();
            if (!Settings.TokenIsValid(entered))
                throw new UserError("Wpisz token bota z BotFather w zakładce Ogólne.");
            string? message = await operation(entered);
            if (message is not null)
                MessageBox.Show(this, message, "Kierownik", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error) { ShowError(error); }
        finally { busy = false; UpdateControls(); }
    }

    private void ShowError(Exception error) =>
        MessageBox.Show(this, Bot.Explain(error), "Kierownik", MessageBoxButtons.OK, MessageBoxIcon.Error);

    private void BrowseFolder(TextBox box)
    {
        using FolderBrowserDialog dialog = new() { Description = box.AccessibleName ?? "Wybierz folder",
            UseDescriptionForTitle = true, SelectedPath = box.Text };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            box.Text = dialog.SelectedPath;
    }

    private void BrowseNvda()
    {
        using OpenFileDialog dialog = new() { Title = "Wybierz nvda.exe", Filter = "NVDA (nvda.exe)|nvda.exe" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            executable.Text = dialog.FileName;
    }

    private TableLayoutPanel AddTab(string title)
    {
        var page = new TabPage(title) { AutoScroll = true };
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new(12) };
        grid.ColumnStyles.Add(new(SizeType.AutoSize));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new(SizeType.AutoSize));
        page.Controls.Add(grid);
        tabs.TabPages.Add(page);
        return grid;
    }

    private static void AddField(TableLayoutPanel grid, string title, Control field, Control? action = null)
    {
        int row = grid.RowCount++;
        var label = new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, TabIndex = row * 3 };
        field.AccessibleName = title.Replace("&", "");
        field.Dock = DockStyle.Fill;
        field.TabIndex = row * 3 + 1;
        field.Margin = new(6, 6, 6, 6);
        grid.Controls.Add(label, 0, row);
        grid.Controls.Add(field, 1, row);
        if (action is not null)
        {
            field.EnabledChanged += (_, _) => action.Enabled = field.Enabled;
            action.TabIndex = row * 3 + 2;
            grid.Controls.Add(action, 2, row);
        }
    }

    private static void AddWide(TableLayoutPanel grid, Control control)
    {
        int row = grid.RowCount++;
        control.TabIndex = row * 3;
        grid.Controls.Add(control, 0, row);
        grid.SetColumnSpan(control, 3);
    }

    private static void AddNote(TableLayoutPanel grid, string text) => AddWide(grid,
        new Label { Text = text, AutoSize = true, MaximumSize = new(590, 0), Margin = new(3, 10, 3, 0) });

    internal static Button Button(string title, Action run)
    {
        var button = new Button { Text = title, AutoSize = true };
        button.Click += (_, _) => run();
        return button;
    }

    internal static FlowLayoutPanel Buttons(params Control[] controls)
    {
        var result = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 10, 0, 0) };
        result.Controls.AddRange(controls);
        return result;
    }
}
