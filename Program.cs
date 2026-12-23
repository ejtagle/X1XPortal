namespace X1XPortalClient;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.ThreadException += (_, e) => ShowFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) ShowFatal(ex);
        };
        // Anonymous-first: the app boots straight into anonymous access — no
        // login screen. Account credentials follow the same pattern as the
        // content providers: Tools ▸ Providers / credentials… (stored per
        // provider id, applied through IAuthConfigurable.ConfigureAsync).
        Application.Run(new UI.BootstrapForm());
    }

    private static void ShowFatal(Exception ex) =>
        MessageBox.Show(ex.Message, "X1X Portal Client",
            MessageBoxButtons.OK, MessageBoxIcon.Error);
}
