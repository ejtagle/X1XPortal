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
        Application.Run(new UI.LoginForm());
    }

    private static void ShowFatal(Exception ex) =>
        MessageBox.Show(ex.Message, "X1X Portal Client",
            MessageBoxButtons.OK, MessageBoxIcon.Error);
}
