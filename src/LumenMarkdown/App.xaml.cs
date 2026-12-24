using System.Windows;
using System.IO;
using System.Windows.Threading;

namespace LumenMarkdown;

public partial class App : Application
{
    private SingleInstanceCoordinator? _singleInstance;
    private int _unexpectedErrors;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnexpectedError;
        var paths = e.Args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
        _singleInstance = new SingleInstanceCoordinator();
        if (!_singleInstance.IsPrimary)
        {
            if (!_singleInstance.SendToPrimaryAsync(paths).GetAwaiter().GetResult())
                MessageBox.Show("Lumen Markdown is already running but isn't responding. Close it and try again.",
                    "Lumen Markdown", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        var window = new MainWindow(paths);
        MainWindow = window;
        window.Show();
        _singleInstance.StartListening(received => Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (received.Length > 0) await window.OpenFilesAsync(received);
            window.BringToFront();
        })));
    }

    /// <summary>Keeps open documents alive after an unexpected error, unless errors keep coming.</summary>
    private void OnUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppDataPaths.DirectoryPath);
            File.AppendAllText(Path.Combine(AppDataPaths.DirectoryPath, "errors.log"), $"{DateTime.Now:O} {e.Exception}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        if (++_unexpectedErrors > 10) return;
        e.Handled = true;
        if (_unexpectedErrors == 1)
            MessageBox.Show($"Something went wrong: {e.Exception.Message}\n\nYour documents are still open. If the problem continues, restart Lumen Markdown.",
                "Lumen Markdown", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
