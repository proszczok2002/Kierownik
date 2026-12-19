using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;

namespace Kierownik;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? command = args.FirstOrDefault();
        if (command == "--setup-check-runtime")
            return 0;
        if (command == "--service")
        {
            ServiceBase.Run(new KierownikService());
            return 0;
        }
        if (command == "--nvda-session")
            return args.Length is 2 or 3 ? SystemActions.StartNvdaInCurrentSession(args[1], args.ElementAtOrDefault(2)) : 1;
        if (command == "--nvda-session-quit")
            return args.Length == 2 && uint.TryParse(args[1], out uint pid) ? SystemActions.RequestNvdaExit(pid) : 1;
        if (command is "--setup-install" or "--setup-stop" or "--setup-remove")
        {
            try
            {
                if (!IsAdministrator())
                    return 5;
                if (GetServiceStatus() is not null)
                    StopService();
                if (command == "--setup-remove" && GetServiceStatus() is not null)
                    RunSc("delete", KierownikService.Id);
                if (command == "--setup-install")
                    InstallService();
                return 0;
            }
            catch { return 1; }
        }

        ApplicationConfiguration.Initialize();
        try
        {
            if (command is "--settings" or "--restart-service" or "--stop-service" or "--log")
            {
                if (!IsAdministrator())
                {
                    if (command == "--settings" && args.Length == 1)
                        Elevate(command, WindowsIdentity.GetCurrent().Name);
                    else
                        Elevate(args);
                    return 0;
                }
                switch (command)
                {
                    case "--settings":
                        RunSettings(args.ElementAtOrDefault(1));
                        break;
                    case "--log":
                        Application.Run(new LogWindow());
                        break;
                    case "--restart-service":
                        StopService();
                        using (var service = new ServiceController(KierownikService.Id))
                        {
                            service.Start();
                            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                        }
                        MessageBox.Show("Usługa Kierownik została uruchomiona.", "Kierownik");
                        break;
                    case "--stop-service":
                        StopService();
                        MessageBox.Show("Usługa jest zatrzymana do następnego startu Windows lub ręcznego uruchomienia.",
                            "Kierownik");
                        break;
                }
                return 0;
            }

            if (command == "--tray")
            {
                using var mutex = new Mutex(true, @"Local\Kierownik.Tray", out bool first);
                if (first)
                    Application.Run(new Tray());
                return 0;
            }

            if (command is null)
            {
                Open("--tray");
                Application.Run(new StatusWindow());
                return 0;
            }
            return 2;
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { return 1223; }
        catch (Exception error)
        {
            MessageBox.Show(Bot.Explain(error), "Kierownik", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static void RunSettings(string? originalAccount)
    {
        using var mutex = new Mutex(true, @"Local\Kierownik.Settings", out bool first);
        if (!first)
        {
            MessageBox.Show("Okno ustawień jest już otwarte w tej sesji.", "Kierownik");
            return;
        }
        AppStorage.Installed.Initialize();
        Application.Run(new SettingsWindow(originalAccount ?? WindowsIdentity.GetCurrent().Name));
    }

    public static void Open(params string[] args) => Start(false, args);
    private static void Elevate(params string[] args) => Start(true, args);

    private static void Start(bool elevate, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = elevate };
        if (elevate)
            start.Verb = "runas";
        foreach (string value in args)
            start.ArgumentList.Add(value);
        using var process = Process.Start(start);
    }

    public static void OpenInstructions()
    {
        using var process = Process.Start(new ProcessStartInfo(AppStorage.Installed.Instructions) { UseShellExecute = true });
    }

    public static ServiceControllerStatus? GetServiceStatus()
    {
        try
        {
            using var service = new ServiceController(KierownikService.Id);
            return service.Status;
        }
        catch (InvalidOperationException) { return null; }
    }

    private static void StopService()
    {
        using var service = new ServiceController(KierownikService.Id);
        if (service.Status == ServiceControllerStatus.StartPending)
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
        if (service.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
    }

    private static void InstallService()
    {
        AppStorage.Installed.Initialize();
        string binary = $"\"{Environment.ProcessPath}\" --service";
        string verb = GetServiceStatus() is null ? "create" : "config";
        RunSc(verb, KierownikService.Id, "binPath=", binary, "start=", "auto",
            "obj=", "LocalSystem", "DisplayName=", "Kierownik");
        RunSc("description", KierownikService.Id, "Prywatny bot Telegram do obsługi tego komputera.");
        RunSc("failure", KierownikService.Id, "reset=", "86400", "actions=", "restart/5000/restart/15000/restart/60000");
        using var service = new ServiceController(KierownikService.Id);
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(25));
    }

    private static void RunSc(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        foreach (string value in args)
            start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        if (!process.WaitForExit(12000) || process.ExitCode != 0)
            throw new InvalidOperationException("Windows nie wykonał operacji na usłudze Kierownik.");
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
