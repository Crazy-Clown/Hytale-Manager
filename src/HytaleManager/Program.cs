namespace HytaleManager;

internal static class Program
{
    /// <summary>Starts in the notification area.</summary>
    public const string HiddenArgument = "--minimized";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark); // for what Windows draws: scroll bars and file dialogs
        ToolStripManager.Renderer = new MenuLook();
        if (args.FirstOrDefault() == AppUpdate.FinishArgument)
        {
            AppUpdate.Finish(args);
            return;
        }
        using var singleInstance = new Mutex(initiallyOwned: true, @"Local\Hytale-Manager-SingleInstance", out var isFirst);
        if (!isFirst)
        {
            if (RunningCopy.Show()) return;
            MessageBox.Show(T("Hytale Manager is already running."), "Hytale Manager", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.ThreadException += (_, e) =>
        {
            AppLog.Crash("window", e.Exception);
            MessageBox.Show(T($"Something went wrong in Hytale Manager. Your servers keep running.\n\n{e.Exception.Message}\n\nThe details are in its log: {AppLog.Folder}"), "Hytale Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) AppLog.Crash("the app ends", ex); };
        TaskScheduler.UnobservedTaskException += (_, e) => AppLog.Crash("background", e.Exception);
        Application.Run(new MainForm(AppSettings.DefaultFile, hidden: args.Contains(HiddenArgument), updated: args.Contains(AppUpdate.UpdatedArgument)));
        AppLog.Write("Closed.");
        AppLog.Close();
    }
}
