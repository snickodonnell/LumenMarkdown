using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace LumenMarkdown.UiTests;

internal static class Scenarios
{
    public static readonly Dictionary<string, Func<TestContext, Task>> All = new()
    {
        ["jumps"] = Jumps, ["keyboard"] = Keyboard, ["deleted-file"] = DeletedFile, ["locked-file"] = LockedFile,
        ["links"] = Links, ["tabs"] = Tabs, ["session"] = Session, ["early-close"] = EarlyClose,
        ["large-table"] = LargeTable, ["rendering"] = Rendering, ["selection"] = Selection, ["find"] = FindText,
        ["many-tabs"] = ManyTabs, ["position"] = Position, ["display-scale"] = DisplayScale, ["single-instance"] = SingleInstance, ["idle"] = Idle, ["outline"] = Outline, ["same-names"] = SameNames, ["zoom"] = Zoom, ["accessibility"] = Accessibility
    };

    private static async Task Jumps(TestContext test)
    {
        test.WriteLong("long.md", 3000);
        await test.Open(test.Write("start.md", "[go](long.md#section-1500)\n"));
        test.Call("Tab_LinkRequested", test.Tab, "long.md#section-1500");
        test.Check(await test.Until(() => test.Tabs.Items.Count == 2 && test.Visible().First is >= 2998 and <= 3000), "link to a heading in a new tab", test.Visible());

        test.Tabs.SelectedIndex = 0;
        await test.Settle();
        test.Call("Tab_LinkRequested", test.Tab, "long.md#section-2500");
        test.Check(await test.Until(() => test.Visible().First is >= 4998 and <= 5000), "link to a heading in an open tab", test.Visible());

        test.Call("ScrollToLine", 200);
        test.Check(await test.Until(() => test.Visible().First is 199 or 200), "outline jump backwards puts the heading at the top", test.Visible());

        test.Call("ShowFind");
        test.Find<TextBox>("FindBox").Text = "Paragraph 2222.";
        test.Check(await test.Until(() => test.IsVisible(4444)), "find scrolls to its match", test.Visible());
        await test.Settle();
        var offset = test.Scroller.VerticalOffset;
        test.Call("MoveFind", false);
        await test.Settle();
        test.Check(Math.Abs(test.Scroller.VerticalOffset - offset) < 1, "find leaves a visible match where it is");
    }

    private static async Task Keyboard(TestContext test)
    {
        await test.Open(test.WriteLong("long.md", 600));
        await Keys("at launch");
        test.Lines.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        test.Check(test.Lines.IsKeyboardFocusWithin, "clicking the document focuses it", System.Windows.Input.Keyboard.FocusedElement);
        await Keys("after a click");
        test.Tabs.Focus();
        await Keys("with the tab strip focused");

        test.Call("ShowFind");
        await test.Settle();
        test.PressKey(0x22);
        await test.Settle();
        test.Check(test.Scroller.VerticalOffset == 0, "find box keeps its own keys");

        async Task Keys(string when)
        {
            foreach (var (name, key) in new[] { ("Page Down", 0x22), ("Down", 0x28), ("Space", 0x20), ("End", 0x23) })
            {
                test.PressKey(key);
                await test.Settle(120);
                var offset = test.Scroller.VerticalOffset;
                test.Check(name == "End" ? offset > test.Scroller.ScrollableHeight - 5 : offset > 40, $"{name} {when}", offset);
                test.PressKey(0x24);
                await test.Settle(120);
                test.Check(test.Scroller.VerticalOffset == 0, $"Home after {name} {when}", test.Scroller.VerticalOffset);
            }
        }
    }

    private static async Task DeletedFile(TestContext test)
    {
        var path = test.WriteLong("gone.md", 8000);
        var content = File.ReadAllText(path);
        await test.Open(path);
        File.Delete(path);
        // Everything here used to end the process.
        test.Scroller.ScrollToVerticalOffset(test.Scroller.ScrollableHeight * 0.7);
        await test.Settle(300);
        test.Call("ShowFind");
        test.Find<TextBox>("FindBox").Text = "zzz";
        await test.Settle(400);
        test.Check(test.Find<TextBlock>("FindCountText").Text == "Unavailable", "find reports the missing file", test.Find<TextBlock>("FindCountText").Text);
        test.Call("Outline_Click", null, null);
        await test.Settle(300);
        test.Find<Popup>("OutlinePopup").IsOpen = false;
        test.Check(test.Tab.Problem?.Contains("deleted or moved") == true, "banner explains the missing file", test.Tab.Problem);
        test.Screenshot("banner");
        File.WriteAllText(path, content);
        test.Check(await test.Until(() => !test.Tab.HasProblem && test.VisibleText().Contains("some wrapping text")), "document returns when the file does", test.Tab.Problem);
    }

    private static async Task LockedFile(TestContext test)
    {
        var path = test.WriteLong("locked.md", 8000);
        await test.Open(path);
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            test.Scroller.ScrollToVerticalOffset(test.Scroller.ScrollableHeight * 0.7);
            test.Check(await test.Until(() => test.Tab.HasProblem), "banner while the file is locked", $"{test.Tab.Status}, offset {test.Scroller.VerticalOffset:0} of {test.Scroller.ScrollableHeight:0}");
            writer.Seek(0, SeekOrigin.End);
            writer.Write("Added at the end\n"u8);
        }
        var expected = File.ReadLines(path).Count();
        test.Check(await test.Until(() => !test.Tab.HasProblem && test.Tab.Status.StartsWith($"{expected:N0} lines")), "reloads after the lock is released", test.Tab.Status);
        test.Check(test.VisibleText().Contains("Paragraph"), "text returns after the lock is released");

        // Opening a file that is locked waits for it too.
        var second = test.Write("second.md", "# Second\n");
        using (new FileStream(second, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            _ = test.Window.OpenFileAsync(second);
            await test.Settle(600);
        }
        test.Check(await test.Until(() => test.Tab.Title == "second.md" && test.Tab.Lines is not null), "a locked file opens once released", test.Tab.Status);
    }

    private static async Task Links(TestContext test)
    {
        test.Write("tool.cmd", "@echo ran> \"%~dp0ran.txt\"\r\n");
        await test.Open(test.Write("doc.md", "[docs](tool.cmd)\n"));
        var questions = new List<string>();
        test.Window.Confirm = question => { questions.Add(question); return false; };
        test.Call("Tab_LinkRequested", test.Tab, "tool.cmd");
        test.Call("Tab_LinkRequested", test.Tab, @"\\lumen-test.invalid\share\a.md");
        test.Call("Tab_LinkRequested", test.Tab, "file://lumen-test.invalid/share/a.md");
        await test.Settle(1000);
        test.Check(!File.Exists(Path.Combine(test.Folder, "ran.txt")), "a link must not run a script");
        test.Check(questions.Count == 3 && questions[0].Contains("tool.cmd") && questions.Skip(1).All(question => question.Contains("network")), "links ask first", string.Join(" / ", questions));
        test.Check(test.Tabs.Items.Count == 1, "declined links open nothing");
    }

    private static async Task Tabs(TestContext test)
    {
        await test.Open(Enumerable.Range(0, 5).Select(i => test.Write($"t{i}.md", $"# {i}\n")).ToArray());
        test.Check(test.Tab.Title == "t4.md", "last opened file is active", test.Tab.Title);
        test.Tabs.SelectedIndex = 1;
        await test.Settle();
        test.Call("CloseTab", test.Tabs.Items[3]);
        test.Check(test.Tab.Title == "t1.md", "closing a later tab keeps the active one", test.Tab.Title);
        test.Call("CloseTab", test.Tabs.Items[0]);
        test.Check(test.Tab.Title == "t1.md", "closing an earlier tab keeps the active one", test.Tab.Title);
        test.Call("CloseTab", test.Tab);
        test.Check(test.Tab.Title == "t2.md", "closing the active tab selects its neighbor", test.Tab.Title);
    }

    private static async Task Session(TestContext test)
    {
        var files = Enumerable.Range(0, 4).Select(i => test.Write($"s{i}.md", $"# {i}\n")).ToArray();
        await test.Open(files);
        test.Tabs.SelectedIndex = 2;
        await test.Close();

        File.Delete(files[0]);
        var recent = RecentFiles.GetAll();
        await test.Open();
        test.Check(test.Tabs.Items.Count == 3 && test.Tab.Title == "s2.md", "restores the active tab when an earlier file is gone", test.Tab.Title);
        test.Check(recent.SequenceEqual(RecentFiles.GetAll()), "restoring leaves the recent list alone");
        await test.Close();

        await test.Open(test.Write("explorer.md", "# New\n"));
        test.Check(test.Tabs.Items.Count == 4 && test.Tab.Title == "explorer.md", "opening a file adds to the session", $"{test.Tabs.Items.Count} tabs, {test.Tab.Title}");
        await test.Close();
        await test.Open(files[1]);
        test.Check(test.Tabs.Items.Count == 4 && test.Tab.Title == "s1.md", "opening a file already in the session selects it", $"{test.Tabs.Items.Count} tabs, {test.Tab.Title}");
    }

    private static async Task EarlyClose(TestContext test)
    {
        var big = Path.Combine(test.Folder, "big.md");
        await using (var writer = new StreamWriter(big))
            for (var i = 0; i < 1_500_000; i++) writer.WriteLine("A line of text that takes a moment to index");
        var paths = new[] { big }.Concat(Enumerable.Range(0, 3).Select(i => test.Write($"e{i}.md", "x\n"))).ToArray();
        var window = new MainWindow(paths);
        window.Show();
        await Task.Delay(30);
        window.Close();
        await Task.Delay(300);
        test.Check(Settings.LoadSession()?.Paths.Length == 4, "closing while files load keeps every tab", Settings.LoadSession()?.Paths.Length);
    }

    private static async Task LargeTable(TestContext test)
    {
        await test.Open(test.Write("start.md", "x\n"));
        foreach (var rows in new[] { 5_000, 300_000 })
        {
            var path = Path.Combine(test.Folder, $"table{rows}.md");
            await using (var writer = new StreamWriter(path))
            {
                writer.WriteLine("| id | name | notes |\n| --- | --- | --- |");
                for (var i = 0; i < rows; i++) writer.WriteLine($"| {i} | item {i} | some descriptive notes for row {i} |");
            }

            var clock = Stopwatch.StartNew();
            double last = 0, longest = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { var now = clock.Elapsed.TotalMilliseconds; longest = Math.Max(longest, now - last); last = now; };
            timer.Start();
            await test.Settle(200);
            longest = 0;
            await test.Window.OpenFileAsync(path);
            await test.Settle(400);
            timer.Stop();
            test.Log($"{rows:N0}-row table: longest pause {longest:0} ms");
            // Normally well under a second; the limit leaves room for a busy machine but not for reading every row (over 7 s).
            test.Check(longest < 2000, $"{rows:N0}-row table opens without freezing", $"{longest:0} ms");
        }
    }

    private static async Task Selection(TestContext test)
    {
        await test.Open(test.Write("select.md", "# Title\n\nSome **bold words** and a [link](x.md).\n\n```\nfirst\n  second\n```\n\n| A | B |\n| - | - |\n| left | right |\n\nLast paragraph.\n"));
        test.Check(test.Tab.Selection is null, "nothing is selected at first");

        // Drag from the start of the paragraph to the end of the last one.
        test.View.BeginSelection(test.PointOf("Some ", 0), 1, false);
        test.View.ExtendSelection(test.PointOf("Last paragraph.", 15));
        var text = await test.Tab.GetSelectedTextAsync();
        test.Check(text == "Some bold words and a link.\r\n\r\nfirst\r\n  second\r\n\r\nA\tB\r\nleft\tright\r\n\r\nLast paragraph.", "dragging selects across blocks", text);
        await test.Settle();
        test.Screenshot("selection");

        test.View.BeginSelection(test.PointOf("bold words", 6), 2, false);
        test.Check(await test.Tab.GetSelectedTextAsync() == "words", "double-click selects a word", await test.Tab.GetSelectedTextAsync());
        test.View.BeginSelection(test.PointOf("bold words", 6), 3, false);
        test.Check(await test.Tab.GetSelectedTextAsync() == "Some bold words and a link.", "triple-click selects a paragraph");
        test.View.BeginSelection(test.PointOf("right", 1), 2, false);
        test.Check(await test.Tab.GetSelectedTextAsync() == "right", "selecting inside a table cell", await test.Tab.GetSelectedTextAsync());
        test.View.BeginSelection(test.PointOf("first", 0), 1, false);
        test.View.BeginSelection(test.PointOf("first", 0), 1, false);
        test.Check(test.Tab.Selection is null, "a plain click clears the selection");

        var fence = Enumerable.Range(0, test.Tab.Lines!.Count).First(i => ((DocumentLineItem)test.Tab.Lines[i]!).Kind == Core.MarkdownKind.CodeFence);
        test.Check(await test.Tab.GetCodeAsync(fence) == "first\r\n  second", "copying a code block", await test.Tab.GetCodeAsync(fence));
        var runs = TestContext.Descendants<TextBlock>(test.Lines).SelectMany(TestContext.Runs).ToList();
        test.Check(!test.View.IsText(runs.First(run => run.Text == "link")) && !test.View.IsText(runs.First(run => run.Text == "Copy")) &&
            test.View.IsText(runs.First(run => run.Text == "bold words")), "links keep their clicks, other text starts a selection");
        test.Tab.SelectAll();
        test.Check((await test.Tab.GetSelectedTextAsync()).StartsWith("Title\r\n"), "select all");
        await test.Settle();
    }

    private static async Task FindText(TestContext test)
    {
        var filler = string.Concat(Enumerable.Range(0, 200).Select(i => $"Filler {i}\n\n"));
        await test.Open(test.Write("find.md", $"needle one needle **nee**dle\n\n{filler}{string.Concat(Enumerable.Repeat("long ", 3000))} needle\n\n```\n{new string('x', 1500)} needle\n```\n"), test.Write("other.md", "x\n"));
        test.Tabs.SelectedIndex = 0;
        await test.Settle();
        var box = test.Find<TextBox>("FindBox");
        var count = test.Find<TextBlock>("FindCountText");
        test.Call("ShowFind");
        box.Text = "needle";
        test.Check(await test.Until(() => count.Text == "1 of 5"), "counts every match, including across formatting", count.Text);
        test.Screenshot("find");
        test.Check(Highlighted("CurrentMatchBrush") == "needle" && Highlighted("MatchBrush") == "needleneedle", "highlights matches and marks the current one", $"{Highlighted("CurrentMatchBrush")} / {Highlighted("MatchBrush")}");

        foreach (var expected in new[] { "2 of 5", "3 of 5", "4 of 5", "5 of 5" })
        {
            test.Call("MoveFind", false);
            await test.Settle(400);
            test.Check(count.Text == expected && MatchIsOnScreen(), $"match {expected} is on screen", $"{count.Text}, {MatchAt()}, offset {test.Scroller.HorizontalOffset:0} of {test.Scroller.ScrollableWidth:0}, viewport {test.Scroller.ViewportWidth:0}x{test.Scroller.ViewportHeight:0}");
        }

        test.Call("CloseFind");
        await test.Settle();
        test.Check(Highlighted("MatchBrush") + Highlighted("CurrentMatchBrush") == "", "closing find clears the highlights");
        test.Call("ShowFind");
        test.Check(await test.Until(() => count.Text == "1 of 5"), "reopening find searches again", count.Text);

        var panel = test.Find<Border>("FindPanel");
        var strip = TestContext.Descendants<TabItem>(test.Tabs).First();
        test.Check(panel.TranslatePoint(new Point(), test.Window).Y >= strip.TranslatePoint(new Point(0, strip.ActualHeight), test.Window).Y, "find panel stays below the tabs");
        test.Call("CloseAllTabs_Click", null, null);
        await test.Settle();
        test.Check(panel.Visibility == Visibility.Collapsed, "find closes with the last tab");

        string Highlighted(string brush) => string.Concat(Runs(brush).Select(run => run.Text));
        IEnumerable<System.Windows.Documents.Run> Runs(string brush) => TestContext.Descendants<MarkdownBlockView>(test.Lines).Where(block => block.IsVisible)
            .SelectMany(block => TestContext.Descendants<TextBlock>(block)).SelectMany(TestContext.Runs)
            .Where(run => ReferenceEquals(run.Background, test.Window.FindResource(brush)));
        bool MatchIsOnScreen() => MatchAt() is { } bounds && bounds.Top >= 0 && bounds.Bottom <= test.Scroller.ViewportHeight &&
            bounds.Left >= 0 && bounds.Right <= test.Scroller.ViewportWidth;
        Rect? MatchAt() => TestContext.Descendants<MarkdownBlockView>(test.Lines)
            .Where(block => block.IsVisible && block.CurrentMatchBounds() is not null)
            .Select(block => (Rect?)block.TransformToAncestor(test.Page).TransformBounds(block.CurrentMatchBounds()!.Value)).FirstOrDefault();
    }

    private static async Task ManyTabs(TestContext test)
    {
        await test.Open(Enumerable.Range(0, 25).Select(i => test.Write($"document-number-{i}.md", $"# {i}\n")).ToArray());
        var strip = TestContext.Descendants<ScrollViewer>(test.Tabs).First();
        test.Check(strip.ComputedHorizontalScrollBarVisibility != Visibility.Visible, "tab strip has no scroll bar");
        foreach (var index in new[] { 24, 0, 12 })
        {
            test.Tabs.SelectedIndex = index;
            await test.Settle();
            var item = (FrameworkElement)test.Tabs.ItemContainerGenerator.ContainerFromIndex(index);
            var left = item.TranslatePoint(new Point(), strip).X;
            test.Check(left >= -1 && left + item.ActualWidth <= strip.ViewportWidth + 1, $"tab {index} is scrolled into view", $"{left:0} of {strip.ViewportWidth:0}");
        }
        test.Screenshot("many-tabs");
        var offset = strip.HorizontalOffset;
        strip.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        await test.Settle();
        test.Check(strip.HorizontalOffset > offset, "the wheel moves the tab strip", strip.HorizontalOffset);
    }

    private static async Task Idle(TestContext test)
    {
        await test.Open(test.WriteLong("idle.md", 200));
        // .NET keeps optimizing code for several seconds after start-up, so wait for that to end.
        var history = new List<double>();
        while (history.Count < 20 && !(history.Count >= 2 && history.TakeLast(2).All(used => used < 30)))
        {
            var before = Process.GetCurrentProcess().TotalProcessorTime;
            await Task.Delay(1500);
            history.Add((Process.GetCurrentProcess().TotalProcessorTime - before).TotalMilliseconds);
        }
        test.Log($"CPU ms per 1.5 s: {string.Join(" ", history.Select(used => $"{used:0}"))}");
        test.Check(history.Count < 20, "an idle window stops using the processor");
    }

    private static async Task Outline(TestContext test)
    {
        await test.Open(test.WriteLong("long.md", 3000));
        test.Call("ScrollToLine", 2500);
        await test.Settle(400);
        test.Call("Outline_Click", null, null);
        var list = test.Find<ListBox>("OutlineList");
        var popup = test.Find<Popup>("OutlinePopup");
        test.Check(await test.Until(() => (list.SelectedItem as HeadingItem)?.Title == "Section 1250"), "outline opens on the section being read", list.SelectedItem);
        test.Check(System.Windows.Input.Keyboard.FocusedElement is ListBoxItem { DataContext: HeadingItem }, "outline has the keyboard", System.Windows.Input.Keyboard.FocusedElement);
        test.Screenshot("outline", (FrameworkElement)popup.Child);
        Press(Key.Down);
        await test.Settle();
        test.Check(list.SelectedItem is HeadingItem { Title: "Section 1300" }, "Down moves to the next heading", list.SelectedItem);
        Press(Key.Enter);
        test.Check(await test.Until(() => test.Visible().First is 2599 or 2600) && !popup.IsOpen, "Enter goes to the heading", test.Visible());
        test.Check(test.Lines.IsKeyboardFocusWithin, "focus returns to the document", System.Windows.Input.Keyboard.FocusedElement);
        test.Call("Outline_Click", null, null);
        await test.Until(() => list.SelectedItem is not null && System.Windows.Input.Keyboard.FocusedElement is ListBoxItem);
        Press(Key.Escape);
        await test.Settle();
        test.Check(!popup.IsOpen, "Escape closes the outline");

        void Press(Key key)
        {
            var target = (UIElement)System.Windows.Input.Keyboard.FocusedElement;
            foreach (var routed in new[] { UIElement.PreviewKeyDownEvent, UIElement.KeyDownEvent })
                target.RaiseEvent(new KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = routed });
        }
    }

    private static async Task SameNames(TestContext test)
    {
        string In(string folder, string name)
        {
            Directory.CreateDirectory(Path.Combine(test.Folder, folder));
            return test.Write(Path.Combine(folder, name), "x\n");
        }
        await test.Open(In("one", "README.md"), In("two", "readme.md"), In(@"three\docs", "guide.md"), In(@"four\docs", "guide.md"), In("one", "only.md"));
        var folders = test.Tabs.Items.Cast<DocumentTab>().Select(tab => tab.Folder).ToArray();
        test.Check(folders is ["one", "two", @"three\docs", @"four\docs", ""], "folders tell same-named tabs apart", string.Join(" | ", folders));
        test.Screenshot("same-names");
        test.Call("CloseTab", test.Tabs.Items[0]);
        test.Check(((DocumentTab)test.Tabs.Items[0]!).Folder == "", "the folder goes away when the name is unique again");
    }

    private static async Task Zoom(TestContext test)
    {
        await test.Open(test.WriteLong("long.md", 3000));
        test.Call("ScrollToLine", 2500);
        await test.Settle(400);
        test.Call("ZoomIn_Click", null, null);
        test.Call("ZoomIn_Click", null, null);
        test.Call("ZoomIn_Click", null, null);
        await test.Settle(400);
        test.Check(test.Window.Zoom == 1.5, "zooming in three steps", test.Window.Zoom);
        test.Check(test.Visible().First is 2499 or 2500, "zooming keeps the reader's place", test.Visible());
        test.Check(test.Scroller.ScrollableWidth < 1, "text wraps to the window when zoomed", test.Scroller.ScrollableWidth);
        test.Screenshot("zoom");
        await test.Close();
        await test.Open();
        await test.Settle(400);
        test.Check(test.Window.Zoom == 1.5 && test.Visible().First is 2499 or 2500, "zoom and place survive a restart", $"{test.Window.Zoom}, {test.Visible()}");
        test.Call("ZoomReset_Click", null, null);
        await test.Settle();
        for (var i = 0; i < 9; i++) test.Call("ZoomOut_Click", null, null);
        test.Check(test.Window.Zoom == 0.5, "zoom stops at the smallest size", test.Window.Zoom);
    }

    private static async Task Accessibility(TestContext test)
    {
        await test.Open(test.Write("a.md", "# Some **bold** title\n\ntext\n"), test.Write("b.md", "# Some **bold** title\n\ntext\n"));
        test.Find<Border>("FindPanel").Visibility = Visibility.Visible;
        await test.Settle();
        var root = (FrameworkElement)test.Window.Content;
        var buttons = TestContext.Descendants<Button>(root).ToList();
        test.Check(buttons.Count >= 12, "buttons were found", buttons.Count);
        foreach (var button in buttons)
        {
            var name = Name(button);
            test.Check(name.Length > 3 && name.All(ch => ch < 128), "button has a spoken name", $"\"{name}\" for {button.Content}");
        }
        test.Check(TestContext.Descendants<TabItem>(root).Select(Name).SequenceEqual(["a.md", "b.md"]), "tabs are announced by file name", string.Join(", ", TestContext.Descendants<TabItem>(root).Select(Name)));
        test.Check(Name(TestContext.Descendants<ListBoxItem>(test.Lines).First()) == "Some bold title", "blocks are announced as text", Name(TestContext.Descendants<ListBoxItem>(test.Lines).First()));

        test.Window.Width = test.Window.MinWidth;
        await test.Settle();
        var close = buttons.First(button => Name(button) == "Close");
        var maximize = buttons.First(button => Name(button) == "Maximize");
        var open = buttons.First(button => Name(button) == "Open");
        var outline = buttons.First(button => Name(button) == "Document outline");
        test.Check(close.TranslatePoint(new Point(close.ActualWidth, 0), root).X <= root.ActualWidth && maximize.IsVisible &&
            open.TranslatePoint(new Point(open.ActualWidth, 0), root).X <= outline.TranslatePoint(new Point(), root).X, "title bar buttons fit the smallest window", close.TranslatePoint(new Point(close.ActualWidth, 0), root).X);
        test.Screenshot("smallest");

        foreach (var theme in new[] { "first", "second" })
        {
            foreach (var (text, backgrounds) in new[]
            {
                ("LinkBrush", new[] { "PageBrush", "SurfaceBrush", "CodeBrush" }),
                ("MutedTextBrush", ["PageBrush", "SurfaceBrush"]), ("TextBrush", ["PageBrush", "SurfaceBrush", "CodeBrush", "HoverBrush", "MatchBrush"])
            })
                foreach (var background in backgrounds)
                    test.Check(Contrast(text, background) >= 4.5, $"{text} on {background} is readable in the {theme} theme", $"{Contrast(text, background):0.00}:1");
            test.Log($"link contrast in the {theme} theme: {Contrast("LinkBrush", "PageBrush"):0.00}:1");
            test.Call("Theme_Click", null, null);
        }

        static string Name(UIElement element) => System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(element).GetName();
        double Contrast(string first, string second)
        {
            var (a, b) = (Luminance(first), Luminance(second));
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }
        double Luminance(string brush)
        {
            var color = ((System.Windows.Media.SolidColorBrush)test.Window.FindResource(brush)).Color;
            static double Channel(byte value) => value / 255.0 is var part && part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }
    }

    private static async Task Position(TestContext test)
    {
        var path = test.WriteLong("long.md", 6000);
        await test.Open(path);
        test.Call("ScrollToLine", 7321);
        await test.Settle(400);
        test.Scroller.ScrollToVerticalOffset(test.Scroller.VerticalOffset + 31);
        await test.Settle();
        var before = Top();
        test.Window.Width = 900;
        test.Window.Height = 640;
        await test.Settle();
        before = Top();
        await test.Close();

        await test.Open();
        await test.Settle(400);
        test.Check(Top() is var after && after.Index == before.Index && Math.Abs(after.Y - before.Y) < 2, "restart returns to the same place", $"{before} then {Top()}");
        test.Check(Math.Abs(test.Window.ActualWidth - 900) < 2 && Math.Abs(test.Window.ActualHeight - 640) < 2, "restart restores the window size", $"{test.Window.ActualWidth}x{test.Window.ActualHeight}");

        // Lines added above the reader's place don't matter after a tab switch either.
        await test.Window.OpenFileAsync(test.Write("other.md", "x\n"));
        await test.Settle();
        test.Tabs.SelectedIndex = 0;
        await test.Settle(400);
        test.Check(Top() is var back && back.Index == before.Index && Math.Abs(back.Y - before.Y) < 2, "switching tabs returns to the same place", $"{before} then {Top()}");

        test.Window.WindowState = WindowState.Maximized;
        await test.Settle();
        await test.Close();
        await test.Open();
        test.Check(test.Window.WindowState == WindowState.Maximized, "restart restores a maximized window", test.Window.WindowState);
        test.Window.WindowState = WindowState.Normal;
        await test.Settle();
        test.Check(Math.Abs(test.Window.ActualWidth - 900) < 2, "and its normal size", test.Window.ActualWidth);

        (int Index, double Y) Top()
        {
            var block = TestContext.Descendants<MarkdownBlockView>(test.Lines).Where(block => block.IsVisible)
                .Select(block => (((DocumentLineItem)block.DataContext).Index, block.TranslatePoint(new Point(), test.Page).Y, block.ActualHeight))
                .Where(block => block.Y + block.ActualHeight > 0).MinBy(block => block.Index);
            return (block.Index, Math.Round(block.Y, 1));
        }
    }

    private static async Task DisplayScale(TestContext test)
    {
        await test.Open(test.Write("a.md", "x\n"));
        var mode = GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(new System.Windows.Interop.WindowInteropHelper(test.Window).Handle));
        test.Check(mode == 2, "window is per-monitor DPI aware", mode);
    }

    private static async Task SingleInstance(TestContext test)
    {
        var scope = $".test{Environment.ProcessId}";
        using var primary = new SingleInstanceCoordinator(scope);
        var received = new List<string>();
        var blocker = new System.IO.Pipes.NamedPipeServerStream(primary.PipeName, System.IO.Pipes.PipeDirection.In, 1);
        primary.StartListening(paths => { lock (received) received.AddRange(paths); });
        var before = Process.GetCurrentProcess().TotalProcessorTime;
        await Task.Delay(2500);
        var used = (Process.GetCurrentProcess().TotalProcessorTime - before).TotalMilliseconds;
        test.Log($"CPU while the pipe name is taken: {used:0} ms in 2.5 s");
        test.Check(used < 500, "a taken pipe name doesn't use the processor", $"{used:0} ms");
        blocker.Dispose();

        // The mutex belongs to a thread, so the second instance needs one of its own.
        var sent = await Task.Run(async () =>
        {
            using var second = new SingleInstanceCoordinator(scope);
            return !second.IsPrimary && await second.SendToPrimaryAsync([@"C:\a b\é.md"]);
        });
        await Task.Delay(300);
        lock (received) test.Check(sent && received is [@"C:\a b\é.md"], "files reach the first window once the name is free", $"{sent}, {string.Join(",", received)}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(nint context);

    private static async Task Rendering(TestContext test)
    {
        // A tiny picture, so image loading can be checked without keeping a binary fixture.
        var pixels = new System.Windows.Media.Imaging.WriteableBitmap(160, 40, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
        pixels.WritePixels(new Int32Rect(0, 0, 160, 40), Enumerable.Repeat(0x2968C0, 160 * 40).ToArray(), 160 * 4, 0);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(pixels));
        using (var file = File.Create(Path.Combine(test.Folder, "picture.png"))) encoder.Save(file);
        test.Write("broken.png", "not a picture");
        await test.Open(test.Write("inline.md", InlineSample));
        await test.Settle(400);
        test.Screenshot("inline");
        var shown = test.VisibleText();
        test.Check(!shown.Contains("**") && !shown.Contains("<br>") && !shown.Contains("&copy;") && !shown.Contains("hidden comment") && !shown.Contains("[docs]:"), "no raw syntax in inline formatting", shown);
        await test.Window.OpenFileAsync(test.Write("syntax2.md", SyntaxSample));
        test.Call("CloseAllTabs_Click", null, null);
        await test.Settle();
        test.Screenshot("empty");
        await test.Window.OpenFileAsync(Path.Combine(test.Folder, "inline.md"));
        await test.Settle(400);
        test.Check(TestContext.Descendants<Image>(test.Lines).Count() == 1, "local picture is shown", TestContext.Descendants<Image>(test.Lines).Count());

        await test.Open(test.Write("syntax.md", SyntaxSample));
        test.Window.Height = 1500;
        await test.Settle(400);
        test.Screenshot("light");
        test.Call("Theme_Click", null, null);
        await test.Settle();
        test.Screenshot("dark");
        var text = test.VisibleText();
        test.Check(text.Contains("This paragraph is wrapped by its author but flows as one paragraph."), "wrapped paragraph flows with emphasis");
        test.Check(!text.Contains("**"), "no stray emphasis markers");
        test.Check(!text.Contains("--|"), "tables are recognized");
    }

    private const string InlineSample = """
        # Inline **sample** with `code`

        A **[bold link](a.md)**, ***bold italic***, **bold with *italic* inside**, and ~~struck **bold**~~.
        Bare https://example.com/a_b_c, a [reference link][docs], [parentheses](https://example.com/Foo_(bar)), &copy; 2026.

        First line<br>second line with <kbd>Ctrl</kbd> and List<T>.

        <!-- hidden comment -->

        ![Local picture](picture.png)

        ![Broken picture](broken.png) and [![badge](https://example.com/badge.svg)](https://example.com)

        | Column | Notes |
        | --- | --- |
        | **[bold link](a.md)** | one<br>two |

        [docs]: https://example.com/docs "Docs"
        """;

    private const string SyntaxSample = """
        ---
        title: Front matter
        owner: docs
        ---
        # Rendering sample

        This paragraph is wrapped
        by its author but **flows
        as one** paragraph.

        Underlined heading
        ------------------

        1. First step with enough text that it has to wrap in the window, so the second row should line up with the first and not slide under the number
           and a wrapped source line

            A follow-on paragraph under step one.

            ```powershell
            Get-ChildItem |
                Select-Object Name
            ```
        2. Second step
        10. Tenth step

        - Bullet
          wrapped
            - Nested bullet
        - [x] Done
        - [ ] Not done

        * * *

        > A quote wrapped
        > over two lines
        >
        > - quoted item

        |A|B|
        |--|:-:|
        |short|dashes|

        | Only column |
        | --- |
        | `some_long_code_identifier_in_a_cell` |

        ````md
        ```js
        inner();
        ```
        ````

        ```inline``` starts an ordinary paragraph.
        """;
}
