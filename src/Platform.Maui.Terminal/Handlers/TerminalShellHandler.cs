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

namespace Platform.Maui.Terminal.Handlers;

/// <summary>
/// Platform view for <see cref="Shell"/> (<c>AppShell</c>) in the Terminal Sixel backend.
/// Renders the Shell navigation bar, primary tabs (<see cref="TabBar"/> / <see cref="ShellSection"/> / <see cref="ShellItem"/>),
/// secondary sub-tabs (<see cref="ShellContent"/>), Back button for pushed route stacks, and Flyout drawer/sidebar.
/// </summary>
public sealed class TerminalShellView : TerminalView
{
    private const float PrimaryBarHeight = 42f;
    private const float SubTabBarHeight = 32f;
    private const float FlyoutButtonWidth = 40f;
    private const float BackButtonWidth = 78f;
    private const float FlyoutItemHeight = 38f;

    private readonly List<string> _primaryTabs = [];
    private readonly List<string> _subTabs = [];
    private readonly List<(string Title, bool IsMenuItem, bool IsSelected)> _flyoutEntries = [];

    private int _selectedPrimaryIndex;
    private int _selectedSubIndex;
    private int _hoveredPrimaryTabIndex = -1;
    private int _hoveredSubTabIndex = -1;
    private int _hoveredFlyoutIndex = -1;

    private TerminalView? _activePageView;
    private TerminalView? _titleView;
    private TerminalView? _flyoutHeaderView;
    private TerminalView? _flyoutFooterView;
    private double _measuredHeaderHeight = 40;
    private double _measuredFooterHeight = 36;

    public string ShellTitle { get; set; } = string.Empty;
    public string ActivePageTitle { get; set; } = string.Empty;
    public bool NavBarIsVisible { get; set; } = true;
    public bool TabBarIsVisible { get; set; } = true;
    public bool CanGoBack { get; set; }
    public string BackButtonText { get; set; } = "< Back";
    public FlyoutBehavior EffectiveFlyoutBehavior { get; set; } = FlyoutBehavior.Disabled;
    public bool FlyoutIsPresented { get; set; }
    public float FlyoutWidth { get; set; } = 240f;
    public SKColor BarBackgroundColor { get; set; } = new(30, 41, 59);
    public SKColor ForegroundColor { get; set; } = SKColors.White;
    public SKColor TitleColor { get; set; } = SKColors.White;
    public SKColor UnselectedColor { get; set; } = new(203, 213, 225);
    public SKColor ActiveTabBackgroundColor { get; set; } = new(99, 102, 241);
    public SKColor FlyoutBackgroundColor { get; set; } = new(15, 23, 42);

    public Action<int>? OnPrimaryTabSelected { get; set; }
    public Action<int>? OnSubTabSelected { get; set; }
    public Action<int>? OnFlyoutEntrySelected { get; set; }
    public Action? OnFlyoutToggleRequested { get; set; }
    public Action? OnFlyoutDismissRequested { get; set; }
    public Action? OnBackClicked { get; set; }

    public int PrimaryTabCount => _primaryTabs.Count;
    public int SelectedPrimaryIndex => _selectedPrimaryIndex;

    /// <summary>
    /// True when any Shell chrome (top NavBar/TabBar or Locked Flyout) is visible.
    /// When <see cref="EffectiveFlyoutBehavior"/> is <see cref="FlyoutBehavior.Disabled"/> and
    /// <see cref="NavBarIsVisible"/> is <c>false</c>, no Shell elements are visible (matching Windows WinUI Shell).
    /// </summary>
    public bool HasVisibleShellChrome => EffectiveTopBarHeight > 0f || LockedFlyoutWidth > 0f;

    public override bool HandlesInput => HasVisibleShellChrome || (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented);

    private bool HasNavBarHeaderContent =>
        CanGoBack ||
        _titleView is not null ||
        !string.IsNullOrWhiteSpace(ActivePageTitle);

    private bool ShowPrimaryBar
    {
        get
        {
            // Whenever NavBarIsVisible is false, keep the navbar/headerbar hidden even if Shell.Title is set or changed.
            if (!NavBarIsVisible)
                return false;

            if (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout)
                return true;

            if (TabBarIsVisible && _primaryTabs.Count > 1)
                return true;

            return HasNavBarHeaderContent;
        }
    }

    private bool ShowSubTabBar =>
        ShowPrimaryBar && TabBarIsVisible && _subTabs.Count > 1;

    public float EffectiveTopBarHeight =>
        (ShowPrimaryBar ? PrimaryBarHeight : 0f) + (ShowSubTabBar ? SubTabBarHeight : 0f);

    public float LockedFlyoutWidth =>
        EffectiveFlyoutBehavior == FlyoutBehavior.Locked ? Math.Max(160f, FlyoutWidth) : 0f;

    public void UpdateShellState(
        IReadOnlyList<string> primaryTabs,
        int selectedPrimaryIndex,
        IReadOnlyList<string> subTabs,
        int selectedSubIndex,
        IReadOnlyList<(string Title, bool IsMenuItem, bool IsSelected)> flyoutEntries,
        TerminalView? activePageView,
        TerminalView? titleView,
        TerminalView? flyoutHeaderView,
        TerminalView? flyoutFooterView)
    {
        _primaryTabs.Clear();
        _primaryTabs.AddRange(primaryTabs);
        _selectedPrimaryIndex = _primaryTabs.Count > 0 ? Math.Clamp(selectedPrimaryIndex, 0, _primaryTabs.Count - 1) : 0;

        _subTabs.Clear();
        _subTabs.AddRange(subTabs);
        _selectedSubIndex = _subTabs.Count > 0 ? Math.Clamp(selectedSubIndex, 0, _subTabs.Count - 1) : 0;

        _flyoutEntries.Clear();
        _flyoutEntries.AddRange(flyoutEntries);

        _activePageView = activePageView;
        _titleView = NavBarIsVisible ? titleView : null;
        if (!ShowPrimaryBar)
        {
            _titleView = null;
        }
        _flyoutHeaderView = flyoutHeaderView;
        _flyoutFooterView = flyoutFooterView;

        ClearChildren();
        if (_activePageView is not null)
        {
            AddChild(_activePageView);
        }
        if (_titleView is not null)
        {
            AddChild(_titleView);
        }
        if (( (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented) || EffectiveFlyoutBehavior == FlyoutBehavior.Locked) && _flyoutHeaderView is not null)
        {
            AddChild(_flyoutHeaderView);
        }
        if (( (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented) || EffectiveFlyoutBehavior == FlyoutBehavior.Locked) && _flyoutFooterView is not null)
        {
            AddChild(_flyoutFooterView);
        }

        InvalidateLayout();
    }

    public bool SelectTabByShortcut(int index)
    {
        if (index < 0 || index >= _primaryTabs.Count)
            return false;

        _selectedPrimaryIndex = index;
        OnPrimaryTabSelected?.Invoke(index);
        Invalidate();
        return true;
    }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double topH = EffectiveTopBarHeight;
        double leftW = LockedFlyoutWidth;
        double pageW = Math.Max(0, widthConstraint - leftW);
        double pageH = Math.Max(0, heightConstraint - topH);

        _activePageView?.Measure(pageW, pageH);

        if (_titleView is not null && ShowPrimaryBar && NavBarIsVisible)
        {
            double titleStartX = GetPrimaryTabsStartX();
            MeasureChild(_titleView, Math.Max(0, widthConstraint - titleStartX - 8), PrimaryBarHeight - 6);
        }

        double flyoutW = Math.Max(160f, FlyoutWidth);
        if (_flyoutHeaderView is not null)
        {
            var hs = MeasureChild(_flyoutHeaderView, flyoutW, 120);
            _measuredHeaderHeight = Math.Min(100, Math.Max(36, hs.Height));
        }
        if (_flyoutFooterView is not null)
        {
            var fs = MeasureChild(_flyoutFooterView, flyoutW, 80);
            _measuredFooterHeight = Math.Min(80, Math.Max(32, fs.Height));
        }

        return new Size(widthConstraint, heightConstraint);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        double topH = EffectiveTopBarHeight;
        double leftW = LockedFlyoutWidth;

        if (_activePageView is not null)
        {
            var pageBounds = new Rect(
                leftW,
                topH,
                Math.Max(0, contentBounds.Width - leftW),
                Math.Max(0, contentBounds.Height - topH));
            ArrangeChild(_activePageView, pageBounds);
        }

        if (_titleView is not null && ShowPrimaryBar && NavBarIsVisible && !(TabBarIsVisible && _primaryTabs.Count > 1))
        {
            double titleStartX = GetPrimaryTabsStartX();
            ArrangeChild(_titleView, new Rect(
                titleStartX,
                3,
                Math.Max(0, contentBounds.Width - titleStartX - 8),
                PrimaryBarHeight - 6));
        }

        if ((EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented) || EffectiveFlyoutBehavior == FlyoutBehavior.Locked)
        {
            double flyoutW = Math.Max(160f, FlyoutWidth);
            double flyoutTop = EffectiveFlyoutBehavior == FlyoutBehavior.Locked ? 0 : PrimaryBarHeight;

            if (_flyoutHeaderView is not null)
            {
                double hh = _measuredHeaderHeight;
                ArrangeChild(_flyoutHeaderView, new Rect(0, flyoutTop, flyoutW, hh));
            }

            if (_flyoutFooterView is not null)
            {
                double fh = _measuredFooterHeight;
                ArrangeChild(_flyoutFooterView, new Rect(0, Math.Max(flyoutTop, contentBounds.Height - fh), flyoutW, fh));
            }
        }
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        if (!IsHovered)
        {
            _hoveredPrimaryTabIndex = -1;
            _hoveredSubTabIndex = -1;
            _hoveredFlyoutIndex = -1;
        }

        float topBarH = EffectiveTopBarHeight;
        if (topBarH > 0)
        {
            DrawTopBars(canvas, bounds);
        }

        if (EffectiveFlyoutBehavior == FlyoutBehavior.Locked)
        {
            DrawFlyoutPanel(canvas, new SKRect(0, 0, LockedFlyoutWidth, bounds.Height));
        }
    }

    protected override void OnDrawForeground(SKCanvas canvas, SKRect bounds)
    {
        base.OnDrawForeground(canvas, bounds);

        // If Flyout is presented as an overlay drawer, draw backdrop + drawer over the active page content
        if (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented)
        {
            float drawerW = Math.Min(bounds.Width * 0.75f, Math.Max(180f, FlyoutWidth));
            float topY = PrimaryBarHeight;

            using var backdropPaint = new SKPaint
            {
                Color = new SKColor(0, 0, 0, 130),
                IsAntialias = true
            };
            canvas.DrawRect(new SKRect(drawerW, topY, bounds.Width, bounds.Height), backdropPaint);

            DrawFlyoutPanel(canvas, new SKRect(0, topY, drawerW, bounds.Height));

            var origin = ScreenBounds.Location;
            _flyoutHeaderView?.Render(canvas, origin);
            _flyoutFooterView?.Render(canvas, origin);
        }
    }

    private float GetPrimaryTabsStartX()
    {
        float x = LockedFlyoutWidth + 4f;
        if (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout)
            x += FlyoutButtonWidth + 4f;
        if (CanGoBack && NavBarIsVisible)
            x += BackButtonWidth + 6f;
        return x;
    }

    private void DrawTopBars(SKCanvas canvas, SKRect bounds)
    {
        float barLeft = LockedFlyoutWidth;
        using var barPaint = new SKPaint { Color = BarBackgroundColor, IsAntialias = true };
        canvas.DrawRect(new SKRect(barLeft, 0, bounds.Width, PrimaryBarHeight), barPaint);

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(51, 65, 85),
            StrokeWidth = 1f,
            IsAntialias = true
        };
        canvas.DrawLine(barLeft, PrimaryBarHeight - 1, bounds.Width, PrimaryBarHeight - 1, borderPaint);

        float cursorX = barLeft + 6f;

        // 1. Flyout Hamburger Button (≡)
        if (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout)
        {
            var btnRect = new SKRect(cursorX, 5f, cursorX + FlyoutButtonWidth - 4f, PrimaryBarHeight - 5f);
            using var btnBg = new SKPaint
            {
                Color = FlyoutIsPresented ? new SKColor(99, 102, 241) : new SKColor(51, 65, 85),
                IsAntialias = true
            };
            canvas.DrawRoundRect(btnRect, 6f, 6f, btnBg);

            using var linePaint = new SKPaint
            {
                Color = ForegroundColor,
                StrokeWidth = 2f,
                StrokeCap = SKStrokeCap.Round,
                IsAntialias = true
            };
            float cx = btnRect.MidX;
            float cy = btnRect.MidY;
            canvas.DrawLine(cx - 8f, cy - 5f, cx + 8f, cy - 5f, linePaint);
            canvas.DrawLine(cx - 8f, cy, cx + 8f, cy, linePaint);
            canvas.DrawLine(cx - 8f, cy + 5f, cx + 8f, cy + 5f, linePaint);

            cursorX += FlyoutButtonWidth;
        }

        // 2. Back Button (< Back) when ShellSection has pushed routes and NavBar is visible
        if (CanGoBack && NavBarIsVisible)
        {
            var backRect = new SKRect(cursorX, 5f, cursorX + BackButtonWidth - 4f, PrimaryBarHeight - 5f);
            using var backBg = new SKPaint
            {
                Color = new SKColor(71, 85, 105),
                IsAntialias = true
            };
            canvas.DrawRoundRect(backRect, 6f, 6f, backBg);

            using var backFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 13f);
            using var backTextPaint = new SKPaint { Color = ForegroundColor, IsAntialias = true };
            canvas.DrawText(BackButtonText, backRect.MidX, backRect.MidY + 5f, SKTextAlign.Center, backFont, backTextPaint);

            cursorX += BackButtonWidth + 4f;
        }

        // 3. Primary Tabs (or Page Title / TitleView if only 1 tab / TabBar hidden)
        using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 14f);
        if (TabBarIsVisible && _primaryTabs.Count > 1)
        {
            float startX = GetPrimaryTabsStartX();
            float availW = Math.Max(100f, bounds.Width - startX - 6f);
            float tabWidth = Math.Min(220f, Math.Max(100f, availW / _primaryTabs.Count));

            for (int i = 0; i < _primaryTabs.Count; i++)
            {
                float left = startX + i * tabWidth;
                var tabRect = new SKRect(left + 3f, 5f, left + tabWidth - 3f, PrimaryBarHeight - 4f);
                bool isSelected = i == _selectedPrimaryIndex;
                bool isHovered = IsHovered && i == _hoveredPrimaryTabIndex;

                if (isSelected || isHovered)
                {
                    using var pillPaint = new SKPaint
                    {
                        Color = isSelected ? ActiveTabBackgroundColor : new SKColor(51, 65, 85),
                        IsAntialias = true
                    };
                    canvas.DrawRoundRect(tabRect, 6f, 6f, pillPaint);
                }

                using var textPaint = new SKPaint
                {
                    Color = isSelected ? TitleColor : UnselectedColor,
                    IsAntialias = true
                };

                string label = $"{i + 1}. {_primaryTabs[i]}";
                canvas.DrawText(
                    label,
                    tabRect.MidX,
                    tabRect.MidY + 5f,
                    SKTextAlign.Center,
                    font,
                    textPaint);
            }
        }
        else if (NavBarIsVisible && _titleView is null && !string.IsNullOrWhiteSpace(ActivePageTitle))
        {
            using var titlePaint = new SKPaint { Color = TitleColor, IsAntialias = true };
            canvas.DrawText(ActivePageTitle, cursorX + 8f, PrimaryBarHeight / 2f + 5f, SKTextAlign.Left, font, titlePaint);
        }

        // 4. Secondary Sub-Tab Strip (when active Tab has multiple ShellContent children)
        if (ShowSubTabBar)
        {
            var subBarRect = new SKRect(barLeft, PrimaryBarHeight, bounds.Width, PrimaryBarHeight + SubTabBarHeight);
            using var subBgPaint = new SKPaint { Color = new SKColor(15, 23, 42), IsAntialias = true };
            canvas.DrawRect(subBarRect, subBgPaint);
            canvas.DrawLine(barLeft, subBarRect.Bottom - 1, bounds.Width, subBarRect.Bottom - 1, borderPaint);

            float subTabWidth = Math.Min(180f, Math.Max(90f, (bounds.Width - barLeft) / _subTabs.Count));
            using var subFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 12.5f);

            for (int i = 0; i < _subTabs.Count; i++)
            {
                float left = barLeft + 8f + i * subTabWidth;
                var subRect = new SKRect(left + 2f, PrimaryBarHeight + 4f, left + subTabWidth - 2f, subBarRect.Bottom - 4f);
                bool isSelected = i == _selectedSubIndex;
                bool isHovered = IsHovered && i == _hoveredSubTabIndex;

                if (isSelected || isHovered)
                {
                    using var subPill = new SKPaint
                    {
                        Color = isSelected ? new SKColor(56, 189, 248, 60) : new SKColor(51, 65, 85, 120),
                        IsAntialias = true
                    };
                    canvas.DrawRoundRect(subRect, 5f, 5f, subPill);
                }

                using var subTextPaint = new SKPaint
                {
                    Color = isSelected ? new SKColor(56, 189, 248) : UnselectedColor,
                    IsAntialias = true
                };
                canvas.DrawText(_subTabs[i], subRect.MidX, subRect.MidY + 4.5f, SKTextAlign.Center, subFont, subTextPaint);
            }
        }
    }

    private void DrawFlyoutPanel(SKCanvas canvas, SKRect panelRect)
    {
        using var bgPaint = new SKPaint { Color = FlyoutBackgroundColor, IsAntialias = true };
        canvas.DrawRect(panelRect, bgPaint);

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(51, 65, 85),
            StrokeWidth = 1f,
            IsAntialias = true
        };
        canvas.DrawLine(panelRect.Right - 1, panelRect.Top, panelRect.Right - 1, panelRect.Bottom, borderPaint);

        float itemStartY = panelRect.Top + 8f;
        if (_flyoutHeaderView is not null)
        {
            itemStartY += (float)_measuredHeaderHeight + 6f;
        }
        else if (!string.IsNullOrWhiteSpace(ShellTitle))
        {
            using var headerFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 14f);
            using var headerPaint = new SKPaint { Color = new SKColor(56, 189, 248), IsAntialias = true };
            canvas.DrawText(ShellTitle, panelRect.Left + 14f, itemStartY + 18f, SKTextAlign.Left, headerFont, headerPaint);
            itemStartY += 32f;
            canvas.DrawLine(panelRect.Left + 10f, itemStartY - 4f, panelRect.Right - 10f, itemStartY - 4f, borderPaint);
        }

        using var itemFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 13.5f);
        for (int i = 0; i < _flyoutEntries.Count; i++)
        {
            float top = itemStartY + i * FlyoutItemHeight;
            if (top + FlyoutItemHeight > panelRect.Bottom - 8f)
                break;

            var entry = _flyoutEntries[i];
            var itemRect = new SKRect(panelRect.Left + 8f, top + 2f, panelRect.Right - 8f, top + FlyoutItemHeight - 2f);
            bool isHovered = IsHovered && i == _hoveredFlyoutIndex;

            if (entry.IsSelected || isHovered)
            {
                using var pillPaint = new SKPaint
                {
                    Color = entry.IsSelected ? new SKColor(99, 102, 241) : new SKColor(30, 41, 59),
                    IsAntialias = true
                };
                canvas.DrawRoundRect(itemRect, 6f, 6f, pillPaint);
            }

            using var textPaint = new SKPaint
            {
                Color = entry.IsSelected
                    ? SKColors.White
                    : (entry.IsMenuItem ? new SKColor(56, 189, 248) : new SKColor(203, 213, 225)),
                IsAntialias = true
            };

            string prefix = entry.IsMenuItem ? "▸ " : "• ";
            canvas.DrawText(prefix + entry.Title, itemRect.Left + 12f, itemRect.MidY + 5f, SKTextAlign.Left, itemFont, textPaint);
        }
    }

    public override TerminalView? HitTest(float screenX, float screenY)
    {
        if (!IsVisible || !ScreenBounds.Contains(screenX, screenY))
            return null;

        float localX = screenX - ScreenBounds.Left;
        float localY = screenY - ScreenBounds.Top;

        // Overlay flyout intercepts hits across the entire viewport when open
        if (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented)
        {
            if (_flyoutHeaderView is not null)
            {
                var headerHit = _flyoutHeaderView.HitTest(screenX, screenY);
                if (headerHit is not null)
                    return headerHit;
            }
            if (_flyoutFooterView is not null)
            {
                var footerHit = _flyoutFooterView.HitTest(screenX, screenY);
                if (footerHit is not null)
                    return footerHit;
            }
            return this;
        }

        // Locked flyout panel on the left
        if (EffectiveFlyoutBehavior == FlyoutBehavior.Locked && localX <= LockedFlyoutWidth)
        {
            if (_flyoutHeaderView is not null)
            {
                var headerHit = _flyoutHeaderView.HitTest(screenX, screenY);
                if (headerHit is not null)
                    return headerHit;
            }
            if (_flyoutFooterView is not null)
            {
                var footerHit = _flyoutFooterView.HitTest(screenX, screenY);
                if (footerHit is not null)
                    return footerHit;
            }
            return this;
        }

        // Top bar(s) route input to TitleView (if hit) or TerminalShellView
        if (EffectiveTopBarHeight > 0f && localY <= EffectiveTopBarHeight && localX >= LockedFlyoutWidth)
        {
            if (_titleView is not null)
            {
                var titleHit = _titleView.HitTest(screenX, screenY);
                if (titleHit is not null)
                    return titleHit;
            }
            return this;
        }

        return base.HitTest(screenX, screenY);
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        float barLeft = LockedFlyoutWidth;

        // 1. Primary top bar interactions
        if (ShowPrimaryBar && e.PixelY <= PrimaryBarHeight && e.PixelX >= barLeft)
        {
            float cursorX = barLeft + 6f;

            // Hamburger flyout button
            if (EffectiveFlyoutBehavior == FlyoutBehavior.Flyout)
            {
                if (e.PixelX >= cursorX && e.PixelX <= cursorX + FlyoutButtonWidth)
                {
                    if (e.Action == TerminalPointerAction.Pressed)
                    {
                        OnFlyoutToggleRequested?.Invoke();
                        Invalidate();
                        return true;
                    }
                    return true;
                }
                cursorX += FlyoutButtonWidth;
            }

            // Back button
            if (CanGoBack && NavBarIsVisible)
            {
                if (e.PixelX >= cursorX && e.PixelX <= cursorX + BackButtonWidth)
                {
                    if (e.Action == TerminalPointerAction.Pressed)
                    {
                        OnBackClicked?.Invoke();
                        Invalidate();
                        return true;
                    }
                    return true;
                }
            }

            // Primary tab pills
            if (TabBarIsVisible && _primaryTabs.Count > 1)
            {
                float startX = GetPrimaryTabsStartX();
                if (e.PixelX >= startX)
                {
                    float availW = Math.Max(100f, Frame.Width - startX - 6f);
                    float tabWidth = Math.Min(220f, Math.Max(100f, availW / _primaryTabs.Count));
                    int idx = (int)((e.PixelX - startX) / tabWidth);
                    if (idx >= 0 && idx < _primaryTabs.Count)
                    {
                        bool hoverChanged = _hoveredPrimaryTabIndex != idx;
                        _hoveredPrimaryTabIndex = idx;

                        if (e.Action == TerminalPointerAction.Pressed)
                        {
                            _selectedPrimaryIndex = idx;
                            OnPrimaryTabSelected?.Invoke(idx);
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
            }

            return false;
        }

        // 2. Secondary sub-tab bar interactions
        if (ShowSubTabBar &&
            e.PixelY > PrimaryBarHeight && e.PixelY <= PrimaryBarHeight + SubTabBarHeight &&
            e.PixelX >= barLeft)
        {
            float subTabWidth = Math.Min(180f, Math.Max(90f, (Frame.Width - barLeft) / _subTabs.Count));
            int subIdx = (int)((e.PixelX - barLeft - 8f) / subTabWidth);
            if (subIdx >= 0 && subIdx < _subTabs.Count)
            {
                bool hoverChanged = _hoveredSubTabIndex != subIdx;
                _hoveredSubTabIndex = subIdx;

                if (e.Action == TerminalPointerAction.Pressed)
                {
                    _selectedSubIndex = subIdx;
                    OnSubTabSelected?.Invoke(subIdx);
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

        // 3. Flyout drawer / Locked sidebar interactions
        if ((EffectiveFlyoutBehavior == FlyoutBehavior.Flyout && FlyoutIsPresented) ||
            (EffectiveFlyoutBehavior == FlyoutBehavior.Locked && e.PixelX <= LockedFlyoutWidth))
        {
            float drawerW = EffectiveFlyoutBehavior == FlyoutBehavior.Locked
                ? LockedFlyoutWidth
                : Math.Min(Frame.Width * 0.75f, Math.Max(180f, FlyoutWidth));

            if (e.PixelX > drawerW)
            {
                if (e.Action == TerminalPointerAction.Pressed)
                {
                    OnFlyoutDismissRequested?.Invoke();
                    Invalidate();
                }
                return true;
            }

            float topY = EffectiveFlyoutBehavior == FlyoutBehavior.Locked ? 0f : PrimaryBarHeight;
            float itemStartY = topY + 8f;
            if (_flyoutHeaderView is not null)
            {
                itemStartY += (float)_measuredHeaderHeight + 6f;
            }
            else if (!string.IsNullOrWhiteSpace(ShellTitle))
            {
                itemStartY += 32f;
            }

            if (e.PixelY >= itemStartY && _flyoutEntries.Count > 0)
            {
                int flyoutIdx = (int)((e.PixelY - itemStartY) / FlyoutItemHeight);
                if (flyoutIdx >= 0 && flyoutIdx < _flyoutEntries.Count)
                {
                    bool hoverChanged = _hoveredFlyoutIndex != flyoutIdx;
                    _hoveredFlyoutIndex = flyoutIdx;

                    if (e.Action == TerminalPointerAction.Pressed)
                    {
                        OnFlyoutEntrySelected?.Invoke(flyoutIdx);
                        Invalidate();
                        return true;
                    }

                    if (hoverChanged)
                    {
                        Invalidate();
                    }
                    return true;
                }
            }

            return true;
        }

        return base.OnPointerEvent(e);
    }
}

/// <summary>
/// MAUI Handler for <see cref="Shell"/> (including <c>AppShell : Shell</c>).
/// Supports <see cref="TabBar"/>, <see cref="Tab"/> (<see cref="ShellSection"/>), <see cref="ShellContent"/>
/// (including <see cref="ShellContent.ContentTemplate"/> lazy instantiation), <see cref="FlyoutItem"/>,
/// <see cref="MenuItem"/>, and route-based navigation via <see cref="Shell.GoToAsync(ShellNavigationState)"/>.
/// </summary>
public sealed class TerminalShellHandler : TerminalViewHandler<Shell, TerminalShellView>
{
    public static IPropertyMapper<Shell, TerminalShellHandler> Mapper =
        new PropertyMapper<Shell, TerminalShellHandler>(BaseTerminalViewMapper)
        {
            [nameof(Shell.CurrentItem)] = MapShellState,
            [nameof(Shell.CurrentPage)] = MapShellState,
            [nameof(Shell.CurrentState)] = MapShellState,
            [nameof(Shell.Items)] = MapShellState,
            [nameof(Shell.Title)] = MapShellState,
            [nameof(Shell.FlyoutBehavior)] = MapShellState,
            [nameof(Shell.FlyoutIsPresented)] = MapShellState,
            [nameof(Shell.FlyoutWidth)] = MapShellState,
            [nameof(Shell.FlyoutBackgroundColor)] = MapShellState,
            [nameof(Shell.FlyoutHeader)] = MapShellState,
            [nameof(Shell.FlyoutFooter)] = MapShellState,
            [Shell.NavBarIsVisibleProperty.PropertyName] = MapShellState,
            [Shell.TabBarIsVisibleProperty.PropertyName] = MapShellState,
            [Shell.TitleViewProperty.PropertyName] = MapShellState,
            [Shell.BackButtonBehaviorProperty.PropertyName] = MapShellState,
            [Shell.BackgroundColorProperty.PropertyName] = MapShellState,
            [Shell.ForegroundColorProperty.PropertyName] = MapShellState,
            [Shell.TitleColorProperty.PropertyName] = MapShellState,
            [Shell.UnselectedColorProperty.PropertyName] = MapShellState
        };

    private readonly HashSet<ShellItem> _trackedItems = [];
    private readonly HashSet<ShellSection> _trackedSections = [];
    private readonly HashSet<ShellContent> _trackedContents = [];
    private readonly HashSet<Page> _trackedPages = [];
    private readonly List<Action> _primaryTabActions = [];
    private readonly List<Action> _subTabActions = [];
    private readonly List<Action> _flyoutActions = [];
    private bool _isSyncing;

    public TerminalShellHandler() : base(Mapper)
    {
    }

    protected override TerminalShellView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalShellView platformView)
    {
        base.ConnectHandler(platformView);

        platformView.OnPrimaryTabSelected = idx =>
        {
            if (idx >= 0 && idx < _primaryTabActions.Count)
                _primaryTabActions[idx]();
        };

        platformView.OnSubTabSelected = idx =>
        {
            if (idx >= 0 && idx < _subTabActions.Count)
                _subTabActions[idx]();
        };

        platformView.OnFlyoutEntrySelected = idx =>
        {
            if (idx >= 0 && idx < _flyoutActions.Count)
                _flyoutActions[idx]();
        };

        platformView.OnFlyoutToggleRequested = () =>
        {
            if (VirtualView is not null)
                VirtualView.FlyoutIsPresented = !VirtualView.FlyoutIsPresented;
        };

        platformView.OnFlyoutDismissRequested = () =>
        {
            if (VirtualView is not null)
                VirtualView.FlyoutIsPresented = false;
        };

        platformView.OnBackClicked = HandleBackClicked;

        VirtualView.PropertyChanged += OnShellPropertyChanged;
        VirtualView.Navigated += OnShellNavigated;

        if (VirtualView is IShellController shellController)
        {
            shellController.StructureChanged += OnShellStructureChanged;
            shellController.ItemsCollectionChanged += OnShellItemsCollectionChanged;
            shellController.FlyoutItemsChanged += OnShellFlyoutItemsChanged;
        }

        SyncShellState();
    }

    protected override void DisconnectHandler(TerminalShellView platformView)
    {
        if (VirtualView is not null)
        {
            VirtualView.PropertyChanged -= OnShellPropertyChanged;
            VirtualView.Navigated -= OnShellNavigated;

            if (VirtualView is IShellController shellController)
            {
                shellController.StructureChanged -= OnShellStructureChanged;
                shellController.ItemsCollectionChanged -= OnShellItemsCollectionChanged;
                shellController.FlyoutItemsChanged -= OnShellFlyoutItemsChanged;
            }
        }

        UnsubscribeTrackedChildren();

        platformView.OnPrimaryTabSelected = null;
        platformView.OnSubTabSelected = null;
        platformView.OnFlyoutEntrySelected = null;
        platformView.OnFlyoutToggleRequested = null;
        platformView.OnFlyoutDismissRequested = null;
        platformView.OnBackClicked = null;

        base.DisconnectHandler(platformView);
    }

    public static void MapShellState(TerminalShellHandler handler, Shell shell) =>
        handler.SyncShellState();

    private static bool IsShellRelevantProperty(string? propertyName) =>
        propertyName is nameof(Shell.CurrentItem)
            or nameof(Shell.CurrentPage)
            or nameof(Shell.CurrentState)
            or nameof(Shell.FlyoutBehavior)
            or nameof(Shell.FlyoutIsPresented)
            or nameof(Shell.FlyoutWidth)
            or nameof(Shell.FlyoutBackgroundColor)
            or nameof(Shell.FlyoutHeader)
            or nameof(Shell.FlyoutFooter)
            or nameof(Shell.Title)
            or nameof(BaseShellItem.IsVisible)
            or nameof(BaseShellItem.FlyoutItemIsVisible)
            or "NavBarIsVisible"
            or "TabBarIsVisible"
            or "TitleView"
            or "BackButtonBehavior"
            or "BackgroundColor"
            or "ForegroundColor"
            or "TitleColor"
            or "UnselectedColor";

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == Shell.NavBarIsVisibleProperty.PropertyName && VirtualView is not null)
        {
            bool shellVal = Shell.GetNavBarIsVisible(VirtualView);
            var currentItem = VirtualView.CurrentItem ?? VirtualView.Items.FirstOrDefault(i => i is not null && i.IsVisible);
            var currentSection = currentItem?.CurrentItem ?? currentItem?.Items.FirstOrDefault(s => s is not null && s.IsVisible);
            var currentContent = currentSection?.CurrentItem ?? currentSection?.Items.FirstOrDefault(c => c is not null && c.IsVisible);
            var activePage = GetOrResolveActivePage(VirtualView);

            if (currentItem is not null and not TabBar)
                Shell.SetNavBarIsVisible(currentItem, shellVal);
            if (currentSection is not null)
                Shell.SetNavBarIsVisible(currentSection, shellVal);
            if (currentContent is not null)
                Shell.SetNavBarIsVisible(currentContent, shellVal);
            if (activePage is not null)
                Shell.SetNavBarIsVisible(activePage, shellVal);
        }

        if (IsShellRelevantProperty(e.PropertyName))
        {
            SyncShellState();
        }
    }

    private void OnShellNavigated(object? sender, ShellNavigatedEventArgs e) => SyncShellState();
    private void OnShellStructureChanged(object? sender, EventArgs e) => SyncShellState();
    private void OnShellItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncShellState();
    private void OnShellFlyoutItemsChanged(object? sender, EventArgs e) => SyncShellState();

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsShellRelevantProperty(e.PropertyName))
        {
            SyncShellState();
        }
    }

    private void OnChildCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncShellState();

    private void OnSectionNavigationRequested(object? sender, Microsoft.Maui.Controls.Internals.NavigationRequestedEventArgs e) =>
        SyncShellState();

    private void UnsubscribeTrackedChildren()
    {
        foreach (var item in _trackedItems)
        {
            item.PropertyChanged -= OnChildPropertyChanged;
            if (item is IShellItemController ic)
                ic.ItemsCollectionChanged -= OnChildCollectionChanged;
        }
        _trackedItems.Clear();

        foreach (var section in _trackedSections)
        {
            section.PropertyChanged -= OnChildPropertyChanged;
            if (section is IShellSectionController sc)
            {
                sc.ItemsCollectionChanged -= OnChildCollectionChanged;
                sc.NavigationRequested -= OnSectionNavigationRequested;
            }
        }
        _trackedSections.Clear();

        foreach (var content in _trackedContents)
        {
            content.PropertyChanged -= OnChildPropertyChanged;
        }
        _trackedContents.Clear();

        foreach (var page in _trackedPages)
        {
            page.PropertyChanged -= OnChildPropertyChanged;
        }
        _trackedPages.Clear();
    }

    private void TrackShellChildren(Shell shell, Page? activePage)
    {
        UnsubscribeTrackedChildren();

        if (activePage is not null && _trackedPages.Add(activePage))
        {
            activePage.PropertyChanged += OnChildPropertyChanged;
        }

        foreach (var item in shell.Items)
        {
            if (item is null)
                continue;

            if (_trackedItems.Add(item))
            {
                item.PropertyChanged += OnChildPropertyChanged;
                if (item is IShellItemController ic)
                    ic.ItemsCollectionChanged += OnChildCollectionChanged;
            }

            foreach (var section in item.Items)
            {
                if (section is null)
                    continue;

                if (_trackedSections.Add(section))
                {
                    section.PropertyChanged += OnChildPropertyChanged;
                    if (section is IShellSectionController sc)
                    {
                        sc.ItemsCollectionChanged += OnChildCollectionChanged;
                        sc.NavigationRequested += OnSectionNavigationRequested;
                    }
                }

                foreach (var content in section.Items)
                {
                    if (content is not null && _trackedContents.Add(content))
                    {
                        content.PropertyChanged += OnChildPropertyChanged;
                    }
                }
            }
        }
    }

    private void HandleBackClicked()
    {
        if (VirtualView is null)
            return;

        var activePage = GetOrResolveActivePage(VirtualView);
        var currentItem = VirtualView.CurrentItem;
        var currentSection = currentItem?.CurrentItem;
        var currentContent = currentSection?.CurrentItem;

        var backBehavior = ResolveEffectiveRef<BackButtonBehavior>(
            Shell.BackButtonBehaviorProperty,
            activePage, currentContent, currentSection, currentItem, VirtualView);

        if (backBehavior?.Command is { } cmd && cmd.CanExecute(backBehavior.CommandParameter))
        {
            cmd.Execute(backBehavior.CommandParameter);
            return;
        }

        _ = VirtualView.GoToAsync("..");
    }

    private static bool ResolveEffectiveNavBarIsVisible(
        Shell shell,
        ShellItem? currentItem,
        ShellSection? currentSection,
        ShellContent? currentContent,
        Page? activePage)
    {
        // Since the default of Shell.NavBarIsVisibleProperty is true, if any element in the active hierarchy
        // (Shell, ShellSection, ShellContent, Page, or non-TabBar ShellItem) has NavBarIsVisible == false,
        // keep the navbar hidden.
        BindableObject?[] hierarchy = [shell, currentSection, currentContent, activePage];
        foreach (var target in hierarchy)
        {
            if (target is not null && !Shell.GetNavBarIsVisible(target))
            {
                return false;
            }
        }

        // Note: TabBar's constructor in MAUI calls Shell.SetNavBarIsVisible(this, false) by default,
        // so only honor currentItem's NavBarIsVisible when currentItem is not a TabBar.
        if (currentItem is not null and not TabBar && !Shell.GetNavBarIsVisible(currentItem))
        {
            return false;
        }

        return true;
    }

    private static bool ResolveEffectiveBool(
        BindableProperty property,
        bool defaultValue,
        params BindableObject?[] hierarchyMostToLeastSpecific)
    {
        foreach (var item in hierarchyMostToLeastSpecific)
        {
            if (item is not null && item.IsSet(property))
            {
                return (bool)item.GetValue(property);
            }
        }
        foreach (var item in hierarchyMostToLeastSpecific)
        {
            if (item is not null && (bool)item.GetValue(property) != defaultValue)
            {
                return (bool)item.GetValue(property);
            }
        }
        return defaultValue;
    }

    private static T? ResolveEffectiveRef<T>(
        BindableProperty property,
        params BindableObject?[] hierarchyMostToLeastSpecific) where T : class
    {
        foreach (var item in hierarchyMostToLeastSpecific)
        {
            if (item is not null && item.IsSet(property) && item.GetValue(property) is T val)
            {
                return val;
            }
        }
        foreach (var item in hierarchyMostToLeastSpecific)
        {
            if (item is not null && item.GetValue(property) is T val)
            {
                return val;
            }
        }
        return null;
    }

    private static FlyoutBehavior ResolveEffectiveFlyoutBehavior(
        Shell shell,
        ShellItem? currentItem,
        ShellSection? currentSection,
        ShellContent? currentContent,
        Page? activePage)
    {
        // Check explicit overrides from most specific (Page -> ShellContent -> ShellSection)
        BindableObject?[] overrides = [activePage, currentContent, currentSection];
        foreach (var target in overrides)
        {
            if (target is not null && target.IsSet(Shell.FlyoutBehaviorProperty))
            {
                return Shell.GetFlyoutBehavior(target);
            }
        }

        // If Shell itself explicitly set FlyoutBehavior (e.g., Shell.FlyoutBehavior="Disabled"),
        // honor it over ShellItem/TabBar/FlyoutItem constructor defaults.
        if (shell.IsSet(Shell.FlyoutBehaviorProperty))
        {
            return shell.FlyoutBehavior;
        }

        if (currentItem is not null && currentItem.IsSet(Shell.FlyoutBehaviorProperty))
        {
            return Shell.GetFlyoutBehavior(currentItem);
        }

        if (shell.Items.Count == 1 && shell.Items[0] is TabBar)
        {
            return FlyoutBehavior.Disabled;
        }

        return shell.FlyoutBehavior;
    }

    private static Page? GetOrResolveActivePage(Shell shell)
    {
        var currentItem = shell.CurrentItem ?? shell.Items.FirstOrDefault(i => i is not null && i.IsVisible);
        var currentSection = currentItem?.CurrentItem ?? currentItem?.Items.FirstOrDefault(s => s is not null && s.IsVisible);
        if (currentSection is null)
            return shell.CurrentPage;

        if (currentSection is IShellSectionController sectionController &&
            sectionController.PresentedPage is { } presentedPage)
        {
            return presentedPage;
        }

        var currentContent = currentSection.CurrentItem ?? currentSection.Items.FirstOrDefault(c => c is not null && c.IsVisible);
        if (currentContent is IShellContentController contentController)
        {
            return contentController.GetOrCreateContent();
        }

        return shell.CurrentPage;
    }

    private static string ResolveItemTitle(BaseShellItem item, int fallbackIndex, string prefix = "Tab")
    {
        if (!string.IsNullOrWhiteSpace(item.Title))
            return item.Title;

        if (item is ShellItem si && si.Items.Count > 0)
        {
            var firstSection = si.CurrentItem ?? si.Items[0];
            if (!string.IsNullOrWhiteSpace(firstSection.Title))
                return firstSection.Title;
            if (firstSection.Items.Count > 0 && !string.IsNullOrWhiteSpace(firstSection.Items[0].Title))
                return firstSection.Items[0].Title;
            if (firstSection.Items.Count > 0 && firstSection.Items[0] is IShellContentController scc && scc.Page is { } p && !string.IsNullOrWhiteSpace(p.Title))
                return p.Title;
        }
        else if (item is ShellSection ss && ss.Items.Count > 0)
        {
            var firstContent = ss.CurrentItem ?? ss.Items[0];
            if (!string.IsNullOrWhiteSpace(firstContent.Title))
                return firstContent.Title;
            if (firstContent is IShellContentController scc && scc.Page is { } p && !string.IsNullOrWhiteSpace(p.Title))
                return p.Title;
        }
        else if (item is ShellContent sc && sc is IShellContentController scc2 && scc2.Page is { } p2 && !string.IsNullOrWhiteSpace(p2.Title))
        {
            return p2.Title;
        }

        if (!string.IsNullOrWhiteSpace(item.Route) && !item.Route.StartsWith("IMPL_", StringComparison.Ordinal))
            return item.Route;

        return $"{prefix} {fallbackIndex + 1}";
    }

    public void SyncShellState()
    {
        if (_isSyncing || MauiContext is null || VirtualView is null)
            return;

        _isSyncing = true;
        try
        {
            var shell = VirtualView;
            var currentItem = shell.CurrentItem ?? shell.Items.FirstOrDefault(i => i is not null && i.IsVisible);
            var currentSection = currentItem?.CurrentItem ?? currentItem?.Items.FirstOrDefault(s => s is not null && s.IsVisible);
            var currentContent = currentSection?.CurrentItem ?? currentSection?.Items.FirstOrDefault(c => c is not null && c.IsVisible);

            var activePage = GetOrResolveActivePage(shell);
            TrackShellChildren(shell, activePage);

            // 1. Resolve effective Shell configuration across hierarchy (activePage -> currentContent -> currentSection -> shell)
            bool navBarVis = ResolveEffectiveNavBarIsVisible(
                shell, currentItem, currentSection, currentContent, activePage);

            bool tabBarVis = ResolveEffectiveBool(
                Shell.TabBarIsVisibleProperty,
                defaultValue: true,
                activePage, currentContent, currentSection, currentItem, shell);

            FlyoutBehavior flyoutBehavior = ResolveEffectiveFlyoutBehavior(
                shell, currentItem, currentSection, currentContent, activePage);

            // 2. Build Primary Tabs (matching Windows MAUI: sections within active ShellItem / TabBar)
            var primaryTabTitles = new List<string>();
            _primaryTabActions.Clear();
            int selectedPrimaryIdx = 0;

            var visibleSections = currentItem?.Items
                .Where(s => s is not null && s.IsVisible)
                .ToList() ?? [];

            if (visibleSections.Count > 1)
            {
                for (int i = 0; i < visibleSections.Count; i++)
                {
                    var section = visibleSections[i];
                    if (ReferenceEquals(section, currentSection))
                        selectedPrimaryIdx = i;

                    primaryTabTitles.Add(ResolveItemTitle(section, i));
                    var capturedItem = currentItem!;
                    var capturedSection = section;
                    _primaryTabActions.Add(() =>
                    {
                        capturedItem.CurrentItem = capturedSection;
                        SyncShellState();
                    });
                }
            }
            else if (visibleSections.Count == 1)
            {
                primaryTabTitles.Add(ResolveItemTitle(visibleSections[0], 0));
                _primaryTabActions.Add(() => { });
            }

            // 3. Build Secondary Sub-Tabs (when active ShellSection has > 1 ShellContent)
            var subTabTitles = new List<string>();
            _subTabActions.Clear();
            int selectedSubIdx = 0;

            var visibleContents = currentSection?.Items
                .Where(c => c is not null && c.IsVisible)
                .ToList() ?? [];

            if (visibleContents.Count > 1 && currentSection is not null)
            {
                for (int i = 0; i < visibleContents.Count; i++)
                {
                    var content = visibleContents[i];
                    if (ReferenceEquals(content, currentContent))
                        selectedSubIdx = i;

                    subTabTitles.Add(ResolveItemTitle(content, i, "SubTab"));
                    var capturedSection = currentSection;
                    var capturedContent = content;
                    _subTabActions.Add(() =>
                    {
                        capturedSection.CurrentItem = capturedContent;
                        SyncShellState();
                    });
                }
            }

            // 4. Build Flyout Entries (ShellItems + MenuItems)
            var flyoutEntries = new List<(string Title, bool IsMenuItem, bool IsSelected)>();
            _flyoutActions.Clear();

            for (int i = 0; i < shell.Items.Count; i++)
            {
                var item = shell.Items[i];
                if (item is null || !item.IsVisible || !item.FlyoutItemIsVisible || !Shell.GetFlyoutItemIsVisible(item))
                    continue;

                bool isMenuItem = item.GetType().Name.Contains("MenuShellItem", StringComparison.Ordinal) || item is IMenuItemController;

                // If a single TabBar is used with Flyout enabled, list its visible sections in the Flyout
                if (!isMenuItem && item is TabBar && visibleSections.Count > 1)
                {
                    for (int sIdx = 0; sIdx < visibleSections.Count; sIdx++)
                    {
                        var sec = visibleSections[sIdx];
                        if (!sec.FlyoutItemIsVisible || !Shell.GetFlyoutItemIsVisible(sec))
                            continue;

                        bool secSelected = ReferenceEquals(item, currentItem) && ReferenceEquals(sec, currentSection);
                        flyoutEntries.Add((ResolveItemTitle(sec, sIdx, "Item"), false, secSelected));
                        var capturedTabBar = item;
                        var capturedSec = sec;
                        _flyoutActions.Add(() =>
                        {
                            shell.CurrentItem = capturedTabBar;
                            capturedTabBar.CurrentItem = capturedSec;
                            if (PlatformView.EffectiveFlyoutBehavior == FlyoutBehavior.Flyout)
                            {
                                shell.FlyoutIsPresented = false;
                            }
                            SyncShellState();
                        });
                    }
                    continue;
                }

                bool isSelected = !isMenuItem && ReferenceEquals(item, currentItem);
                string title = ResolveItemTitle(item, i, "Item");

                flyoutEntries.Add((title, isMenuItem, isSelected));
                var capturedItem = item;
                _flyoutActions.Add(() =>
                {
                    if (shell is IShellController sc)
                    {
                        _ = sc.OnFlyoutItemSelectedAsync(capturedItem);
                    }
                    else if (!isMenuItem)
                    {
                        shell.CurrentItem = capturedItem;
                    }

                    if (PlatformView.EffectiveFlyoutBehavior == FlyoutBehavior.Flyout)
                    {
                        shell.FlyoutIsPresented = false;
                    }
                    SyncShellState();
                });
            }

            // 5. Configure Header / NavBar / Back button / Flyout / Colors on PlatformView
            PlatformView.ShellTitle = shell.Title ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(shell.Title))
            {
                Platform.TerminalMauiApplication.Current?.ConsoleDriver.SetWindowTitle(shell.Title);
            }
            PlatformView.ActivePageTitle = activePage?.Title ?? string.Empty;
            PlatformView.NavBarIsVisible = navBarVis;
            PlatformView.TabBarIsVisible = tabBarVis;

            bool stackCanGoBack = currentSection is not null && currentSection.Stack.Count > 1;
            var backBehavior = ResolveEffectiveRef<BackButtonBehavior>(
                Shell.BackButtonBehaviorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            bool backVisible = backBehavior is null || (backBehavior.IsVisible && backBehavior.IsEnabled);
            PlatformView.CanGoBack = (stackCanGoBack || backBehavior?.Command is not null) && backVisible;
            PlatformView.BackButtonText = !string.IsNullOrWhiteSpace(backBehavior?.TextOverride)
                ? backBehavior.TextOverride
                : "< Back";

            PlatformView.EffectiveFlyoutBehavior = flyoutBehavior;
            PlatformView.FlyoutIsPresented = flyoutBehavior == FlyoutBehavior.Flyout && shell.FlyoutIsPresented;
            PlatformView.FlyoutWidth = shell.FlyoutWidth > 0 ? (float)shell.FlyoutWidth : 240f;

            var barColor = ResolveEffectiveRef<Color>(
                Shell.BackgroundColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            PlatformView.BarBackgroundColor = TerminalView.ToSKColor(barColor, new SKColor(30, 41, 59));

            var fgColor = ResolveEffectiveRef<Color>(
                Shell.ForegroundColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            PlatformView.ForegroundColor = TerminalView.ToSKColor(fgColor, SKColors.White);

            var titleColor = ResolveEffectiveRef<Color>(
                Shell.TitleColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            var tabTitleColor = ResolveEffectiveRef<Color>(
                Shell.TabBarTitleColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            PlatformView.TitleColor = TerminalView.ToSKColor(tabTitleColor ?? titleColor ?? fgColor, SKColors.White);

            var unselectedColor = ResolveEffectiveRef<Color>(
                Shell.UnselectedColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            var tabUnselectedColor = ResolveEffectiveRef<Color>(
                Shell.TabBarUnselectedColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            PlatformView.UnselectedColor = TerminalView.ToSKColor(tabUnselectedColor ?? unselectedColor, new SKColor(203, 213, 225));

            var tabFgColor = ResolveEffectiveRef<Color>(
                Shell.TabBarForegroundColorProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            PlatformView.ActiveTabBackgroundColor = TerminalView.ToSKColor(tabFgColor, new SKColor(99, 102, 241));

            PlatformView.FlyoutBackgroundColor = TerminalView.ToSKColor(shell.FlyoutBackgroundColor, new SKColor(15, 23, 42));

            // 6. Resolve PlatformView for Active Page, optional TitleView, and optional Flyout Header/Footer
            TerminalView? activePageTerminalView = null;
            if (activePage is not null)
            {
                var pageHandler = activePage.ToHandler(MauiContext);
                activePageTerminalView = pageHandler.PlatformView as TerminalView;
            }

            TerminalView? titleTerminalView = null;
            var titleViewElement = ResolveEffectiveRef<View>(
                Shell.TitleViewProperty,
                activePage, currentContent, currentSection, currentItem, shell);
            if (navBarVis && titleViewElement is IView tv)
            {
                titleTerminalView = tv.ToHandler(MauiContext).PlatformView as TerminalView;
            }

            TerminalView? flyoutHeaderTerminalView = null;
            if (shell is IShellController scHeader && scHeader.FlyoutHeader is IView headerView)
            {
                flyoutHeaderTerminalView = headerView.ToHandler(MauiContext).PlatformView as TerminalView;
            }
            else if (shell.FlyoutHeader is IView directHeaderView)
            {
                flyoutHeaderTerminalView = directHeaderView.ToHandler(MauiContext).PlatformView as TerminalView;
            }

            TerminalView? flyoutFooterTerminalView = null;
            if (shell is IShellController scFooter && scFooter.FlyoutFooter is IView footerView)
            {
                flyoutFooterTerminalView = footerView.ToHandler(MauiContext).PlatformView as TerminalView;
            }
            else if (shell.FlyoutFooter is IView directFooterView)
            {
                flyoutFooterTerminalView = directFooterView.ToHandler(MauiContext).PlatformView as TerminalView;
            }

            PlatformView.UpdateShellState(
                primaryTabTitles,
                selectedPrimaryIdx,
                subTabTitles,
                selectedSubIdx,
                flyoutEntries,
                activePageTerminalView,
                titleTerminalView,
                flyoutHeaderTerminalView,
                flyoutFooterTerminalView);
        }
        finally
        {
            _isSyncing = false;
        }
    }
}

/// <summary>
/// Handler for <see cref="ShellItem"/> (<see cref="TabBar"/>, <see cref="FlyoutItem"/>).
/// </summary>
public sealed class TerminalShellItemHandler : ElementHandler<ShellItem, TerminalView>
{
    public static IPropertyMapper<ShellItem, TerminalShellItemHandler> Mapper =
        new PropertyMapper<ShellItem, TerminalShellItemHandler>(ElementMapper);

    public TerminalShellItemHandler() : base(Mapper)
    {
    }

    protected override TerminalView CreatePlatformElement() => new TerminalPageView();
}

/// <summary>
/// Handler for <see cref="ShellSection"/> (<see cref="Tab"/>).
/// </summary>
public sealed class TerminalShellSectionHandler : ElementHandler<ShellSection, TerminalView>
{
    public static IPropertyMapper<ShellSection, TerminalShellSectionHandler> Mapper =
        new PropertyMapper<ShellSection, TerminalShellSectionHandler>(ElementMapper);

    public TerminalShellSectionHandler() : base(Mapper)
    {
    }

    protected override TerminalView CreatePlatformElement() => new TerminalPageView();
}

/// <summary>
/// Handler for <see cref="ShellContent"/>.
/// </summary>
public sealed class TerminalShellContentHandler : ElementHandler<ShellContent, TerminalView>
{
    public static IPropertyMapper<ShellContent, TerminalShellContentHandler> Mapper =
        new PropertyMapper<ShellContent, TerminalShellContentHandler>(ElementMapper);

    public TerminalShellContentHandler() : base(Mapper)
    {
    }

    protected override TerminalView CreatePlatformElement() => new TerminalPageView();
}
