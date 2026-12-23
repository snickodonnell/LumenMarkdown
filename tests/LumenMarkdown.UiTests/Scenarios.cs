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
        ["large-table"] = LargeTable, ["rendering"] = Rendering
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

        test.Call("ScrollToLine", 200, false);
        test.Check(await test.Until(() => test.Visible().First is >= 198 and <= 200), "outline jump backwards", test.Visible());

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

    private static async Task Rendering(TestContext test)
    {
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
