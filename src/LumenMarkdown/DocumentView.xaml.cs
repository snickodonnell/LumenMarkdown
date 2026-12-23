using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LumenMarkdown;

public partial class DocumentView : UserControl
{
    private ScrollViewer? _scrollViewer;
    private DocumentTab? _tab;
    private int _restoreGeneration;
    private bool _restoring;

    public DocumentView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += (_, _) => Track(null);
        DataContextChanged += (_, _) =>
        {
            Track(DataContext as DocumentTab);
            PublishViewportWidth();
            RestoreOffset();
        };
    }

    /// <summary>
    /// Scrolls to a block. Headings go to the top of the window; search matches (<paramref name="onlyIfHidden"/>) leave
    /// the page still when already visible, and otherwise land a third of the way down with some context above.
    /// </summary>
    public void ScrollToLine(int index, bool onlyIfHidden)
    {
        _scrollViewer ??= FindVisualChild<ScrollViewer>(LinesList);
        if (_scrollViewer is null || index < 0 || index >= LinesList.Items.Count) return;
        var generation = ++_restoreGeneration; // A jump replaces any pending scroll restoration.
        _restoring = false;
        if (onlyIfHidden && TopOf(index) is { } top && top >= 0 && top + 24 <= _scrollViewer.ViewportHeight) return;

        var horizontalOffset = _scrollViewer.HorizontalOffset;
        var target = onlyIfHidden ? _scrollViewer.ViewportHeight / 3 : 8;
        LinesList.ScrollIntoView(LinesList.Items[index]);
        Dispatcher.BeginInvoke(() => AlignLine(index, target, horizontalOffset, generation, attempts: 5), DispatcherPriority.Loaded);
    }

    /// <summary>Unseen blocks only have estimated heights, so the position is corrected as real ones are laid out.</summary>
    private void AlignLine(int index, double target, double horizontalOffset, int generation, int attempts)
    {
        if (generation != _restoreGeneration || _scrollViewer is null || index >= LinesList.Items.Count) return;
        if (TopOf(index) is { } top)
        {
            if (Math.Abs(top - target) < 1) return;
            _scrollViewer.ScrollToVerticalOffset(_scrollViewer.VerticalOffset + top - target);
        }
        else LinesList.ScrollIntoView(LinesList.Items[index]);
        _scrollViewer.ScrollToHorizontalOffset(horizontalOffset);
        if (attempts > 0)
            Dispatcher.BeginInvoke(() => AlignLine(index, target, horizontalOffset, generation, attempts - 1), DispatcherPriority.Loaded);
    }

    private double? TopOf(int index) =>
        LinesList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { IsVisible: true } item && item.IsDescendantOf(_scrollViewer)
            ? item.TranslatePoint(new Point(), _scrollViewer).Y
            : null;

    /// <summary>Scrolls for the usual reading keys. Returns false when the key isn't one of them.</summary>
    public bool ScrollByKey(Key key, ModifierKeys modifiers)
    {
        _scrollViewer ??= FindVisualChild<ScrollViewer>(LinesList);
        if (_scrollViewer is null) return false;
        const double line = 48;
        var page = Math.Max(line, _scrollViewer.ViewportHeight - line);
        double? offset = (key, modifiers) switch
        {
            (Key.Down, ModifierKeys.None) => _scrollViewer.VerticalOffset + line,
            (Key.Up, ModifierKeys.None) => _scrollViewer.VerticalOffset - line,
            (Key.PageDown, ModifierKeys.None) or (Key.Space, ModifierKeys.None) => _scrollViewer.VerticalOffset + page,
            (Key.PageUp, ModifierKeys.None) or (Key.Space, ModifierKeys.Shift) => _scrollViewer.VerticalOffset - page,
            (Key.Home, ModifierKeys.None or ModifierKeys.Control) => 0,
            (Key.End, ModifierKeys.None or ModifierKeys.Control) => double.MaxValue,
            _ => null
        };
        if (offset is not { } value) return false;
        _restoreGeneration++;
        _restoring = false;
        if (value == double.MaxValue) _scrollViewer.ScrollToEnd();
        else _scrollViewer.ScrollToVerticalOffset(Math.Max(0, value));
        return true;
    }

    /// <summary>Lines aren't focusable, so a click would otherwise leave the keyboard wherever it was, such as the find box.</summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        LinesList.Focus();
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => (DataContext as DocumentTab)?.RequestReload();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Track(DataContext as DocumentTab);
        _scrollViewer ??= FindVisualChild<ScrollViewer>(LinesList);
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= ScrollViewer_ScrollChanged;
            _scrollViewer.ScrollChanged += ScrollViewer_ScrollChanged;
        }
        PublishViewportWidth();
        RestoreOffset();
    }

    private void Track(DocumentTab? tab)
    {
        if (ReferenceEquals(tab, _tab)) return;
        if (_tab is not null) _tab.PropertyChanged -= Tab_PropertyChanged;
        _tab = tab;
        if (_tab is not null) _tab.PropertyChanged += Tab_PropertyChanged;
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A reload swaps the line list, which would otherwise reset the reader to the top.
        if (e.PropertyName == nameof(DocumentTab.Lines)) RestoreOffset();
    }

    private void RestoreOffset()
    {
        if (!IsLoaded || DataContext is not DocumentTab tab) return;
        var target = tab.ScrollOffset;
        var generation = ++_restoreGeneration;
        _restoring = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (generation != _restoreGeneration) return;
            _scrollViewer ??= FindVisualChild<ScrollViewer>(LinesList);
            if (ReferenceEquals(DataContext, tab)) _scrollViewer?.ScrollToVerticalOffset(target);
            Dispatcher.BeginInvoke(() => { if (generation == _restoreGeneration) _restoring = false; }, DispatcherPriority.ContextIdle);
        }, DispatcherPriority.Loaded);
    }

    private void ScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0) PublishViewportWidth();
        // Ignore the transient offsets produced while a tab switch or reload rebuilds the list.
        if (!_restoring && DataContext is DocumentTab tab) tab.ScrollOffset = e.VerticalOffset;
    }

    private void PublishViewportWidth()
    {
        _scrollViewer ??= FindVisualChild<ScrollViewer>(LinesList);
        if (_scrollViewer is not null && DataContext is DocumentTab tab && _scrollViewer.ViewportWidth > 0)
            tab.ViewportWidth = _scrollViewer.ViewportWidth;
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
}
