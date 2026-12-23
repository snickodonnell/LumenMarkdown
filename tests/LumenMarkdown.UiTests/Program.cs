using System.IO;
using System.Windows;
using System.Windows.Markup;

namespace LumenMarkdown.UiTests;

internal static class Program
{
    /// <summary>
    /// With no arguments, runs every scenario in parallel, each in its own process on a hidden desktop.
    /// Scenario names as arguments run only those; "--keep" leaves the logs and screenshots behind.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--run", var scenario, var directory]) return RunScenario(scenario, directory);

        var root = Directory.CreateTempSubdirectory("lumen-ui-").FullName;
        var names = args.Where(arg => !arg.StartsWith('-')).ToArray();
        if (names.Length == 0) names = Scenarios.All.Keys.ToArray();
        using var desktop = new HiddenDesktop();
        var results = names.AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount / 2, 1, 6)).Select(name =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            var code = desktop.Run(Environment.ProcessPath!, $"--run {name} \"{folder}\"", TimeSpan.FromSeconds(60));
            var log = Path.Combine(folder, "log.txt");
            return (name, code, log: File.Exists(log) ? File.ReadAllText(log) : string.Empty);
        }).ToArray();

        foreach (var (name, code, log) in results)
            Console.WriteLine($"{(code == 0 ? "pass" : code is null ? "TIMED OUT" : "FAIL")}  {name}\n{log.TrimEnd()}");
        if (args.Contains("--keep")) Console.WriteLine($"Output kept in {root}");
        else try { Directory.Delete(root, true); } catch (IOException) { }
        return results.All(result => result.code == 0) ? 0 : 1;
    }

    private static int RunScenario(string name, string directory)
    {
        Environment.SetEnvironmentVariable("LUMENMARKDOWN_DATA_DIR", Path.Combine(directory, "data"));
        // The app's own Application class would claim the single-instance lock, so only its resources are used.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = LoadAppResources();
        var context = new TestContext(directory);
        app.DispatcherUnhandledException += (_, e) => { context.UnhandledError(e.Exception); e.Handled = true; };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await Scenarios.All[name](context); }
            catch (Exception ex) { context.UnhandledError(ex); }
            app.Shutdown();
        });
        app.Run();
        return context.Failed ? 1 : 0;
    }

    private static ResourceDictionary LoadAppResources()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("App.xaml")!;
        var xaml = new StreamReader(stream).ReadToEnd();
        const string open = "<Application.Resources>";
        var start = xaml.IndexOf(open, StringComparison.Ordinal) + open.Length;
        var body = xaml[start..xaml.IndexOf("</Application.Resources>", StringComparison.Ordinal)];
        return (ResourceDictionary)XamlReader.Parse(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            $"xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">{body}</ResourceDictionary>");
    }
}
