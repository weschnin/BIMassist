using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

/// <summary>View state for one rebuilt tree. Never keep a removed row as a restore target.</summary>
internal sealed class AvaTreeNavigation(Window owner, W.TreeView tree, Func<bool> canRestore)
{
    private ViewportSnapshot? viewport;

    private sealed record RowGeometry(object Identity, double Height);
    private sealed record ViewportSnapshot(double Vertical, double Horizontal, object? AnchorIdentity,
        double AnchorTop, RowGeometry[] Geometry);

    private bool restoreViewport, queued, reveal;
    private int commandDepth;
    private FocusReturn? focus;

    private sealed record FocusReturn(object? Identity, IInputElement? Origin, bool FromTab = false);

    internal static object Identity(W.TreeViewItem row) => row.Tag switch
    {
        CatalogTreeNode catalog => catalog.Identity,
        MappingTreeNode mapping => mapping.Identity,
        _ => throw new InvalidOperationException("Unknown AVA tree row.")
    };

    private W.TreeViewItem? Selected => tree.SelectedItem as W.TreeViewItem;
    private object? SelectedIdentity => Selected is { } row ? Identity(row) : null;

    internal void Run(Action action, IInputElement? trigger = null)
    {
        if (tree.IsVisible)
        {
            var current = Keyboard.FocusedElement;
            if (Selected != null && (ReferenceEquals(current, trigger) || tree.IsKeyboardFocusWithin))
                focus = new(SelectedIdentity, current);
        }
        commandDepth++;
        try { action(); }
        finally
        {
            commandDepth--;
            if (commandDepth == 0 && focus is { } pending && Equals(pending.Identity, SelectedIdentity)
                && canRestore() && owner.IsActive && tree.IsVisible && Selected is { } selected)
            {
                focus = null;
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(tree), selected);
                Keyboard.Focus(selected);
                selected.Focus();
            }
            Queue();
        }
    }

    internal object[] BeforeRebuild()
    {
        CaptureViewport();
        if (focus == null && tree.IsKeyboardFocusWithin)
            focus = new(SelectedIdentity, Keyboard.FocusedElement);

        var path = new List<object>();
        for (var row = Selected; row != null; row = W.ItemsControl.ItemsControlFromItemContainer(row) as W.TreeViewItem)
            path.Add(Identity(row));
        return path.ToArray();
    }

    internal void AfterRebuild(object[] previous, bool allowAncestor)
    {
        var row = Find(previous.FirstOrDefault());
        if (row == null && allowAncestor)
            row = previous.Skip(1).Select(Find).FirstOrDefault(candidate => candidate != null);
        if (row != null)
        {
            ExpandPath(row);
            row.IsSelected = true;
        }
        if (focus is { } pending && Equals(pending.Identity, previous.FirstOrDefault()))
            focus = pending with { Identity = SelectedIdentity };
        Queue();
    }

    internal void Reveal(W.TreeViewItem row)
    {
        ExpandPath(row);
        row.IsSelected = true;
        focus = new(Identity(row), focus?.Origin, FromTab: true);
        reveal = true;
        Queue();
    }

    internal void Deactivating()
    {
        if (!tree.IsVisible) return;
        CaptureViewport();
        if (focus == null && FocusManager.GetFocusedElement(owner) is W.TreeViewItem row && ReferenceEquals(row, Selected))
            focus = new(Identity(row), row);
    }

    internal void Queue()
    {
        if (queued || commandDepth != 0 || (!restoreViewport && focus == null && !reveal)) return;
        queued = true;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(Restore));
    }

    internal void Reset()
    {
        viewport = null;

        restoreViewport = reveal = false;
        focus = null;
    }

    private void CaptureViewport()
    {
        // Refreshes or deactivation during one command may observe an intermediate layout.
        if (restoreViewport || !tree.IsVisible || EditorUi.TreeScroller(tree) is not { } scroll) return;
        var presenter = Presenters(tree).FirstOrDefault();
        W.TreeViewItem? anchorRow = null;
        double anchorTop = 0;
        if (presenter != null)
        {
            var visible = Rows(tree)
                .Select(row => (Row: row, Header: row.Header as FrameworkElement))
                .Where(item => item.Header != null && PresentationSource.FromVisual(item.Header) != null)
                .Select(item => (Row: item.Row, Header: item.Header!, Top: item.Header!.TranslatePoint(new System.Windows.Point(), presenter).Y))
                .Where(item => item.Top + item.Header.ActualHeight > 0 && item.Top < presenter.ActualHeight)
                .OrderBy(item => item.Top)
                .FirstOrDefault();
            anchorRow = visible.Row;
            if (anchorRow != null) anchorTop = visible.Top;
            if (Selected is { Header: FrameworkElement selectedHeader } selected
                && PresentationSource.FromVisual(selectedHeader) != null)
            {
                double selectedTop = selectedHeader.TranslatePoint(new System.Windows.Point(), presenter).Y;
                if (selectedTop >= 0 && selectedTop + selectedHeader.ActualHeight <= presenter.ActualHeight)
                {
                    anchorRow = selected;
                    anchorTop = selectedTop;
                }
            }
        }
        var geometry = Rows(tree).Select(row => new RowGeometry(Identity(row), row.ActualHeight)).ToArray();
        viewport = new(scroll.VerticalOffset, scroll.HorizontalOffset,
            anchorRow == null ? null : Identity(anchorRow), anchorTop, geometry);
        restoreViewport = true;
    }

    private void Restore()
    {
        queued = false;
        if (commandDepth != 0 || !canRestore() || !owner.IsActive || !tree.IsVisible) return;
        var selected = Selected;
        bool focusSelected = focus is { } pending && Equals(pending.Identity, SelectedIdentity) && CanFocus(pending, selected);
        bool revealSelected = reveal && focus is { } request && Equals(request.Identity, SelectedIdentity);
        var offsets = restoreViewport && !revealSelected ? viewport : null;
        focus = null;
        restoreViewport = reveal = false;
        if (revealSelected && selected != null)
            EditorUi.RevealTreeRow(tree, selected, focusSelected);
        else if (focusSelected && !ReferenceEquals(Keyboard.FocusedElement, selected))
        {
            if (selected == null) tree.Focus();
            else if (PresentationSource.FromVisual(selected) != null) selected.Focus();
            else EditorUi.RevealTreeRow(tree, selected);
        }
        if (offsets is { } position)
        {
            // ContextIdle lets WPF attach the tree and measure the rebuilt items first.
            tree.UpdateLayout();
            if (EditorUi.TreeScroller(tree) is { } scroll)
            {
                if (position.AnchorIdentity is { } anchorIdentity
                    && Find(anchorIdentity) is { } anchor && Presenters(tree).FirstOrDefault() is { } presenter)
                {
                    ExpandPath(anchor);
                    anchor.BringIntoView();
                    tree.UpdateLayout();
                    double currentTop = ((FrameworkElement)anchor.Header).TranslatePoint(new System.Windows.Point(), presenter).Y;
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + currentTop - position.AnchorTop);
                }
                else
                    scroll.ScrollToVerticalOffset(position.Vertical);
                scroll.ScrollToHorizontalOffset(position.Horizontal);
                owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (!canRestore() || !owner.IsActive || !tree.IsVisible || Selected is not { Header: FrameworkElement selectedHeader } selectedRow
                        || Presenters(tree).FirstOrDefault() is not { } visibleArea) return;
                    double top = selectedHeader.TranslatePoint(new System.Windows.Point(), visibleArea).Y;
                    double bottom = top + selectedHeader.ActualHeight;
                    if (top < 0 || bottom > visibleArea.ActualHeight)
                    {
                        EditorUi.RevealTreeRow(tree, selectedRow, focus: false);
                        tree.UpdateLayout();
                        if (Equals(position.AnchorIdentity, Identity(selectedRow))
                            && EditorUi.TreeScroller(tree) is { } currentScroll)
                        {
                            double restoredTop = selectedHeader.TranslatePoint(new System.Windows.Point(), visibleArea).Y;
                            double maxTop = Math.Max(0, visibleArea.ActualHeight - selectedHeader.ActualHeight);
                            double desiredTop = Math.Clamp(position.AnchorTop, 0, maxTop);
                            currentScroll.ScrollToVerticalOffset(currentScroll.VerticalOffset + restoredTop - desiredTop);
                            tree.UpdateLayout();
                        }
                    }
                }));
            }
        }
    }

    private bool CanFocus(FocusReturn request, W.TreeViewItem? row)
    {
        var current = Keyboard.FocusedElement;
        return current == null || ReferenceEquals(current, owner) || ReferenceEquals(current, tree)
            || ReferenceEquals(current, row) || ReferenceEquals(current, request.Origin)
            || request.FromTab && current is W.TabItem && Window.GetWindow((DependencyObject)current) == owner;
    }

    private bool GeometryMatches(RowGeometry[] previous)
    {
        var current = Rows(tree).Select(row => new RowGeometry(Identity(row), row.ActualHeight)).ToArray();
        return previous.Length == current.Length && previous.Zip(current).All(pair =>
            Equals(pair.First.Identity, pair.Second.Identity) && Math.Abs(pair.First.Height - pair.Second.Height) < .5);
    }

    private static IEnumerable<W.ScrollContentPresenter> Presenters(DependencyObject root)
    {
        if (root is W.ScrollContentPresenter presenter) yield return presenter;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var nested in Presenters(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return nested;
    }

    private W.TreeViewItem? Find(object? identity) => identity == null ? null : Rows(tree).FirstOrDefault(row => Equals(Identity(row), identity));

    internal static void Reconcile<T>(W.ItemsControl parent, IReadOnlyList<T> models,
        Func<T, object> identity, Func<W.TreeViewItem, T, bool> matches,
        Func<T, W.TreeViewItem> create, Action<W.TreeViewItem, T> update,
        Func<T, IReadOnlyList<T>> children)
    {
        for (int index = 0; index < models.Count; index++)
        {
            var model = models[index];
            W.TreeViewItem? row = index < parent.Items.Count && parent.Items[index] is W.TreeViewItem atIndex
                && matches(atIndex, model) ? atIndex : null;
            if (row == null)
            {
                int found = -1;
                for (int i = index + 1; i < parent.Items.Count; i++)
                    if (parent.Items[i] is W.TreeViewItem candidate && matches(candidate, model)) { found = i; break; }
                if (found >= 0)
                {
                    row = (W.TreeViewItem)parent.Items[found];
                    parent.Items.RemoveAt(found);
                    parent.Items.Insert(index, row);
                }
                else
                {
                    row = create(model);
                    parent.Items.Insert(index, row);
                }
            }
            update(row, model);
            Reconcile(row, children(model), identity, matches, create, update, children);
        }
        while (parent.Items.Count > models.Count) parent.Items.RemoveAt(parent.Items.Count - 1);
    }

    internal static IEnumerable<W.TreeViewItem> Rows(W.ItemsControl parent)
    {
        foreach (var row in parent.Items.OfType<W.TreeViewItem>())
        {
            yield return row;
            foreach (var child in Rows(row)) yield return child;
        }
    }

    private static void ExpandPath(W.TreeViewItem row)
    {
        for (var parent = W.ItemsControl.ItemsControlFromItemContainer(row) as W.TreeViewItem;
             parent != null; parent = W.ItemsControl.ItemsControlFromItemContainer(parent) as W.TreeViewItem)
            parent.IsExpanded = true;
    }
}
