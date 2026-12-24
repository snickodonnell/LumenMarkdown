using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LumenMarkdown.UiTests;

/// <summary>Drives a real main window and records what went wrong.</summary>
internal sealed class TestContext(string directory)
{
    private MainWindow? _window;
    public string Folder => directory;
    public bool Failed { get; private set; }
    public int UnhandledErrors { get; private set; }

    public MainWindow Window => _window ?? throw new InvalidOperationException("No window is open.");
    public TabControl Tabs => Find<TabControl>("DocumentTabs");
    public DocumentTab Tab => (DocumentTab)Tabs.SelectedItem;
    public DocumentView View => Descendants<DocumentView>(Tabs).First();
    public ListBox Lines => Descendants<ListBox>(View).First();
    public ScrollViewer Scroller => Descendants<ScrollViewer>(Lines).First();
    public ScrollContentPresenter Page => Descendants<ScrollContentPresenter>(Scroller).First();

    public void Log(string message) => File.AppendAllText(Path.Combine(directory, "log.txt"), $"      {message}\n");

    public void Check(bool condition, string name, object? actual = null)
    {
        if (condition) return;
        Failed = true;
        Log($"FAILED: {name}{(actual is null ? "" : $" (was {actual})")}");
    }

    public void UnhandledError(Exception ex)
    {
        Failed = true;
        if (UnhandledErrors++ < 3) Log($"UNHANDLED: {ex}");
    }

    public async Task Open(params string[] paths)
    {
        _window = new MainWindow(paths) { Confirm = _ => throw new InvalidOperationException("Unexpected question") };
        _window.Show();
        _window.Activate();
        await Settle();
        await Until(() => Tabs.SelectedItem is not DocumentTab tab || tab.HasProblem || (tab.Lines is not null && Visible().Last >= 0));
        await Settle();
    }

    public async Task Close()
    {
        Window.Close();
        await Task.Delay(100);
    }

    /// <summary>Waits for the given time and then until the window has nothing left to lay out.</summary>
    public async Task Settle(int milliseconds = 200)
    {
        await Task.Delay(milliseconds);
        await Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    public async Task<bool> Until(Func<bool> condition, int timeoutMilliseconds = 10_000)
    {
        for (var waited = 0; waited < timeoutMilliseconds; waited += 50)
        {
            if (condition()) return true;
            await Settle(50);
        }
        return condition();
    }

    public T Find<T>(string name) where T : class => (T)Window.FindName(name);

    public object? Call(string method, params object?[] arguments) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(Window, arguments);

    public string Write(string name, string text)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A document of separate paragraphs with a heading every 50 blocks. Block 2n is paragraph or heading n.</summary>
    public string WriteLong(string name, int paragraphs) => Write(name, string.Concat(Enumerable.Range(0, paragraphs).Select(i =>
        i % 50 == 0 ? $"## Section {i}\n\n" : $"Paragraph {i}. {string.Concat(Enumerable.Repeat("some wrapping text ", i % 23))}\n\n")));

    /// <summary>Block indexes that are at least partly visible.</summary>
    public (int First, int Last) Visible()
    {
        var indexes = Descendants<MarkdownBlockView>(Lines)
            .Where(block => block.IsVisible && block.DataContext is DocumentLineItem)
            .Where(block => block.TranslatePoint(new Point(), Page).Y is var y && y + block.ActualHeight > 0 && y < Page.ActualHeight)
            .Select(block => ((DocumentLineItem)block.DataContext).Index).ToList();
        return indexes.Count == 0 ? (-1, -1) : (indexes.Min(), indexes.Max());
    }

    public bool IsVisible(int index) => Visible() is var (first, last) && index >= first && index <= last;

    public string VisibleText() => string.Join("\n", Descendants<TextBlock>(View).Where(text => text.IsVisible)
        .Select(text => new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text));

    /// <summary>Position of a character, relative to the document area, given the start of the run it's in.</summary>
    public Point PointOf(string text, int offset)
    {
        foreach (var block in Descendants<TextBlock>(Lines))
            foreach (var run in Runs(block).Where(run => run.Text.StartsWith(text)))
            {
                var rect = run.ContentStart.GetPositionAtOffset(offset)!.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
                return block.TranslatePoint(new Point(rect.X + 0.5, rect.Y + rect.Height / 2), Lines);
            }
        throw new InvalidOperationException($"\"{text}\" is not shown.");
    }

    public static IEnumerable<System.Windows.Documents.Run> Runs(TextBlock text)
    {
        for (var at = text.ContentStart; at is not null && at.CompareTo(text.ContentEnd) < 0; at = at.GetNextContextPosition(System.Windows.Documents.LogicalDirection.Forward))
            if (at.GetPointerContext(System.Windows.Documents.LogicalDirection.Forward) == System.Windows.Documents.TextPointerContext.Text &&
                at.Parent is System.Windows.Documents.Run run) yield return run;
    }

    public void PressKey(int virtualKey)
    {
        var handle = new WindowInteropHelper(Window).Handle;
        PostMessage(handle, 0x100, virtualKey, 1);
        PostMessage(handle, 0x101, virtualKey, 1);
    }

    public void Screenshot(string name, FrameworkElement? content = null)
    {
        content ??= (FrameworkElement)Window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(file);
    }

    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, nint wParam, nint lParam);
}
