namespace NowPlaying10;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // A freshly downloaded copy, started by the running version to install itself.
        if (args.Length == 4 && args[0] == Updater.ApplyArg && int.TryParse(args[2], out int oldProcessId))
        {
            try
            {
                Updater.Apply(args[1], oldProcessId, args[3]);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"The update couldn't be installed, so the previous version is still in place.\n\n{ex.Message}",
                    "NowPlaying10", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }

        using var mutex = new Mutex(true, @"Local\NowPlaying10.SingleInstance", out bool isFirst);
        if (!isFirst)
            return;

        bool justUpdated = args.Length == 2 && args[0] == Updater.UpdatedArg;
        if (justUpdated)
        {
            string stage = args[1];
            _ = Task.Run(() => Updater.CleanUp(stage));
            Startup.RefreshInstalledVersion(Updater.Display(Updater.Current));
        }

        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Application.Run(new TrayContext(justUpdated));
    }
}
