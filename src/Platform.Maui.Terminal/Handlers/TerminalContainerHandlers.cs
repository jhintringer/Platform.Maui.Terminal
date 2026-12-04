using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;
using ILayout = Microsoft.Maui.ILayout;

namespace Platform.Maui.Terminal.Handlers;

public sealed class TerminalApplicationHandler : ElementHandler<IApplication, object>
{
    public static IPropertyMapper<IApplication, TerminalApplicationHandler> Mapper =
        new PropertyMapper<IApplication, TerminalApplicationHandler>(ElementMapper);

    public TerminalApplicationHandler() : base(Mapper)
    {
    }

    protected override object CreatePlatformElement() => new();
}

public sealed class TerminalWindowView : TerminalView
{
}

public sealed class TerminalWindowHandler : ElementHandler<IWindow, TerminalWindowView>
{
    public static IPropertyMapper<IWindow, TerminalWindowHandler> Mapper =
        new PropertyMapper<IWindow, TerminalWindowHandler>(ElementMapper)
        {
            [nameof(IWindow.Content)] = MapContent,
            [nameof(IWindow.Title)] = MapTitle
        };

    public TerminalWindowHandler() : base(Mapper)
    {
    }

    protected override TerminalWindowView CreatePlatformElement() => new();

    protected override void ConnectHandler(TerminalWindowView platformView)
    {
        base.ConnectHandler(platformView);
        if (VirtualView is Window window)
        {
            window.ModalPushed += OnModalChanged;
            window.ModalPopped += OnModalChanged;
            window.PropertyChanged += OnWindowPropertyChanged;
        }
    }

    protected override void DisconnectHandler(TerminalWindowView platformView)
    {
        if (VirtualView is Window window)
        {
            window.ModalPushed -= OnModalChanged;
            window.ModalPopped -= OnModalChanged;
            window.PropertyChanged -= OnWindowPropertyChanged;
        }
        base.DisconnectHandler(platformView);
    }

    private void OnWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Window.Page))
            UpdateRootPage();
    }

    private void OnModalChanged(object? sender, ModalEventArgs e) => UpdateRootPage();

    public static void MapContent(TerminalWindowHandler handler, IWindow window) =>
        handler.UpdateRootPage();

    public static void MapTitle(TerminalWindowHandler handler, IWindow window)
    {
        if (window.Content is Shell shell && !string.IsNullOrWhiteSpace(shell.Title))
        {
            Platform.TerminalMauiApplication.Current?.ConsoleDriver.SetWindowTitle(shell.Title);
        }
        else if (!string.IsNullOrWhiteSpace(window.Title))
        {
            Platform.TerminalMauiApplication.Current?.ConsoleDriver.SetWindowTitle(window.Title);
        }
        handler.PlatformView.Invalidate();
    }

    private void UpdateRootPage()
    {
        if (MauiContext is null)
            return;

        PlatformView.ClearChildren();

        IView? activeContent = VirtualView.Content;
        if (VirtualView is Window w && w.Navigation.ModalStack.Count > 0)
        {
            activeContent = w.Navigation.ModalStack[^1];
        }

        if (activeContent is not null)
        {
            var handler = activeContent.ToHandler(MauiContext);
            if (handler.PlatformView is TerminalView childView)
            {
                PlatformView.AddChild(childView);
            }
        }

        PlatformView.InvalidateLayout();
    }
}

public sealed class TerminalPageView : TerminalView
{
    public string? Title { get; set; }
    public Thickness Padding { get; set; }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double padH = Padding.HorizontalThickness;
        double padV = Padding.VerticalThickness;
        double availW = Math.Max(0, widthConstraint - padH);
        double availH = Math.Max(0, heightConstraint - padV);

        var s = base.MeasureContent(availW, availH);
        return new Size(s.Width + padH, s.Height + padV);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        var padded = new Rect(
            Padding.Left,
            Padding.Top,
            Math.Max(0, contentBounds.Width - Padding.HorizontalThickness),
            Math.Max(0, contentBounds.Height - Padding.VerticalThickness));

        foreach (var child in Children)
        {
            ArrangeChild(child, padded);
        }
    }
}

public class TerminalPageHandler : TerminalViewHandler<IContentView, TerminalPageView>
{
    public static IPropertyMapper<IContentView, TerminalPageHandler> Mapper =
        new PropertyMapper<IContentView, TerminalPageHandler>(BaseTerminalViewMapper)
        {
            [nameof(IContentView.Content)] = MapContent,
            [nameof(IPadding.Padding)] = MapPadding,
            [nameof(ITitledElement.Title)] = MapTitle
        };

    public TerminalPageHandler() : base(Mapper)
    {
    }

    protected override TerminalPageView CreatePlatformView() => new();

    public static void MapContent(TerminalPageHandler handler, IContentView page)
    {
        if (handler.MauiContext is null)
            return;

        handler.PlatformView.ClearChildren();
        if (page.PresentedContent is IView content)
        {
            var childHandler = content.ToHandler(handler.MauiContext);
            if (childHandler.PlatformView is TerminalView childView)
            {
                handler.PlatformView.AddChild(childView);
            }
        }
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapPadding(TerminalPageHandler handler, IContentView page)
    {
        if (page is IPaddingElement padded)
        {
            handler.PlatformView.Padding = padded.Padding;
            handler.PlatformView.InvalidateLayout();
        }
    }

    public static void MapTitle(TerminalPageHandler handler, IContentView page)
    {
        if (page is ITitledElement titled)
        {
            handler.PlatformView.Title = titled.Title;
            handler.PlatformView.Invalidate();
        }
    }
}

/// <summary>
/// Interactive TabbedPage / Shell container view that renders a top tab bar in the terminal
/// and switches between child pages via mouse click or keyboard shortcuts (Alt+1..9).
/// </summary>
public sealed class TerminalTabbedView : TerminalView
{
    private const float TabBarHeight = 42f;
    private readonly List<(string Title, TerminalView View, Page MauiPage)> _tabs = [];
    private int _selectedIndex;
    private int _hoveredTabIndex = -1;

    public Action<int>? OnTabSelected { get; set; }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = _tabs.Count > 0 ? Math.Clamp(value, 0, _tabs.Count - 1) : 0;
            if (_selectedIndex != clamped)
            {
                _selectedIndex = clamped;
                SyncActiveTabChild();
                InvalidateLayout();
            }
        }
    }

    public void SetTabs(IReadOnlyList<(string Title, TerminalView View, Page MauiPage)> tabs, int selectedIdx)
    {
        _tabs.Clear();
        _tabs.AddRange(tabs);
        _selectedIndex = _tabs.Count > 0 ? Math.Clamp(selectedIdx, 0, _tabs.Count - 1) : 0;
        SyncActiveTabChild();
        InvalidateLayout();
    }

    private void SyncActiveTabChild()
    {
        ClearChildren();
        if (_selectedIndex >= 0 && _selectedIndex < _tabs.Count)
        {
            AddChild(_tabs[_selectedIndex].View);
        }
    }

    public override bool HandlesInput => true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double childH = Math.Max(0, heightConstraint - TabBarHeight);
        var childSize = base.MeasureContent(widthConstraint, childH);
        return new Size(widthConstraint, childSize.Height + TabBarHeight);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        var pageBounds = new Rect(
            0,
            TabBarHeight,
            contentBounds.Width,
            Math.Max(0, contentBounds.Height - TabBarHeight));

        foreach (var child in Children)
        {
            ArrangeChild(child, pageBounds);
        }
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        if (!IsHovered && _hoveredTabIndex != -1)
        {
            _hoveredTabIndex = -1;
        }

        using var barPaint = new SKPaint { Color = new SKColor(30, 41, 59), IsAntialias = true };
        canvas.DrawRect(new SKRect(0, 0, bounds.Width, TabBarHeight), barPaint);

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(51, 65, 85),
            StrokeWidth = 1f,
            IsAntialias = true
        };
        canvas.DrawLine(0, TabBarHeight - 1, bounds.Width, TabBarHeight - 1, borderPaint);

        if (_tabs.Count == 0)
            return;

        float tabWidth = Math.Min(220f, Math.Max(110f, bounds.Width / _tabs.Count));
        using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 14f);

        for (int i = 0; i < _tabs.Count; i++)
        {
            float left = i * tabWidth;
            var tabRect = new SKRect(left + 4, 5, left + tabWidth - 4, TabBarHeight - 4);
            bool isSelected = i == _selectedIndex;
            bool isHovered = IsHovered && i == _hoveredTabIndex;

            if (isSelected || isHovered)
            {
                using var pillPaint = new SKPaint
                {
                    Color = isSelected ? new SKColor(99, 102, 241) : new SKColor(51, 65, 85),
                    IsAntialias = true
                };
                canvas.DrawRoundRect(tabRect, 6f, 6f, pillPaint);
            }

            using var textPaint = new SKPaint
            {
                Color = isSelected ? SKColors.White : new SKColor(203, 213, 225),
                IsAntialias = true
            };

            string label = $"{i + 1}. {_tabs[i].Title}";
            canvas.DrawText(
                label,
                tabRect.MidX,
                tabRect.MidY + 5f,
                SKTextAlign.Center,
                font,
                textPaint);
        }
    }

    public override TerminalView? HitTest(float screenX, float screenY)
    {
        if (!IsVisible || !ScreenBounds.Contains(screenX, screenY))
            return null;

        float localY = screenY - ScreenBounds.Top;
        if (localY <= TabBarHeight)
            return this;

        return base.HitTest(screenX, screenY);
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (e.PixelY <= TabBarHeight && _tabs.Count > 0)
        {
            float tabWidth = Math.Min(220f, Math.Max(110f, Frame.Width / _tabs.Count));
            int idx = (int)(e.PixelX / tabWidth);
            if (idx >= 0 && idx < _tabs.Count)
            {
                bool hoverChanged = _hoveredTabIndex != idx;
                _hoveredTabIndex = idx;

                if (e.Action == TerminalPointerAction.Pressed)
                {
                    SelectedIndex = idx;
                    OnTabSelected?.Invoke(idx);
                    Invalidate();
                    return true;
                }

                if (hoverChanged)
                {
                    Invalidate();
                    return true;
                }

                return false;
            }
        }
        else if (_hoveredTabIndex != -1)
        {
            _hoveredTabIndex = -1;
            Invalidate();
            return true;
        }

        return base.OnPointerEvent(e);
    }
}

public sealed class TerminalTabbedPageHandler : TerminalViewHandler<TabbedPage, TerminalTabbedView>
{
    public static IPropertyMapper<TabbedPage, TerminalTabbedPageHandler> Mapper =
        new PropertyMapper<TabbedPage, TerminalTabbedPageHandler>(BaseTerminalViewMapper)
        {
            [nameof(TabbedPage.CurrentPage)] = MapTabs
        };

    public TerminalTabbedPageHandler() : base(Mapper)
    {
    }

    protected override TerminalTabbedView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalTabbedView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnTabSelected = idx =>
        {
            if (VirtualView is not null && idx >= 0 && idx < VirtualView.Children.Count)
            {
                VirtualView.CurrentPage = VirtualView.Children[idx];
            }
        };
        VirtualView.PagesChanged += OnPagesChanged;
        RebuildTabs();
    }

    protected override void DisconnectHandler(TerminalTabbedView platformView)
    {
        VirtualView.PagesChanged -= OnPagesChanged;
        platformView.OnTabSelected = null;
        base.DisconnectHandler(platformView);
    }

    private void OnPagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildTabs();

    public static void MapTabs(TerminalTabbedPageHandler handler, TabbedPage page) => handler.RebuildTabs();

    private void RebuildTabs()
    {
        if (MauiContext is null || VirtualView is null)
            return;

        var list = new List<(string Title, TerminalView View, Page MauiPage)>();
        int selectedIdx = 0;

        for (int i = 0; i < VirtualView.Children.Count; i++)
        {
            var childPage = VirtualView.Children[i];
            if (ReferenceEquals(childPage, VirtualView.CurrentPage))
                selectedIdx = i;

            var h = childPage.ToHandler(MauiContext);
            if (h.PlatformView is TerminalView tv)
            {
                list.Add((string.IsNullOrWhiteSpace(childPage.Title) ? $"Tab {i + 1}" : childPage.Title, tv, childPage));
            }
        }

        PlatformView.SetTabs(list, selectedIdx);
    }
}

/// <summary>
/// NavigationPage handler that renders a navigation header bar with Back button and page title.
/// </summary>
public sealed class TerminalNavigationView : TerminalView
{
    private const float NavBarHeight = 40f;
    public string Title { get; set; } = string.Empty;
    public bool CanGoBack { get; set; }
    public Action? OnBackClicked { get; set; }

    public override bool HandlesInput => true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double availH = Math.Max(0, heightConstraint - NavBarHeight);
        var s = base.MeasureContent(widthConstraint, availH);
        return new Size(widthConstraint, s.Height + NavBarHeight);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        var pageBounds = new Rect(0, NavBarHeight, contentBounds.Width, Math.Max(0, contentBounds.Height - NavBarHeight));
        foreach (var child in Children)
            ArrangeChild(child, pageBounds);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        using var barPaint = new SKPaint { Color = new SKColor(30, 41, 59), IsAntialias = true };
        canvas.DrawRect(new SKRect(0, 0, bounds.Width, NavBarHeight), barPaint);

        using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 15f);
        using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

        float titleX = 16f;
        if (CanGoBack)
        {
            var backRect = new SKRect(8, 6, 86, NavBarHeight - 6);
            using var btnPaint = new SKPaint { Color = new SKColor(71, 85, 105), IsAntialias = true };
            canvas.DrawRoundRect(backRect, 6, 6, btnPaint);
            using var btnFont = new SKFont(SKTypeface.Default, 13f);
            canvas.DrawText("< Back", backRect.MidX, backRect.MidY + 5f, SKTextAlign.Center, btnFont, textPaint);
            titleX = 100f;
        }

        canvas.DrawText(Title ?? string.Empty, titleX, NavBarHeight / 2f + 5f, SKTextAlign.Left, font, textPaint);
    }

    public override TerminalView? HitTest(float screenX, float screenY)
    {
        if (!IsVisible || !ScreenBounds.Contains(screenX, screenY))
            return null;

        if (screenY - ScreenBounds.Top <= NavBarHeight && CanGoBack)
            return this;

        return base.HitTest(screenX, screenY);
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (CanGoBack && e.Action == TerminalPointerAction.Released && e.PixelY <= NavBarHeight && e.PixelX <= 92)
        {
            OnBackClicked?.Invoke();
            return true;
        }
        return base.OnPointerEvent(e);
    }
}

public sealed class TerminalNavigationPageHandler : TerminalViewHandler<NavigationPage, TerminalNavigationView>
{
    public static IPropertyMapper<NavigationPage, TerminalNavigationPageHandler> Mapper =
        new PropertyMapper<NavigationPage, TerminalNavigationPageHandler>(BaseTerminalViewMapper)
        {
            [nameof(NavigationPage.CurrentPage)] = MapCurrentPage
        };

    public TerminalNavigationPageHandler() : base(Mapper)
    {
    }

    protected override TerminalNavigationView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalNavigationView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnBackClicked = () => _ = VirtualView.PopAsync();
        VirtualView.Pushed += OnStackChanged;
        VirtualView.Popped += OnStackChanged;
        VirtualView.PoppedToRoot += OnStackChanged;
        SyncTopPage();
    }

    protected override void DisconnectHandler(TerminalNavigationView platformView)
    {
        VirtualView.Pushed -= OnStackChanged;
        VirtualView.Popped -= OnStackChanged;
        VirtualView.PoppedToRoot -= OnStackChanged;
        platformView.OnBackClicked = null;
        base.DisconnectHandler(platformView);
    }

    private void OnStackChanged(object? sender, NavigationEventArgs e) => SyncTopPage();

    public static void MapCurrentPage(TerminalNavigationPageHandler handler, NavigationPage page) => handler.SyncTopPage();

    private void SyncTopPage()
    {
        if (MauiContext is null || VirtualView is null)
            return;

        PlatformView.ClearChildren();
        var top = VirtualView.CurrentPage;
        PlatformView.Title = top?.Title ?? VirtualView.Title ?? string.Empty;
        PlatformView.CanGoBack = VirtualView.Navigation.NavigationStack.Count > 1;

        if (top is not null)
        {
            var h = top.ToHandler(MauiContext);
            if (h.PlatformView is TerminalView tv)
                PlatformView.AddChild(tv);
        }

        PlatformView.InvalidateLayout();
    }
}

/// <summary>
/// Layout handler bridging MAUI's CrossPlatformMeasure and CrossPlatformArrange for Grid,
/// VerticalStackLayout, HorizontalStackLayout, StackLayout, FlexLayout, and AbsoluteLayout.
/// </summary>
public sealed class TerminalLayoutView : TerminalView
{
    public Func<double, double, Size>? CrossPlatformMeasure { get; set; }
    public Func<Rect, Size>? CrossPlatformArrange { get; set; }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        if (CrossPlatformMeasure is not null)
            return CrossPlatformMeasure(widthConstraint, heightConstraint);

        return base.MeasureContent(widthConstraint, heightConstraint);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        if (CrossPlatformArrange is not null)
        {
            CrossPlatformArrange(contentBounds);
            return;
        }

        base.ArrangeContent(contentBounds);
    }
}

public sealed class TerminalLayoutHandler : TerminalViewHandler<ILayout, TerminalLayoutView>, ILayoutHandler
{
    public static IPropertyMapper<ILayout, TerminalLayoutHandler> Mapper =
        new PropertyMapper<ILayout, TerminalLayoutHandler>(BaseTerminalViewMapper)
        {
            [nameof(ILayout.ClipsToBounds)] = MapClipsToBounds
        };

    public TerminalLayoutHandler() : base(Mapper)
    {
    }

    object ILayoutHandler.PlatformView => PlatformView;

    protected override TerminalLayoutView CreatePlatformView() => new();

    public override void SetVirtualView(IView view)
    {
        base.SetVirtualView(view);
        PlatformView.CrossPlatformMeasure = VirtualView.CrossPlatformMeasure;
        PlatformView.CrossPlatformArrange = VirtualView.CrossPlatformArrange;
        SyncChildren();
    }

    public static void MapClipsToBounds(TerminalLayoutHandler handler, ILayout layout)
    {
        handler.PlatformView.ClipChildrenToBounds = layout.ClipsToBounds;
        handler.PlatformView.Invalidate();
    }

    private void SyncChildren()
    {
        if (MauiContext is null)
            return;

        PlatformView.ClearChildren();
        foreach (var child in VirtualView)
        {
            var childHandler = child.ToHandler(MauiContext);
            if (childHandler.PlatformView is TerminalView tv)
                PlatformView.AddChild(tv);
        }
        PlatformView.InvalidateLayout();
    }

    public void Add(IView child)
    {
        if (MauiContext is null)
            return;

        var childHandler = child.ToHandler(MauiContext);
        if (childHandler.PlatformView is TerminalView tv)
            PlatformView.AddChild(tv);
    }

    public void Remove(IView child)
    {
        if (child.Handler?.PlatformView is TerminalView tv)
            PlatformView.RemoveChild(tv);
    }

    public void Clear() => PlatformView.ClearChildren();

    public void Insert(int index, IView child)
    {
        if (MauiContext is null)
            return;

        var childHandler = child.ToHandler(MauiContext);
        if (childHandler.PlatformView is TerminalView tv)
            PlatformView.InsertChild(index, tv);
    }

    public void Update(int index, IView child)
    {
        if (index >= 0 && index < PlatformView.Children.Count)
            PlatformView.RemoveChild(PlatformView.Children[index]);
        Insert(index, child);
    }

    public void UpdateZIndex(IView child) => PlatformView.Invalidate();
}
