using Platform.Maui.Terminal.Terminal;

namespace Platform.Maui.Terminal.Compositor;

/// <summary>
/// Manages keyboard focus, Tab/Shift+Tab focus cycling, pointer hover state, and pointer capture.
/// </summary>
public sealed class TerminalFocusManager
{
    public TerminalView? FocusedView { get; private set; }
    public TerminalView? HoveredView { get; private set; }
    public TerminalView? CapturedView { get; private set; }

    public void SetFocus(TerminalView? view)
    {
        if (ReferenceEquals(FocusedView, view))
            return;

        if (view is not null && (!view.IsVisible || !view.IsEnabled || !view.IsFocusable))
            return;

        var previous = FocusedView;
        FocusedView = view;

        previous?.OnFocusChanged(false);
        FocusedView?.OnFocusChanged(true);
    }

    public void FocusNext(TerminalView root, bool reverse = false)
    {
        var focusables = new List<TerminalView>();
        CollectFocusables(root, focusables);
        if (focusables.Count == 0)
            return;

        int currentIdx = FocusedView is not null ? focusables.IndexOf(FocusedView) : -1;
        int nextIdx;
        if (currentIdx < 0)
        {
            nextIdx = reverse ? focusables.Count - 1 : 0;
        }
        else if (reverse)
        {
            nextIdx = (currentIdx - 1 + focusables.Count) % focusables.Count;
        }
        else
        {
            nextIdx = (currentIdx + 1) % focusables.Count;
        }

        SetFocus(focusables[nextIdx]);
    }

    public void CapturePointer(TerminalView? view)
    {
        CapturedView = view;
    }

    public void UpdateHover(TerminalView? target, TerminalPointerEventArgs? pointer = null)
    {
        if (ReferenceEquals(HoveredView, target))
            return;

        var previousPath = GetHoverPath(HoveredView);
        var targetPath = GetHoverPath(target);
        if (HoveredView is not null)
        {
            HoveredView.IsHovered = false;
            HoveredView.Invalidate();
        }

        HoveredView = target;
        if (HoveredView is not null)
        {
            HoveredView.IsHovered = true;
            HoveredView.Invalidate();
        }

        if (pointer is not null)
        {
            foreach (var view in previousPath.Where(view => !targetPath.Contains(view)))
                view.SendPointerGesture("SendPointerExited", pointer);
            foreach (var view in targetPath.AsEnumerable().Reverse().Where(view => !previousPath.Contains(view)))
                view.SendPointerGesture("SendPointerEntered", pointer);
        }
    }

    private static List<TerminalView> GetHoverPath(TerminalView? view)
    {
        var path = new List<TerminalView>();
        while (view is not null)
        {
            path.Add(view);
            view = view.Parent;
        }
        return path;
    }

    private static void CollectFocusables(TerminalView view, List<TerminalView> result)
    {
        if (!view.IsVisible || !view.IsEnabled)
            return;

        if (view.IsFocusable)
            result.Add(view);

        foreach (var child in view.Children)
        {
            CollectFocusables(child, result);
        }
    }
}
