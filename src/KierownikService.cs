using System.ServiceProcess;

namespace Kierownik;

internal sealed class KierownikService : ServiceBase
{
    public const string Id = "Kierownik";
    private readonly CancellationTokenSource stop = new();
    private Task? worker;

    public KierownikService()
    {
        ServiceName = Id;
        CanStop = true;
        CanShutdown = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] args)
    {
        AppStorage.Installed.Initialize();
        AppStorage.Installed.SaveStatus("Uruchamianie usługi Kierownik.");
        worker = Task.Run(async () =>
        {
            try
            {
                var bot = new Bot(AppStorage.Installed, SystemActions.RestartNvda, SystemActions.RestartWindows);
                await bot.Run(stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error)
            {
                try { AppStorage.Installed.Log(Bot.Explain(error)); }
                catch { }
                Environment.Exit(1);
            }
        });
    }

    protected override void OnStop() => End();
    protected override void OnShutdown() => End();

    private void End()
    {
        stop.Cancel();
        if (worker is not null && !worker.Wait(TimeSpan.FromSeconds(12)))
            Environment.Exit(1);
        AppStorage.Installed.SaveStatus("Usługa Kierownik jest zatrzymana.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            stop.Dispose();
        base.Dispose(disposing);
    }
}
