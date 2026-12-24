using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LumenMarkdown.Core;
using Microsoft.Win32;

namespace LumenMarkdown;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<DocumentTab> _tabs = [];
    private static readonly TimeSpan[] RetryDelays =
        new[] { 0.25, 0.5, 1, 2, 4, 5, 5, 5, 5, 5, 5, 5 }.Select(TimeSpan.FromSeconds).ToArray();
    private readonly IReadOnlyList<string> _initialPaths;
    private bool _dark;
    private int _toastGeneration;
    private readonly SessionState? _session;
    private CancellationTokenSource? _findCancellation;
    private bool _settingFindText;

    public MainWindow(IReadOnlyList<string> initialPaths)
    {
        _session = Settings.LoadSession();
        _initialPaths = initialPaths;
        Confirm = ConfirmWithDialog;
        if (_session?.Zoom is >= 0.5 and <= 3) Zoom = _session.Zoom;
        InitializeComponent();
        PreviewMouseWheel += OnPreviewMouseWheel;
        DocumentTabs.ItemsSource = _tabs;
        _dark = Settings.LoadDarkMode();
        ApplyTheme();
        PreviewKeyDown += OnPreviewKeyDown;
        DragEnter += OnDragEnter;
        Drop += OnDrop;
        Closing += OnClosing;
        Loaded += OnLoaded;
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowProc);
            RestoreWindowBounds();
        };
        StateChanged += (_, _) => UpdateFrameForState();
        if (_session?.Maximized == true) WindowState = WindowState.Maximized;
        UpdateWindowState();
        UpdateFrameForState();
    }

    private void UpdateFrameForState()
    {
        var maximized = WindowState == WindowState.Maximized;
        WindowFrame.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        WindowFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(10);

        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, (string)MaximizeButton.ToolTip);
    }

    /// <summary>
    /// A borderless window maximizes to the full monitor (under the taskbar, with edges cut off).
    /// Constrain the maximized size to the work area of the monitor the window is on.
    /// </summary>
    private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return IntPtr.Zero;
        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
        var minMax = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
        minMax.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
        minMax.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
        minMax.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
        minMax.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;
        Marshal.StructureToPtr(minMax, lParam, false);
        return IntPtr.Zero;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Every tab is added before any file is read, so closing the window while files load can't lose the rest of the session.
        var sessionPaths = _session?.Paths ?? [];
        var restored = sessionPaths.Where(File.Exists).Select(path => FindTab(path) ?? AddTab(path)).ToList();
        var opened = _initialPaths.Where(File.Exists).Select(path => FindTab(path) ?? AddTab(path)).ToList();

        var active = opened.LastOrDefault();
        if (active is null && _session?.ActivePath is { } activePath) active = FindTab(activePath);
        active ??= _tabs.FirstOrDefault();
        if (active is null) return;
        DocumentTabs.SelectedItem = active;
        UpdateWindowState();

        // The visible document loads first. Restoring a session doesn't count as opening files, so Recent keeps its order.
        foreach (var tab in opened.Concat(restored).Distinct().OrderByDescending(tab => ReferenceEquals(tab, active)).ToList())
            if (_tabs.Contains(tab)) await LoadTabAsync(tab, addToRecent: opened.Contains(tab));
    }

    public async Task OpenFilesAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(File.Exists)) await OpenFileAsync(path);
    }

    public async Task OpenFileAsync(string path)
    {
        path = Path.GetFullPath(path);
        var tab = FindTab(path);
        var isNew = tab is null;
        tab ??= AddTab(path);
        DocumentTabs.SelectedItem = tab;
        UpdateWindowState();
        if (isNew) await LoadTabAsync(tab, addToRecent: true);
        else RecentFiles.Add(path);
    }

    private DocumentTab? FindTab(string path) =>
        _tabs.FirstOrDefault(tab => string.Equals(tab.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    private DocumentTab AddTab(string path)
    {
        var tab = new DocumentTab(path);
        // Used once: reopening a file later in this session shouldn't jump to where the last session left it.
        if (_session?.Positions.Remove(tab.Path, out var position) == true) tab.Position = position;
        tab.PropertyChanged += Tab_PropertyChanged;
        tab.ExternalChanged += Tab_ExternalChanged;
        tab.LinkRequested += Tab_LinkRequested;
        tab.CodeCopyRequested += Tab_CodeCopyRequested;
        _tabs.Add(tab);
        UpdateTabFolders();
        return tab;
    }

    /// <summary>Shows just enough of the folder to tell apart tabs with the same file name.</summary>
    private void UpdateTabFolders()
    {
        foreach (var group in _tabs.GroupBy(tab => tab.Title, StringComparer.OrdinalIgnoreCase))
        {
            var tabs = group.ToArray();
            var folders = tabs.Select(tab => Path.GetDirectoryName(tab.Path)!.Split('\\', StringSplitOptions.RemoveEmptyEntries)).ToArray();
            var depth = 0;
            string[] shown;
            do shown = folders.Select(parts => string.Join('\\', parts.TakeLast(depth))).ToArray();
            while (shown.Distinct(StringComparer.OrdinalIgnoreCase).Count() < tabs.Length && depth++ < folders.Max(parts => parts.Length));
            for (var i = 0; i < tabs.Length; i++) tabs[i].Folder = shown[i];
        }
    }

    /// <summary>
    /// Opens or reloads a tab's file, waiting for other programs to release it if necessary.
    /// Returns true when the displayed content changed.
    /// </summary>
    private async Task<bool> LoadTabAsync(DocumentTab tab, bool addToRecent = false)
    {
        var token = tab.Cancellation.Token;
        var reloading = tab.Lines is not null;
        var version = tab.BeginLoad(reloading ? "Reloading…" : "Opening…");
        bool IsCurrent() => _tabs.Contains(tab) && tab.IsCurrentLoad(version);
        var progress = new Progress<double>(value =>
        {
            if (IsCurrent()) tab.Status = $"{(reloading ? "Reloading" : "Indexing")}… {value:P0}";
        });

        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var stamp = File.GetLastWriteTimeUtc(tab.Path);
                    var source = await MarkdownDocumentSource.OpenAsync(tab.Path, progress, token);
                    if (!IsCurrent())
                    {
                        source.Dispose();
                        return false;
                    }

                    var changed = tab.Attach(source, stamp);
                    tab.Status = $"{source.LineCount:N0} lines  ·  {FormatSize(source.SizeBytes)}  ·  {tab.Path}";
                    if (addToRecent) RecentFiles.Add(tab.Path);
                    UpdateWindowState();
                    if (!string.IsNullOrWhiteSpace(tab.SearchQuery)) await RunSearchAsync(tab, tab.SearchQuery, navigateToFirst: false, token);
                    return changed;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // The watcher reloads the tab if the file comes back.
                    if (IsCurrent()) tab.Fail("File deleted or moved on disk", "This file was deleted or moved. Parts you haven't viewed yet can't be shown.");
                    return false;
                }
                catch (Exception ex) when (DocumentTab.IsFileUnavailable(ex))
                {
                    if (!IsCurrent()) return false;
                    if (attempt == RetryDelays.Length)
                    {
                        tab.Fail("Could not read file", $"This file can't be read: {ex.Message}");
                        return false;
                    }
                    // Most programs hold a file for only a moment while saving, so the first retry is silent.
                    if (attempt > 0) tab.Fail("Waiting for the file…", "Another program is using this file. Trying again…");
                }
                await Task.Delay(RetryDelays[attempt], token);
                if (!IsCurrent()) return false;
            }
        }
        catch (OperationCanceledException) { return false; }
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Markdown files (*.md;*.markdown)|*.md;*.markdown|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true) await OpenFilesAsync(dialog.FileNames);
    }

    private void FileMenuButton_Click(object sender, RoutedEventArgs e)
    {
        FileContextMenu.PlacementTarget = FileMenuButton;
        FileContextMenu.Placement = PlacementMode.Bottom;
        FileContextMenu.IsOpen = true;
    }

    private void FileContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var hasActive = DocumentTabs.SelectedItem is DocumentTab;
        SaveAsMenu.IsEnabled = hasActive;
        ReloadMenu.IsEnabled = hasActive;
        RevealMenu.IsEnabled = hasActive;
        CopyPathMenu.IsEnabled = hasActive;
        CopyRawMenu.IsEnabled = hasActive;
        CopyMenu.IsEnabled = (DocumentTabs.SelectedItem as DocumentTab)?.Selection is not null;
        SelectAllMenu.IsEnabled = hasActive;
        CloseTabMenu.IsEnabled = hasActive;
        CloseAllMenu.IsEnabled = _tabs.Count > 0;

        OpenRecentMenu.Items.Clear();
        var recent = RecentFiles.GetAll();
        if (recent.Count == 0)
        {
            OpenRecentMenu.Items.Add(new MenuItem { Header = "No recent files", IsEnabled = false });
            return;
        }

        foreach (var path in recent)
        {
            var parent = Path.GetFileName(Path.GetDirectoryName(path)) ?? Path.GetDirectoryName(path) ?? string.Empty;
            var item = new MenuItem
            {
                Header = EscapeMenuText($"{Path.GetFileName(path)}  —  {parent}"),
                ToolTip = path,
                Tag = path,
                IsEnabled = File.Exists(path)
            };
            item.Click += RecentItem_Click;
            OpenRecentMenu.Items.Add(item);
        }

        OpenRecentMenu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Clear Recent Files" };
        clear.Click += (_, _) => RecentFiles.Clear();
        OpenRecentMenu.Items.Add(clear);
    }

    private async void RecentItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Tag is not string path) return;
        if (!File.Exists(path))
        {
            RecentFiles.Remove(path);
            MessageBox.Show(this, "That file is no longer available.", "Lumen Markdown", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await OpenFileAsync(path);
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is not DocumentTab tab) return;
        var dialog = new SaveFileDialog
        {
            FileName = Path.GetFileName(tab.Path),
            InitialDirectory = Path.GetDirectoryName(tab.Path),
            Filter = "Markdown files (*.md)|*.md|Markdown files (*.markdown)|*.markdown|All files (*.*)|*.*",
            AddExtension = true,
            DefaultExt = ".md",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), tab.Path, StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Choose a different destination for Save As.";
            return;
        }

        var previousStatus = tab.Status;
        tab.Status = "Saving copy…";
        try
        {
            await MarkdownFileOperations.CopyAsync(tab.Path, dialog.FileName, tab.Cancellation.Token);
            tab.Status = previousStatus;
            RecentFiles.Add(dialog.FileName);
            await OpenFileAsync(dialog.FileName);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            tab.Status = "Save As failed";
            MessageBox.Show(this, ex.Message, "Lumen Markdown", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is DocumentTab tab) await LoadTabAsync(tab);
    }

    private void Tab_ExternalChanged(object? sender, EventArgs e)
    {
        if (sender is not DocumentTab tab) return;
        Dispatcher.InvokeAsync(async () =>
        {
            if (_tabs.Contains(tab) && await LoadTabAsync(tab)) ShowToast("File updated");
        });
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is DocumentTab tab) RevealInExplorer(tab.Path);
    }

    private static void RevealInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is not DocumentTab tab) return;
        try { Clipboard.SetText(tab.Path); StatusText.Text = "File path copied."; }
        catch { StatusText.Text = "Could not access the clipboard."; }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => (DocumentTabs.SelectedItem as DocumentTab)?.SelectAll();

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is DocumentTab { Selection: not null } tab) await CopyTextAsync(tab.GetSelectedTextAsync, "Copied");
    }

    private async void Tab_CodeCopyRequested(DocumentTab tab, int fence) => await CopyTextAsync(() => tab.GetCodeAsync(fence), "Code copied");

    private async Task CopyTextAsync(Func<Task<string>> read, string message)
    {
        try
        {
            var text = await read();
            if (text.Length == 0) return;
            Clipboard.SetText(text);
            ShowToast(message);
        }
        catch (Exception ex) when (DocumentTab.IsFileUnavailable(ex) || ex is ExternalException) { ShowToast("Could not copy", failed: true); }
    }

    private async void CopyRaw_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is DocumentTab tab) await CopyRawMarkdownAsync(tab);
    }

    private void CloseActiveTab_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentTabs.SelectedItem is DocumentTab tab) CloseTab(tab);
    }

    private void CloseAllTabs_Click(object sender, RoutedEventArgs e)
    {
        foreach (var tab in _tabs.ToArray()) CloseTab(tab);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is DocumentTab tab) CloseTab(tab);
    }

    private void CloseTab(DocumentTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        var wasSelected = ReferenceEquals(DocumentTabs.SelectedItem, tab);
        tab.PropertyChanged -= Tab_PropertyChanged;
        tab.ExternalChanged -= Tab_ExternalChanged;
        tab.LinkRequested -= Tab_LinkRequested;
        tab.CodeCopyRequested -= Tab_CodeCopyRequested;
        _tabs.RemoveAt(index);
        tab.Dispose();
        UpdateTabFolders();
        if (wasSelected && _tabs.Count > 0) DocumentTabs.SelectedIndex = Math.Min(index, _tabs.Count - 1);
        UpdateWindowState();
    }

    private void DocumentTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateWindowState();
        // The new tab's header exists only after the next layout pass.
        Dispatcher.BeginInvoke(() =>
        {
            if (DocumentTabs.SelectedItem is { } selected) (DocumentTabs.ItemContainerGenerator.ContainerFromItem(selected) as FrameworkElement)?.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        if (FindPanel.Visibility == Visibility.Visible && DocumentTabs.SelectedItem is DocumentTab tab)
        {
            _settingFindText = true;
            FindBox.Text = tab.SearchQuery;
            _settingFindText = false;
            UpdateFindCount(tab);
        }
    }

    /// <summary>The tab strip has no scroll bar, so the wheel moves along it.</summary>
    private void TabStrip_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var strip = (ScrollViewer)sender;
        strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, DocumentTabs.SelectedItem) && e.PropertyName == nameof(DocumentTab.Status))
            StatusText.Text = ((DocumentTab)sender!).Status;
    }

    private void UpdateWindowState()
    {
        var active = DocumentTabs.SelectedItem as DocumentTab;
        EmptyState.Visibility = _tabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DocumentTabs.Visibility = _tabs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_tabs.Count == 0 && FindPanel.Visibility == Visibility.Visible) CloseFind();
        FileTitle.Text = active?.FullTitle ?? "Lumen Markdown";
        StatusText.Text = active?.Status ?? "Ready";
        Title = active is null
            ? "Lumen Markdown"
            : _tabs.Count > 1
                ? $"{active.FullTitle} — Lumen Markdown ({_tabs.Count} tabs)"
                : $"{active.FullTitle} — Lumen Markdown";
    }

    private static readonly double[] ZoomLevels = [0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3];
    private int _wheelDelta;

    /// <summary>Document scale, shared by every tab and remembered between launches.</summary>
    public double Zoom { get; private set; } = 1;

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(ZoomLevels.FirstOrDefault(level => level > Zoom + 0.001, ZoomLevels[^1]));
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(ZoomLevels.LastOrDefault(level => level < Zoom - 0.001, ZoomLevels[0]));
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1);

    private void SetZoom(double zoom)
    {
        if (zoom != Zoom)
        {
            Zoom = zoom;
            FindVisualChild<DocumentView>(DocumentTabs)?.SetZoom(zoom);
        }
        ShowToast($"Zoom {zoom:P0}");
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        // Touchpads send many small steps; a full wheel notch is 120.
        _wheelDelta += e.Delta;
        if (Math.Abs(_wheelDelta) < 120) return;
        if (_wheelDelta > 0) ZoomIn_Click(sender, e);
        else ZoomOut_Click(sender, e);
        _wheelDelta = 0;
    }

    private void Theme_Click(object sender, RoutedEventArgs e) { _dark = !_dark; ApplyTheme(); Settings.SaveDarkMode(_dark); }

    /// <summary>Both themes. Links in the light theme use a darker accent, which stays readable as text (4.5:1).</summary>
    private static readonly (string Key, string Light, string Dark)[] Colors =
    [
        ("PageBrush", "#F7F7F5", "#202123"), ("SurfaceBrush", "#FFFFFF", "#2A2B2E"), ("HoverBrush", "#ECECEA", "#343538"),
        ("TextBrush", "#202123", "#ECECF1"), ("MutedTextBrush", "#6F7074", "#A9A9B2"), ("SubtleBrush", "#DEDEDA", "#3D3E42"),
        ("CodeBrush", "#EEEEEA", "#2D2E32"), ("AccentBrush", "#10A37F", "#19C597"), ("LinkBrush", "#0A785D", "#19C597"),
        ("MatchBrush", "#FFE9A3", "#5C4B12"), ("CurrentMatchBrush", "#FFB13B", "#9A5B00"), ("SelectionBrush", "#4D2968C0", "#59419BFF")
    ];

    private void ApplyTheme()
    {
        foreach (var (key, light, dark) in Colors) Application.Current.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_dark ? dark : light));
        ThemeButton.Content = _dark ? "☀" : "☾";
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await OpenFilesAsync(files);
    }

    private void OnDragEnter(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var inTextBox = Keyboard.FocusedElement is TextBoxBase;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A && !inTextBox) { e.Handled = true; SelectAll_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.C or Key.Insert && !inTextBox) { e.Handled = true; Copy_Click(sender, e); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C) { e.Handled = true; CopyRaw_Click(sender, e); }
        else if (IsReadingKey(e) && FindVisualChild<DocumentView>(DocumentTabs) is { } view && view.ScrollByKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
        else if (Keyboard.Modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift) && e.Key is Key.OemPlus or Key.Add) { e.Handled = true; ZoomIn_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemMinus or Key.Subtract) { e.Handled = true; ZoomOut_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D0 or Key.NumPad0) { e.Handled = true; ZoomReset_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { e.Handled = true; ShowFind(); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) { e.Handled = true; Open_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.T) { e.Handled = true; Theme_Click(sender, e); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) { e.Handled = true; SaveAs_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.R && DocumentTabs.SelectedItem is DocumentTab reloadTab) { e.Handled = true; _ = LoadTabAsync(reloadTab); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.E) { e.Handled = true; Reveal_Click(sender, e); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.O) { e.Handled = true; await ShowOutlineAsync(); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Tab) { e.Handled = true; SelectAdjacentTab(-1); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Tab) { e.Handled = true; SelectAdjacentTab(1); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.W) { e.Handled = true; CloseAllTabs_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.W && DocumentTabs.SelectedItem is DocumentTab tab) { e.Handled = true; CloseTab(tab); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D9)
        {
            e.Handled = true;
            var index = (int)e.Key - (int)Key.D1;
            if (index < _tabs.Count) DocumentTabs.SelectedIndex = index;
        }
    }

    /// <summary>Reading keys scroll the document wherever focus is, except where the focused control needs the key itself.</summary>
    private bool IsReadingKey(KeyEventArgs e)
    {
        if (DocumentTabs.SelectedItem is not DocumentTab || OutlinePopup.IsOpen || FileContextMenu.IsOpen) return false;
        return Keyboard.FocusedElement switch
        {
            TextBoxBase => false,
            ButtonBase or System.Windows.Documents.Hyperlink => e.Key != Key.Space,
            _ => true
        };
    }

    private async Task CopyRawMarkdownAsync(DocumentTab tab)
    {
        try
        {
            var rawText = await MarkdownFileOperations.ReadAllTextAsync(tab.Path, tab.Cancellation.Token);
            if (rawText.Length == 0) Clipboard.Clear();
            else Clipboard.SetText(rawText);
            ShowToast("Raw Markdown copied");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowToast("Copy failed", failed: true);
            MessageBox.Show(this, ex.Message, "Lumen Markdown", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ShowFind()
    {
        if (DocumentTabs.SelectedItem is not DocumentTab) return;
        FindPanel.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
        // Closing the panel cleared the search but the box keeps its text, so search again.
        if (DocumentTabs.SelectedItem is DocumentTab tab && tab.SearchQuery != FindBox.Text) StartSearch();
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingFindText) StartSearch();
    }

    private async void StartSearch()
    {
        if (DocumentTabs.SelectedItem is not DocumentTab tab) return;
        _findCancellation?.Cancel();
        _findCancellation?.Dispose();
        _findCancellation = CancellationTokenSource.CreateLinkedTokenSource(tab.Cancellation.Token);
        var token = _findCancellation.Token;
        try
        {
            await Task.Delay(160, token);
            await RunSearchAsync(tab, FindBox.Text, navigateToFirst: true, token);
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunSearchAsync(DocumentTab tab, string query, bool navigateToFirst, CancellationToken token = default)
    {
        var completed = await tab.SearchAsync(query, token);
        if (!ReferenceEquals(DocumentTabs.SelectedItem, tab)) return;
        UpdateFindCount(tab);
        if (!completed) FindCountText.Text = "Unavailable";
        if (navigateToFirst) FindVisualChild<DocumentView>(DocumentTabs)?.ScrollToMatch();
    }

    private void UpdateFindCount(DocumentTab tab)
    {
        FindCountText.Text = tab.SearchQuery.Length == 0 ? string.Empty
            : tab.SearchMatchCount == 0 ? "0 results"
            : $"{tab.CurrentSearchMatch + 1:N0} of {tab.SearchMatchCount:N0}{(tab.HasMoreMatches ? "+" : "")}";
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; CloseFind(); }
        else if (e.Key == Key.Enter) { e.Handled = true; MoveFind(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); }
    }

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => MoveFind(true);
    private void FindNext_Click(object sender, RoutedEventArgs e) => MoveFind(false);
    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind();

    private void MoveFind(bool previous)
    {
        if (DocumentTabs.SelectedItem is not DocumentTab tab) return;
        tab.MoveSearch(previous);
        UpdateFindCount(tab);
        FindVisualChild<DocumentView>(DocumentTabs)?.ScrollToMatch();
    }

    private void CloseFind()
    {
        FindPanel.Visibility = Visibility.Collapsed;
        _findCancellation?.Cancel();
        // Each tab keeps its own search while the panel is open, so all of them lose their highlights with it.
        foreach (var tab in _tabs.Where(tab => tab.SearchQuery.Length > 0)) _ = tab.SearchAsync(string.Empty, tab.Cancellation.Token);
        DocumentTabs.Focus();
    }

    private async void Outline_Click(object sender, RoutedEventArgs e) => await ShowOutlineAsync();

    private async Task ShowOutlineAsync()
    {
        if (DocumentTabs.SelectedItem is not DocumentTab tab) return;
        OutlineList.ItemsSource = null;
        OutlineEmptyText.Text = "Loading headings…";
        OutlineEmptyText.Visibility = Visibility.Visible;
        OutlinePopup.IsOpen = true;
        try
        {
            var headings = await tab.GetHeadingsAsync(tab.Cancellation.Token);
            if (!ReferenceEquals(DocumentTabs.SelectedItem, tab) || !OutlinePopup.IsOpen) return;
            OutlineList.ItemsSource = headings;
            OutlineEmptyText.Text = "No headings in this document";
            OutlineEmptyText.Visibility = headings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (headings.Count == 0) return;
            // Start on the section being read, ready for the arrow keys.
            var block = tab.BlockAtLine(tab.Position.Line);
            var current = headings.LastOrDefault(heading => heading.LineIndex <= block) ?? headings[0];
            OutlineList.SelectedItem = current;
            OutlineList.UpdateLayout();
            OutlineList.ScrollIntoView(current);
            OutlineList.UpdateLayout();
            (OutlineList.ItemContainerGenerator.ContainerFromItem(current) as ListBoxItem)?.Focus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (DocumentTab.IsFileUnavailable(ex)) { OutlineEmptyText.Text = "This file can't be read right now"; }
    }

    private void OutlineList_Click(object sender, MouseButtonEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element is not ListBoxItem)
            element = VisualTreeHelper.GetParent(element);
        if (element is ListBoxItem { DataContext: HeadingItem heading }) GoToHeading(heading);
    }

    private void OutlineList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && OutlineList.SelectedItem is HeadingItem heading) { e.Handled = true; GoToHeading(heading); }
        else if (e.Key == Key.Escape) { e.Handled = true; CloseOutline(); }
    }

    private void GoToHeading(HeadingItem heading)
    {
        ScrollToLine(heading.LineIndex);
        CloseOutline();
    }

    private void CloseOutline()
    {
        OutlinePopup.IsOpen = false;
        FindVisualChild<DocumentView>(DocumentTabs)?.FocusDocument();
    }

    private void TabHeader_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || (sender as FrameworkElement)?.DataContext is not DocumentTab tab) return;
        e.Handled = true;
        CloseTab(tab);
    }

    private void SelectAdjacentTab(int direction)
    {
        if (_tabs.Count == 0) return;
        var current = Math.Max(0, DocumentTabs.SelectedIndex);
        DocumentTabs.SelectedIndex = (current + direction + _tabs.Count) % _tabs.Count;
    }

    private void ScrollToLine(int line) => FindVisualChild<DocumentView>(DocumentTabs)?.ScrollToLine(line);

    /// <summary>Asks a yes/no question; replaceable so tests never wait on a dialog.</summary>
    internal Func<string, bool> Confirm { get; set; }

    private bool ConfirmWithDialog(string question) =>
        MessageBox.Show(this, question, "Lumen Markdown", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void Tab_LinkRequested(DocumentTab tab, string target)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            var fragmentIndex = target.IndexOf('#');
            var pathPart = fragmentIndex >= 0 ? target[..fragmentIndex] : target;
            var fragment = fragmentIndex >= 0 ? target[(fragmentIndex + 1)..] : string.Empty;

            if (target.StartsWith('#'))
            {
                await NavigateToHeadingAsync(tab, fragment);
                return;
            }

            if (Uri.TryCreate(target, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" or "mailto")
            {
                Process.Start(new ProcessStartInfo(absolute.AbsoluteUri) { UseShellExecute = true });
                return;
            }

            var decodedPath = Uri.UnescapeDataString(pathPart);
            var resolved = absolute is { IsFile: true }
                ? absolute.LocalPath
                : Path.IsPathRooted(decodedPath)
                    ? Path.GetFullPath(decodedPath)
                    : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(tab.Path)!, decodedPath));
            if (MarkdownLinkPolicy.NeedsNetworkConsent(tab.Path, resolved) &&
                !Confirm($"This link points to another computer on the network:\n\n{resolved}\n\nOpening it sends your Windows sign-in to that computer. Continue?")) return;
            if (!File.Exists(resolved)) { ShowToast("Linked file not found", failed: true); return; }

            switch (MarkdownLinkPolicy.ActionFor(resolved))
            {
                case LinkedFileAction.OpenInReader:
                    await OpenFileAsync(resolved);
                    if (!string.IsNullOrEmpty(fragment) && DocumentTabs.SelectedItem is DocumentTab linkedTab)
                        await NavigateToHeadingAsync(linkedTab, fragment);
                    break;
                case LinkedFileAction.OpenWithDefaultApp:
                    Process.Start(new ProcessStartInfo(resolved) { UseShellExecute = true });
                    break;
                default:
                    if (Confirm($"This link points to a file that could run a program, so Lumen Markdown won't open it:\n\n{resolved}\n\nShow it in File Explorer instead?"))
                        RevealInExplorer(resolved);
                    break;
            }
        }
        catch { ShowToast("Could not open link", failed: true); }
    }

    private async Task NavigateToHeadingAsync(DocumentTab tab, string fragment)
    {
        var headings = await tab.GetHeadingsAsync(tab.Cancellation.Token);
        var index = MarkdownNavigation.FindHeading(headings.Select(heading => heading.Slug).ToArray(), fragment);
        if (index < 0) { ShowToast("Heading not found", failed: true); return; }
        if (!ReferenceEquals(DocumentTabs.SelectedItem, tab)) DocumentTabs.SelectedItem = tab;
        ScrollToLine(headings[index].LineIndex);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result) return result;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private async void ShowToast(string message, bool failed = false)
    {
        var generation = ++_toastGeneration;
        CopyToastText.Text = message;
        CopyToastIcon.Text = failed ? "⚠" : "✓";
        CopyToastIcon.SetResourceReference(TextBlock.ForegroundProperty, failed ? "TextBrush" : "AccentBrush");
        CopyToast.Visibility = Visibility.Visible;
        CopyToast.BeginAnimation(OpacityProperty, null);
        CopyToast.Opacity = 0;
        CopyToast.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)) { EasingFunction = new QuadraticEase() });

        await Task.Delay(1450);
        if (generation != _toastGeneration) return;

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase() };
        fade.Completed += (_, _) =>
        {
            if (generation == _toastGeneration) CopyToast.Visibility = Visibility.Collapsed;
        };
        CopyToast.BeginAnimation(OpacityProperty, fade);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// WPF's own Left and Top depend on the scale of whichever monitor the window is on, so the position goes through
    /// Windows instead. Windows also moves the window back into view if its monitor is gone.
    /// </summary>
    private void RestoreWindowBounds()
    {
        if (_session?.Bounds is not [var left, var top, var right, var bottom] || right <= left || bottom <= top) return;
        var handle = new WindowInteropHelper(this).Handle;
        const int SW_HIDE = 0; // Show() makes the window visible, or maximizes it, once it's in place.
        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>(), showCmd = SW_HIDE,
            ptMinPosition = new NativeMethods.POINT { X = -1, Y = -1 }, ptMaxPosition = new NativeMethods.POINT { X = -1, Y = -1 },
            rcNormalPosition = new NativeMethods.RECT { Left = left, Top = top, Right = right, Bottom = bottom }
        };
        NativeMethods.SetWindowPlacement(handle, ref placement);
        // Arriving on a monitor with another scale resizes the window; the second call restores the saved size.
        NativeMethods.SetWindowPlacement(handle, ref placement);
    }

    private int[]? CurrentBounds()
    {
        var placement = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
        if (!NativeMethods.GetWindowPlacement(new WindowInteropHelper(this).Handle, ref placement)) return null;
        var bounds = placement.rcNormalPosition;
        return [bounds.Left, bounds.Top, bounds.Right, bounds.Bottom];
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _findCancellation?.Cancel();
        FindPanel.Visibility = Visibility.Collapsed;
        Settings.SaveSession(new SessionState
        {
            Paths = _tabs.Select(tab => tab.Path).ToArray(),
            ActivePath = (DocumentTabs.SelectedItem as DocumentTab)?.Path,
            Positions = _tabs.ToDictionary(tab => tab.Path, tab => tab.Position, StringComparer.OrdinalIgnoreCase),
            Bounds = CurrentBounds(),
            Zoom = Zoom,
            Maximized = WindowState == WindowState.Maximized
        });
        foreach (var tab in _tabs.ToArray())
        {
            tab.PropertyChanged -= Tab_PropertyChanged;
            tab.ExternalChanged -= Tab_ExternalChanged;
            tab.LinkRequested -= Tab_LinkRequested;
            tab.CodeCopyRequested -= Tab_CodeCopyRequested;
            tab.Dispose();
        }
        _tabs.Clear();
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1_073_741_824 => $"{bytes / 1_073_741_824d:0.##} GB",
        >= 1_048_576 => $"{bytes / 1_048_576d:0.##} MB",
        >= 1024 => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B"
    };

    private static string EscapeMenuText(string value) => value.Replace("_", "__", StringComparison.Ordinal);
}
