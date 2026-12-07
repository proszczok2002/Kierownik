using System.ServiceProcess;

namespace Kierownik;

internal sealed class Tray : ApplicationContext
{
    private readonly ContextMenuStrip menu = new();
    private readonly NotifyIcon icon;
    private readonly Icon? image = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);

    public Tray()
    {
        menu.Items.Add("Stan usługi", null, (_, _) => Launch(() => Program.Open()));
        menu.Items.Add("Pokaż log na żywo", null, (_, _) => Launch(() => Program.Open("--log")));
        menu.Items.Add("Ustawienia", null, (_, _) => Launch(() => Program.Open("--settings")));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Uruchom ponownie bota", null, (_, _) => Launch(() => Program.Open("--restart-service")));
        menu.Items.Add("Zatrzymaj usługę bota", null, (_, _) => Launch(() => Program.Open("--stop-service")));
        menu.Items.Add("Instrukcja", null, (_, _) => Launch(Program.OpenInstructions));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Zakończ ikonę zasobnika", null, (_, _) => ExitThread());
        icon = new NotifyIcon
        {
            Text = "Kierownik",
            ContextMenuStrip = menu,
            Icon = image ?? SystemIcons.Application,
            Visible = true
        };
        icon.DoubleClick += (_, _) => Launch(() => Program.Open("--settings"));
    }

    private static void Launch(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            MessageBox.Show(Bot.Explain(error), "Kierownik", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            icon.Visible = false;
            icon.Dispose();
            image?.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class StatusWindow : Form
{
    private readonly TextBox details = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, AccessibleName = "Stan usługi i Bot API"
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };

    public StatusWindow()
    {
        Text = "Kierownik – stan usługi";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new(535, 190);
        MinimumSize = new(500, 220);
        var close = SettingsWindow.Button("&Zamknij", Close);
        var buttons = SettingsWindow.Buttons(
            SettingsWindow.Button("&Ustawienia", () => Program.Open("--settings")),
            SettingsWindow.Button("&Instrukcja", Program.OpenInstructions), close);
        buttons.Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(details, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        CancelButton = close;
        timer.Tick += (_, _) => RefreshStatus();
        RefreshStatus();
        timer.Start();
    }

    private void RefreshStatus()
    {
        string text = Program.GetServiceStatus() switch
        {
            ServiceControllerStatus.Running => RunningStatus(),
            ServiceControllerStatus.StartPending => "Usługa Kierownik jest uruchamiana.",
            ServiceControllerStatus.StopPending => "Usługa Kierownik jest zatrzymywana.",
            ServiceControllerStatus.Stopped => "Usługa Kierownik jest zatrzymana. W zasobniku wybierz „Uruchom ponownie bota”.",
            _ => "Windows nie udostępnia usługi Kierownik. Sprawdź instalację."
        };
        if (details.Text != text)
            details.Text = text;
    }

    private static string RunningStatus()
    {
        try
        {
            var status = AppStorage.Installed.LoadStatus();
            if (status is null)
                return "Usługa działa. Czekam na pierwszą informację z Bot API.";
            string hint = DateTimeOffset.Now - status.Time > TimeSpan.FromMinutes(2) ? "Odczyt może być nieaktualny.\r\n" : "";
            return $"Usługa Kierownik działa.\r\n{hint}{status.Text}\r\nOstatni odczyt: {status.Time:G}";
        }
        catch (Exception error) { return Bot.Explain(error); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class LogWindow : Form
{
    private readonly TextBox text = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
        AccessibleName = "Dziennik Kierownika"
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };

    public LogWindow()
    {
        Text = "Kierownik – dziennik";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(680, 420);
        var close = SettingsWindow.Button("&Zamknij", Close);
        close.Dock = DockStyle.Bottom;
        Controls.Add(text);
        Controls.Add(close);
        CancelButton = close;
        timer.Tick += (_, _) => ReadLog();
        ReadLog();
        timer.Start();
    }

    private void ReadLog()
    {
        string content;
        try
        {
            using var file = new FileStream(AppStorage.Installed.LogPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            content = reader.ReadToEnd();
        }
        catch (FileNotFoundException) { content = "Dziennik jest pusty."; }
        catch (Exception error) { content = Bot.Explain(error); }
        if (content == text.Text)
            return;
        int position = text.SelectionStart;
        int length = text.SelectionLength;
        text.Text = content;
        text.Select(Math.Min(position, text.TextLength), Math.Min(length, Math.Max(0, text.TextLength - position)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();
        base.Dispose(disposing);
    }
}
