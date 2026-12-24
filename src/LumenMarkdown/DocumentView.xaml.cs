using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LumenMarkdown.Core;

namespace LumenMarkdown;

public partial class DocumentView : UserControl
{
    private readonly DispatcherTimer _autoScroll = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
    private ScrollViewer? _scrollViewer;
    private ScrollContentPresenter? _page;
    private DocumentTab? _tab;
    private int _scrollGeneration;
    private bool _restoring;
    private TextPosition _anchor;

    public DocumentView()
    {
        InitializeComponent();
        _autoScroll.Tick += (_, _) => AutoScroll();
        Loaded += OnLoaded;
        Unloaded += (_, _) => Track(null);
        DataContextChanged += (_, _) =>
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            Track(DataContext as DocumentTab);
            PublishViewportWidth();
            RestorePosition();
        };
    }

    /// <summary>Scrolls a block, such as a heading, to the top of the window.</summary>
    public void ScrollToLine(int index)
    {
        if (Scroller is null || index < 0 || index >= LinesList.Items.Count) return;
        _restoring = false;
        StartAligning(index, target: 0, toMatch: false);
    }

    /// <summary>
    /// Brings the current search match into view. The page stays still when the match is already visible, and otherwise
    /// it lands a third of the way down with some context above.
    /// </summary>
    public void ScrollToMatch()
    {
        if (Scroller is not { } scroller || _tab?.CurrentMatch is not { } match || match.Block >= LinesList.Items.Count) return;
        _restoring = false;
        LinesList.UpdateLayout();
        if (MatchBounds(match.Block) is { } bounds && bounds.Top >= 0 && bounds.Bottom <= scroller.ViewportHeight &&
            bounds.Left >= 0 && bounds.Right <= scroller.ViewportWidth)
        {
            _scrollGeneration++; // Cancels any jump still in progress.
            return;
        }
        StartAligning(match.Block, target: scroller.ViewportHeight / 3, toMatch: true);
    }

    private ScrollViewer? Scroller => _scrollViewer ??= FindVisualChild<ScrollViewer>(LinesList);

    /// <summary>The area blocks are visible in. Positions are measured from here, because the scroll viewer adds padding around it.</summary>
    private ScrollContentPresenter Page => _page ??= FindVisualChild<ScrollContentPresenter>(Scroller!)!;

    private void StartAligning(int index, double target, bool toMatch, Action? finished = null)
    {
        var generation = ++_scrollGeneration; // A jump replaces any scrolling that hasn't finished.
        var horizontalOffset = Scroller!.HorizontalOffset;
        LinesList.ScrollIntoView(LinesList.Items[index]);
        Dispatcher.BeginInvoke(() => Align(index, target, toMatch, horizontalOffset, generation, attempts: 5, finished), DispatcherPriority.Loaded);
    }

    /// <summary>Unseen blocks only have estimated heights, so the position is corrected as real ones are laid out.</summary>
    private void Align(int index, double target, bool toMatch, double horizontalOffset, int generation, int attempts, Action? finished)
    {
        if (generation != _scrollGeneration || Scroller is not { } scroller || index >= LinesList.Items.Count) return;
        var match = toMatch ? MatchBounds(index) : null;
        if ((match?.Top ?? TopOf(index)) is { } top)
        {
            if (Math.Abs(top - target) < 1) attempts = 0;
            else scroller.ScrollToVerticalOffset(scroller.VerticalOffset + top - target);
        }
        else LinesList.ScrollIntoView(LinesList.Items[index]);

        // Long code lines and wide tables can put a match beyond the side of the window.
        if (match is { } bounds)
        {
            var left = bounds.Left + scroller.HorizontalOffset;
            if (left < horizontalOffset || left + bounds.Width > horizontalOffset + scroller.ViewportWidth)
                horizontalOffset = Math.Max(0, left - scroller.ViewportWidth / 3);
        }
        scroller.ScrollToHorizontalOffset(horizontalOffset);
        if (attempts > 0)
            Dispatcher.BeginInvoke(() => Align(index, target, toMatch, horizontalOffset, generation, attempts - 1, finished), DispatcherPriority.Loaded);
        else finished?.Invoke();
    }

    private double? TopOf(int index) =>
        LinesList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { IsVisible: true } item && item.IsDescendantOf(Page)
            ? item.TranslatePoint(new Point(), Page).Y
            : null;

    private Rect? MatchBounds(int index) =>
        VisibleBlocks().FirstOrDefault(block => block.Item!.Index == index) is { } view && view.CurrentMatchBounds() is { } bounds
            ? view.TransformToAncestor(Page).TransformBounds(bounds)
            : null;

    /// <summary>Blocks that are laid out, whether on screen or just beyond it, in document order.</summary>
    private List<MarkdownBlockView> VisibleBlocks()
    {
        var blocks = new List<MarkdownBlockView>();
        if (Scroller is null || FindVisualChild<VirtualizingStackPanel>(LinesList) is not { } panel) return blocks;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(panel); i++)
            if (FindVisualChild<MarkdownBlockView>(VisualTreeHelper.GetChild(panel, i)) is { IsVisible: true, Item: not null } block)
                blocks.Add(block);
        blocks.Sort((a, b) => a.Item!.Index.CompareTo(b.Item!.Index));
        return blocks;
    }

    /// <summary>Scrolls for the usual reading keys. Returns false when the key isn't one of them.</summary>
    public bool ScrollByKey(Key key, ModifierKeys modifiers)
    {
        if (Scroller is not { } scroller) return false;
        const double line = 48;
        var page = Math.Max(line, scroller.ViewportHeight - line);
        double? offset = (key, modifiers) switch
        {
            (Key.Down, ModifierKeys.None) => scroller.VerticalOffset + line,
            (Key.Up, ModifierKeys.None) => scroller.VerticalOffset - line,
            (Key.PageDown, ModifierKeys.None) or (Key.Space, ModifierKeys.None) => scroller.VerticalOffset + page,
            (Key.PageUp, ModifierKeys.None) or (Key.Space, ModifierKeys.Shift) => scroller.VerticalOffset - page,
            (Key.Home, ModifierKeys.None or ModifierKeys.Control) => 0,
            (Key.End, ModifierKeys.None or ModifierKeys.Control) => double.MaxValue,
            _ => null
        };
        if (offset is not { } value) return false;
        _scrollGeneration++;
        _restoring = false;
        if (value == double.MaxValue) scroller.ScrollToEnd();
        else scroller.ScrollToVerticalOffset(Math.Max(0, value));
        return true;
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        // Lines aren't focusable, so a click would otherwise leave the keyboard wherever it was, such as the find box.
        LinesList.Focus();
        if (e.ChangedButton != MouseButton.Left || !IsText(e.OriginalSource as DependencyObject)) return;
        BeginSelection(e.GetPosition(LinesList), e.ClickCount, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        // Two and three clicks select a word and a block; only a single click starts a drag.
        if (e.ClickCount == 1) CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        var point = e.GetPosition(LinesList);
        ExtendSelection(point);
        _autoScroll.IsEnabled = point.Y < 0 || point.Y > LinesList.ActualHeight || point.X < 0 || point.X > LinesList.ActualWidth;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _autoScroll.Stop();
    }

    /// <summary>Links, scroll bars and the banner keep their own mouse behavior.</summary>
    internal bool IsText(DependencyObject? source)
    {
        for (; source is not null; source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is Hyperlink or ScrollBar) return false;
            if (ReferenceEquals(source, LinesList)) return true;
        }
        return false;
    }

    /// <param name="point">Relative to the document area.</param>
    internal void BeginSelection(Point point, int clicks, bool extend)
    {
        if (_tab is null || PositionAt(point) is not { } position) return;
        if (extend && _tab.Selection is not null)
        {
            _tab.Select(_anchor, position);
            return;
        }
        _anchor = position;
        if (clicks < 2)
        {
            _tab.Select(position, position);
            return;
        }
        if (LinesList.Items[position.Block] is not DocumentLineItem item) return;
        var text = MarkdownDisplay.Text(item.ReadLine(), item.Source.References);
        var (start, end) = clicks == 2 ? MarkdownSelection.WordAt(text, position.Offset) : (0, text.Length);
        _anchor = position with { Offset = start };
        _tab.Select(_anchor, position with { Offset = end });
    }

    internal void ExtendSelection(Point point)
    {
        if (_tab is not null && PositionAt(point) is { } position) _tab.Select(_anchor, position);
    }

    private TextPosition? PositionAt(Point point)
    {
        if (Scroller is null) return null;
        point = LinesList.TranslatePoint(point, Page);
        point.Y = Math.Clamp(point.Y, 0, Page.ActualHeight);
        MarkdownBlockView? nearest = null;
        foreach (var block in VisibleBlocks())
        {
            // Margins between blocks belong to the block above them.
            if (nearest is not null && block.TranslatePoint(new Point(), Page).Y > point.Y) break;
            nearest = block;
        }
        return nearest is null ? null : new TextPosition(nearest.Item!.Index, nearest.OffsetAt(Page.TranslatePoint(point, nearest)));
    }

    private void AutoScroll()
    {
        if (!IsMouseCaptured || Scroller is not { } scroller)
        {
            _autoScroll.Stop();
            return;
        }
        var point = Mouse.GetPosition(LinesList);
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + Overshoot(point.Y, LinesList.ActualHeight));
        scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset + Overshoot(point.X, LinesList.ActualWidth));
        LinesList.UpdateLayout();
        ExtendSelection(point);

        // The further outside the pointer is, the faster the document scrolls.
        static double Overshoot(double value, double size) => Math.Clamp(value < 0 ? value : Math.Max(0, value - size), -120, 120) / 2;
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => (DataContext as DocumentTab)?.RequestReload();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Track(DataContext as DocumentTab);
        if (Scroller is { } scroller)
        {
            scroller.ScrollChanged -= ScrollViewer_ScrollChanged;
            scroller.ScrollChanged += ScrollViewer_ScrollChanged;
        }
        if (Window.GetWindow(this) is MainWindow window) SetZoom(window.Zoom);
        PublishViewportWidth();
    }

    /// <summary>Scales the document, keeping the reader's place. Text wraps again to fit the window.</summary>
    public void SetZoom(double zoom)
    {
        LinesList.LayoutTransform = new ScaleTransform(zoom, zoom);
        RestorePosition();
    }

    public void FocusDocument() => LinesList.Focus();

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
        if (e.PropertyName == nameof(DocumentTab.Lines)) RestorePosition();
    }

    private void RestorePosition()
    {
        if (!IsLoaded || DataContext is not DocumentTab tab) return;
        var generation = ++_scrollGeneration;
        _restoring = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (generation != _scrollGeneration || !ReferenceEquals(DataContext, tab) || Scroller is null) return;
            if (tab.Lines is not { Count: > 0 }) return; // Runs again once the file is loaded.
            if (tab.Position.Line <= 0 && tab.Position.Top >= 0)
            {
                Scroller.ScrollToVerticalOffset(0);
                Finish();
            }
            else StartAligning(tab.BlockAtLine(tab.Position.Line), tab.Position.Top, toMatch: false, Finish);
        }, DispatcherPriority.Loaded);

        void Finish()
        {
            var finished = _scrollGeneration;
            Dispatcher.BeginInvoke(() => { if (finished == _scrollGeneration) _restoring = false; }, DispatcherPriority.ContextIdle);
        }
    }

    private void ScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0) PublishViewportWidth();
        // Ignore the transient offsets produced while a tab switch or reload rebuilds the list.
        if (_restoring || _tab?.Lines is null || Scroller is null) return;
        foreach (var block in VisibleBlocks())
        {
            var top = block.TranslatePoint(new Point(0, -block.Margin.Top), Page).Y;
            if (top + block.Margin.Top + block.ActualHeight <= 0) continue;
            _tab.Position = new ReadingPosition(_tab.LineAt(block.Item!.Index), top);
            break;
        }
    }

    private void PublishViewportWidth()
    {
        if (Scroller is { ViewportWidth: > 0 } scroller && DataContext is DocumentTab tab) tab.ViewportWidth = scroller.ViewportWidth;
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
