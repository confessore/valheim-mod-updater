namespace ValheimModUpdater;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static async Task Main(string[] args)
    {
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        if (args.Length == 2 && args[0].Equals("--apply-job", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = PackageInstaller.RunElevatedJob(args[1]);
            return;
        }

        if (args.Length == 2 && args[0].Equals("--batch-job", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = await ModBatchRunner.RunElevatedJobAsync(args[1]);
            return;
        }

        if (args.Length == 1 && args[0].Equals("--self-test", StringComparison.OrdinalIgnoreCase))
        {
            VersionComparer.RunSelfCheck();
            return;
        }

        Application.Run(new MainForm());
    }
}
