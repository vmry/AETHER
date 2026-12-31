using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
namespace AETHER;

internal static class Program
{
    internal static string[] Arguments = [];
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--aether-media"])
        {
            try { Preview.VerifyWorkerBoundary(); } catch { return 2; }
            WinRT.ComWrappersSupport.InitializeComWrappers();
            MediaWorker.WindowsFactory = c => new WindowsDecoder(c);
            return MediaWorker.RunAsync().GetAwaiter().GetResult();
        }
        if (UpdateApply.IsHelper(args)) return UpdateApply.RunHelper(args).GetAwaiter().GetResult();
#if SHARED_WINUI
        bool checkOnly = args is ["--check-runtime"];
        using var framework = FrameworkRuntime.Bind();
        if (framework is null)
        {
            if (!checkOnly)
            {
                const string downloads = "https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive";
                bool de = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";
                string help = de
                    ? "Die Windows App Runtime 1.8 für x64 konnte nicht geladen werden. Installiere oder repariere Version 1.8.12 von Microsoft. Starte AETHER danach erneut. Alternativ kannst du die Ausgabe mit integrierter Laufzeit verwenden."
                    : "Could not load Windows App Runtime 1.8 for x64. Install or repair version 1.8.12 from Microsoft and start AETHER again. You can also use the edition with the bundled runtime.";
                MessageBoxW(0, help + "\n\n" + downloads, "AETHER", 0x30);
            }
            return 3;
        }
        if (checkOnly) return 0;
#endif
        return RunDesktop(args);
    }

    // Keep XAML calls out of Main's JIT boundary until the package graph is ready.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int RunDesktop(string[] args)
    {
        using var instance = new Mutex(true, Preview.Instance + Environment.UserName, out bool first);
        if (!first) return 0;
        DisplayLanguage.Apply(null);
        try
        {
            if (Preview.InstallationPending(AppContext.BaseDirectory)) return Repair("setupPending");
            if (!UpdateApply.ReadyToStart()) return 0;
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { return Repair("updateRepair",ex); }
        Arguments = args;
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(init =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new App();
            });
            return Environment.ExitCode;
        }
        catch (Exception ex) { Failure(ex); return 1; }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(nint window, string text, string title, uint flags);
    static int Repair(string message,Exception? error=null)
    {
#if PUBLIC_BETA && !LOCAL_TEST
        // Never create a profile in a pending installation. A repair of an
        // existing profile may retain only the startup stage and numeric cause.
        string folder=Preview.Profile(false);
        if(Directory.Exists(folder))
        {
            var journal=new DiagnosticJournal(folder);
            journal.Add(message=="setupPending"?DiagnosticKind.InstallFailed:DiagnosticKind.UpdateFailed,error);
        }
#endif
        MessageBoxW(0, Ui.T(message), "AETHER", 0x30);
        return 1;
    }
    internal static void Failure(Exception ex)
    {
        Diagnosis.Note(DiagnosticKind.ApplicationCrash,ex);
#if LOCAL_TEST
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "test-errors.log"),
            System.Text.Json.JsonSerializer.Serialize(new{ex.HResult,Frames=DiagnosticEvent.FramesOf(ex)})+"\n");
#else
        System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
#endif
        Environment.ExitCode = 1;
    }
}

public partial class App : Application
{
    MainWindow? main;
    public App()
    {
        InitializeComponent();
        RequestedTheme = ApplicationTheme.Dark;
        UnhandledException += (_, e) => Program.Failure(e.Exception);
    }
    internal void Display(MainWindow window)
    {
        main=window;
        main.Activate();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            EngineSession.Isolate = true;
            Display(new MainWindow(Program.Arguments is ["--studio"] && Studio.Available));
        }
        catch (Exception ex) { Program.Failure(ex); Exit(); }
    }
}
