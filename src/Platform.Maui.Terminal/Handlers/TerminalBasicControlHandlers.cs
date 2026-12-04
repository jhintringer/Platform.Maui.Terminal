using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Text;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;
using Svg.Skia;
using IImage = Microsoft.Maui.IImage;
using MauiFont = Microsoft.Maui.Graphics.IFont;

namespace Platform.Maui.Terminal.Handlers;

/// <summary>
/// Skia-rendered Label view supporting word wrapping, FormattedString spans,
/// Horizontal/Vertical text alignment, font weight/style, and text decorations.
/// </summary>
public sealed class TerminalLabelView : TerminalView
{
    public string Text { get; set; } = string.Empty;
    public FormattedString? FormattedText { get; set; }
    public SKColor TextColor { get; set; } = new(241, 245, 249);
    public float FontSize { get; set; } = 14f;
    public bool IsBold { get; set; }
    public bool IsItalic { get; set; }
    public string? FontFamily { get; set; }
    public TextAlignment HorizontalTextAlignment { get; set; } = TextAlignment.Start;
    public TextAlignment VerticalTextAlignment { get; set; } = TextAlignment.Start;
    public LineBreakMode LineBreakMode { get; set; } = LineBreakMode.WordWrap;
    public int MaxLines { get; set; } = -1;
    public Thickness Padding { get; set; }
    public TextDecorations TextDecorations { get; set; }

    private SKFont CreateFont(float size, bool bold, bool italic, string? family)
    {
        var tf = ResolveTypeface(family, bold, italic);
        return new SKFont(tf, Math.Max(8f, size));
    }

    public bool CanUpdateTextWithoutRelayout(string oldText, string newText)
    {
        if (Frame.Width <= 0 || Frame.Height <= 0)
            return false;

        if (VirtualView is not null &&
            VirtualView.HorizontalLayoutAlignment == Microsoft.Maui.Primitives.LayoutAlignment.Fill &&
            !oldText.Contains('\n') && !newText.Contains('\n'))
        {
            float availW = Frame.Width - (float)Padding.HorizontalThickness;
            if (availW > 16f)
            {
                using var font = CreateFont(FontSize, IsBold, IsItalic, FontFamily);
                if (font.MeasureText(oldText) <= availW && font.MeasureText(newText) <= availW)
                    return true;
            }
        }

        return false;
    }

    private string GetEffectiveText()
    {
        if (FormattedText is not null && FormattedText.Spans.Count > 0)
            return string.Concat(FormattedText.Spans.Select(s => s.Text));
        return Text ?? string.Empty;
    }

    private List<string> WrapLines(string text, SKFont font, float maxWidth)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text))
            return result;

        var rawLines = text.Replace("\r\n", "\n").Split('\n');
        bool shouldWrap = LineBreakMode is LineBreakMode.WordWrap or LineBreakMode.CharacterWrap
            && !float.IsInfinity(maxWidth)
            && maxWidth > 8f;

        foreach (var raw in rawLines)
        {
            if (!shouldWrap || font.MeasureText(raw) <= maxWidth)
            {
                result.Add(raw);
                continue;
            }

            var words = raw.Split(' ');
            var current = string.Empty;
            foreach (var word in words)
            {
                string candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                if (font.MeasureText(candidate) <= maxWidth)
                {
                    current = candidate;
                }
                else
                {
                    if (!string.IsNullOrEmpty(current))
                        result.Add(current);
                    current = word;
                }
            }
            if (!string.IsNullOrEmpty(current))
                result.Add(current);
        }

        if (MaxLines > 0 && result.Count > MaxLines)
            result = result.Take(MaxLines).ToList();

        return result;
    }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        string text = GetEffectiveText();
        double padH = Padding.HorizontalThickness;
        double padV = Padding.VerticalThickness;
        if (string.IsNullOrEmpty(text))
            return new Size(padH, padV);

        using var font = CreateFont(FontSize, IsBold, IsItalic, FontFamily);
        float maxW = double.IsInfinity(widthConstraint) ? float.PositiveInfinity : (float)Math.Max(0, widthConstraint - padH);
        var lines = WrapLines(text, font, maxW);

        float lineHeight = font.Spacing > 0 ? font.Spacing : FontSize * 1.3f;
        float measuredW = 0f;
        foreach (var line in lines)
        {
            measuredW = Math.Max(measuredW, font.MeasureText(line));
        }

        float measuredH = Math.Max(lineHeight, lines.Count * lineHeight);
        return new Size(Math.Ceiling(measuredW + padH + 2), Math.Ceiling(measuredH + padV + 2));
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        string text = GetEffectiveText();
        if (string.IsNullOrEmpty(text))
            return;

        float left = (float)Padding.Left;
        float top = (float)Padding.Top;
        float availW = Math.Max(0, bounds.Width - (float)Padding.HorizontalThickness);
        float availH = Math.Max(0, bounds.Height - (float)Padding.VerticalThickness);

        using var font = CreateFont(FontSize, IsBold, IsItalic, FontFamily);
        using var paint = new SKPaint
        {
            Color = IsEnabled ? TextColor : TextColor.WithAlpha(128),
            IsAntialias = true
        };

        var lines = WrapLines(text, font, availW);
        if (lines.Count == 0)
            return;

        float lineHeight = font.Spacing > 0 ? font.Spacing : FontSize * 1.3f;
        float totalTextHeight = lines.Count * lineHeight;

        float startY = VerticalTextAlignment switch
        {
            TextAlignment.Center => top + (availH - totalTextHeight) / 2f,
            TextAlignment.End => top + availH - totalTextHeight,
            _ => top
        };

        font.GetFontMetrics(out var metrics);
        float baselineOffset = -metrics.Ascent;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            float lineW = font.MeasureText(line);
            float x = HorizontalTextAlignment switch
            {
                TextAlignment.Center => left + (availW - lineW) / 2f,
                TextAlignment.End => left + availW - lineW,
                _ => left
            };
            float y = startY + i * lineHeight + baselineOffset;

            canvas.DrawText(line, x, y, SKTextAlign.Left, font, paint);

            if ((TextDecorations & TextDecorations.Underline) != 0)
            {
                canvas.DrawLine(x, y + 2f, x + lineW, y + 2f, paint);
            }
            if ((TextDecorations & TextDecorations.Strikethrough) != 0)
            {
                canvas.DrawLine(x, y - FontSize * 0.3f, x + lineW, y - FontSize * 0.3f, paint);
            }
        }
    }
}

public sealed class TerminalLabelHandler : TerminalViewHandler<ILabel, TerminalLabelView>
{
    public static IPropertyMapper<ILabel, TerminalLabelHandler> Mapper =
        new PropertyMapper<ILabel, TerminalLabelHandler>(BaseTerminalViewMapper)
        {
            [nameof(ILabel.Text)] = MapText,
            [nameof(Label.FormattedText)] = MapFormattedText,
            [nameof(ILabel.TextColor)] = MapTextColor,
            [nameof(ILabel.Font)] = MapFont,
            [nameof(ILabel.HorizontalTextAlignment)] = MapHorizontalTextAlignment,
            [nameof(ILabel.VerticalTextAlignment)] = MapVerticalTextAlignment,
            [nameof(ILabel.Padding)] = MapPadding,
            [nameof(ILabel.TextDecorations)] = MapTextDecorations,
            [nameof(Label.LineBreakMode)] = MapLineBreakMode,
            [nameof(Label.MaxLines)] = MapMaxLines
        };

    public TerminalLabelHandler() : base(Mapper)
    {
    }

    protected override TerminalLabelView CreatePlatformView() => new();

    public static void MapText(TerminalLabelHandler handler, ILabel label)
    {
        string newText = label.Text ?? string.Empty;
        string oldText = handler.PlatformView.Text;
        if (string.Equals(oldText, newText, StringComparison.Ordinal))
            return;

        handler.PlatformView.Text = newText;
        if (handler.PlatformView.CanUpdateTextWithoutRelayout(oldText, newText))
            handler.PlatformView.Invalidate();
        else
            handler.PlatformView.InvalidateLayout();
    }

    public static void MapFormattedText(TerminalLabelHandler handler, ILabel label)
    {
        if (label is Label l)
        {
            handler.PlatformView.FormattedText = l.FormattedText;
            handler.PlatformView.InvalidateLayout();
        }
    }

    public static void MapTextColor(TerminalLabelHandler handler, ILabel label)
    {
        if (label.TextColor is not null)
            handler.PlatformView.TextColor = TerminalView.ToSKColor(label.TextColor);
        handler.PlatformView.Invalidate();
    }

    public static void MapFont(TerminalLabelHandler handler, ILabel label)
    {
        var font = label.Font;
        handler.PlatformView.FontSize = font.Size > 0 ? (float)font.Size : 14f;
        handler.PlatformView.IsBold = font.Weight >= FontWeight.Bold;
        handler.PlatformView.IsItalic = font.Slant is FontSlant.Italic or FontSlant.Oblique;
        handler.PlatformView.FontFamily = font.Family;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapHorizontalTextAlignment(TerminalLabelHandler handler, ILabel label)
    {
        handler.PlatformView.HorizontalTextAlignment = label.HorizontalTextAlignment;
        handler.PlatformView.Invalidate();
    }

    public static void MapVerticalTextAlignment(TerminalLabelHandler handler, ILabel label)
    {
        handler.PlatformView.VerticalTextAlignment = label.VerticalTextAlignment;
        handler.PlatformView.Invalidate();
    }

    public static void MapPadding(TerminalLabelHandler handler, ILabel label)
    {
        handler.PlatformView.Padding = label.Padding;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapTextDecorations(TerminalLabelHandler handler, ILabel label)
    {
        handler.PlatformView.TextDecorations = label.TextDecorations;
        handler.PlatformView.Invalidate();
    }

    public static void MapLineBreakMode(TerminalLabelHandler handler, ILabel label)
    {
        if (label is Label l)
        {
            handler.PlatformView.LineBreakMode = l.LineBreakMode;
            handler.PlatformView.InvalidateLayout();
        }
    }

    public static void MapMaxLines(TerminalLabelHandler handler, ILabel label)
    {
        if (label is Label l)
        {
            handler.PlatformView.MaxLines = l.MaxLines;
            handler.PlatformView.InvalidateLayout();
        }
    }
}

/// <summary>
/// Interactive Button view supporting mouse click, hover highlight, press feedback, and keyboard Space/Enter.
/// </summary>
public sealed class TerminalButtonView : TerminalView
{
    internal static Thickness DefaultPadding { get; } = new(14, 8);

    public string Text { get; set; } = string.Empty;
    public SKColor TextColor { get; set; } = SKColors.White;
    public SKColor ButtonBackground { get; set; } = new(79, 70, 229);
    public SKColor BorderColor { get; set; } = new(99, 102, 241);
    public float BorderWidth { get; set; } = 1f;
    public float FontSize { get; set; } = 14f;
    public bool IsBold { get; set; } = true;
    public bool IsItalic { get; set; }
    public string? FontFamily { get; set; }
    public Thickness Padding { get; set; } = DefaultPadding;

    public Action? OnPressed { get; set; }
    public Action? OnReleased { get; set; }
    public Action? OnClicked { get; set; }

    public TerminalButtonView()
    {
        IsFocusable = true;
        CornerRadius = 6f;
    }

    protected override bool DrawDefaultFocusRing => false;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        using var font = new SKFont(ResolveTypeface(FontFamily, IsBold, IsItalic), FontSize);
        float textW = font.MeasureText(Text ?? string.Empty);
        double w = textW + Padding.HorizontalThickness + 8;
        double h = Math.Max(34, FontSize * 1.4 + Padding.VerticalThickness);
        return new Size(Math.Ceiling(w), Math.Ceiling(h));
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        var rect = new SKRect(1f, 1f, Math.Max(2f, bounds.Width - 1f), Math.Max(2f, bounds.Height - 1f));
        var bg = BackgroundColor ?? ButtonBackground;

        if (!IsEnabled && bg.Alpha > 0)
        {
            bg = new SKColor(51, 65, 85, bg.Alpha);
        }
        else if (IsPressed)
        {
            bg = new SKColor(
                (byte)Math.Max(0, bg.Red - 28),
                (byte)Math.Max(0, bg.Green - 28),
                (byte)Math.Max(0, bg.Blue - 28),
                bg.Alpha);
        }
        else if (IsHovered)
        {
            bg = new SKColor(
                (byte)Math.Min(255, bg.Red + 22),
                (byte)Math.Min(255, bg.Green + 22),
                (byte)Math.Min(255, bg.Blue + 22),
                bg.Alpha);
        }

        using (var fillPaint = new SKPaint { Color = bg, IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, fillPaint);
        }

        if (BorderWidth > 0)
        {
            using var strokePaint = new SKPaint
            {
                Color = IsHovered ? new SKColor(165, 180, 252, BorderColor.Alpha) : BorderColor,
                StrokeWidth = BorderWidth,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, strokePaint);
        }

        if (!string.IsNullOrEmpty(Text))
        {
            using var font = new SKFont(ResolveTypeface(FontFamily, IsBold, IsItalic), FontSize);
            using var textPaint = new SKPaint
            {
                Color = IsEnabled ? TextColor : TextColor.WithAlpha(128),
                IsAntialias = true
            };
            font.GetFontMetrics(out var m);
            float baselineY = bounds.Height / 2f - (m.Ascent + m.Descent) / 2f;
            canvas.DrawText(Text, bounds.Width / 2f, baselineY, SKTextAlign.Center, font, textPaint);
        }
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (!IsEnabled)
            return false;

        switch (e.Action)
        {
            case TerminalPointerAction.Pressed when e.Button == TerminalMouseButton.Left:
                IsPressed = true;
                OnPressed?.Invoke();
                Invalidate();
                return true;

            case TerminalPointerAction.Released when IsPressed:
                IsPressed = false;
                OnReleased?.Invoke();
                if (e.PixelX >= 0 && e.PixelY >= 0 && e.PixelX <= Frame.Width && e.PixelY <= Frame.Height)
                {
                    OnClicked?.Invoke();
                }
                Invalidate();
                return true;
        }
        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (!IsEnabled)
            return false;

        if (e.Key is ConsoleKey.Enter or ConsoleKey.Spacebar)
        {
            OnPressed?.Invoke();
            OnReleased?.Invoke();
            OnClicked?.Invoke();
            Invalidate();
            return true;
        }
        return false;
    }
}

public sealed class TerminalButtonHandler : TerminalViewHandler<IButton, TerminalButtonView>
{
    public static IPropertyMapper<IButton, TerminalButtonHandler> Mapper =
        new PropertyMapper<IButton, TerminalButtonHandler>(BaseTerminalViewMapper)
        {
            [nameof(ITextButton.Text)] = MapText,
            [nameof(ITextStyle.TextColor)] = MapTextColor,
            [nameof(ITextStyle.Font)] = MapFont,
            [nameof(IButton.Padding)] = MapPadding,
            [nameof(IButtonStroke.StrokeColor)] = MapStrokeColor,
            [nameof(IButtonStroke.StrokeThickness)] = MapStrokeThickness,
            [nameof(IButtonStroke.CornerRadius)] = MapCornerRadius
        };

    public TerminalButtonHandler() : base(Mapper)
    {
    }

    protected override TerminalButtonView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalButtonView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnPressed = () => VirtualView?.Pressed();
        platformView.OnReleased = () => VirtualView?.Released();
        platformView.OnClicked = () => VirtualView?.Clicked();
    }

    protected override void DisconnectHandler(TerminalButtonView platformView)
    {
        platformView.OnPressed = null;
        platformView.OnReleased = null;
        platformView.OnClicked = null;
        base.DisconnectHandler(platformView);
    }

    public static void MapText(TerminalButtonHandler handler, IButton button)
    {
        if (button is ITextButton tb)
        {
            handler.PlatformView.Text = tb.Text ?? string.Empty;
            handler.PlatformView.InvalidateLayout();
        }
    }

    public static void MapTextColor(TerminalButtonHandler handler, IButton button)
    {
        if (button is ITextStyle ts && ts.TextColor is not null)
        {
            handler.PlatformView.TextColor = TerminalView.ToSKColor(ts.TextColor);
            handler.PlatformView.Invalidate();
        }
    }

    public static void MapFont(TerminalButtonHandler handler, IButton button)
    {
        if (button is ITextStyle ts && ts.Font.Size > 0)
        {
            handler.PlatformView.FontSize = (float)ts.Font.Size;
            handler.PlatformView.IsBold = ts.Font.Weight >= FontWeight.Bold;
            handler.PlatformView.IsItalic = ts.Font.Slant is FontSlant.Italic or FontSlant.Oblique;
            handler.PlatformView.FontFamily = ts.Font.Family;
            handler.PlatformView.InvalidateLayout();
        }
    }

    public static void MapPadding(TerminalButtonHandler handler, IButton button)
    {
        // MAUI uses NaN for unset button padding; retain the terminal default on those sides.
        var padding = button.Padding;
        var defaults = TerminalButtonView.DefaultPadding;
        handler.PlatformView.Padding = new Thickness(
            double.IsNaN(padding.Left) ? defaults.Left : padding.Left,
            double.IsNaN(padding.Top) ? defaults.Top : padding.Top,
            double.IsNaN(padding.Right) ? defaults.Right : padding.Right,
            double.IsNaN(padding.Bottom) ? defaults.Bottom : padding.Bottom);
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapStrokeColor(TerminalButtonHandler handler, IButton button)
    {
        if (button.StrokeColor is not null)
            handler.PlatformView.BorderColor = TerminalView.ToSKColor(button.StrokeColor);
        handler.PlatformView.Invalidate();
    }

    public static void MapStrokeThickness(TerminalButtonHandler handler, IButton button)
    {
        if (button.StrokeThickness >= 0)
            handler.PlatformView.BorderWidth = (float)button.StrokeThickness;
        handler.PlatformView.Invalidate();
    }

    public static void MapCornerRadius(TerminalButtonHandler handler, IButton button)
    {
        if (button.CornerRadius >= 0)
            handler.PlatformView.CornerRadius = button.CornerRadius;
        handler.PlatformView.Invalidate();
    }
}

/// <summary>
/// Container view for Border, Frame, and ContentView supporting rounded corners, stroke, and padding.
/// </summary>
public sealed class TerminalBorderView : TerminalView
{
    public Thickness Padding { get; set; }
    public SKColor StrokeColor { get; set; } = new(51, 65, 85);
    public float StrokeThickness { get; set; } = 1f;
    public Func<double, double, Size>? CrossPlatformMeasure { get; set; }
    public Func<Rect, Size>? CrossPlatformArrange { get; set; }

    public TerminalBorderView()
    {
        CornerRadius = 8f;
    }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        if (CrossPlatformMeasure is not null)
            return CrossPlatformMeasure(widthConstraint, heightConstraint);

        double padH = Padding.HorizontalThickness + StrokeThickness * 2;
        double padV = Padding.VerticalThickness + StrokeThickness * 2;
        var s = base.MeasureContent(Math.Max(0, widthConstraint - padH), Math.Max(0, heightConstraint - padV));
        return new Size(s.Width + padH, s.Height + padV);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        if (CrossPlatformArrange is not null)
        {
            CrossPlatformArrange(contentBounds);
            return;
        }

        double insetLeft = Padding.Left + StrokeThickness;
        double insetTop = Padding.Top + StrokeThickness;
        double insetW = Padding.HorizontalThickness + StrokeThickness * 2;
        double insetH = Padding.VerticalThickness + StrokeThickness * 2;

        var inner = new Rect(
            insetLeft,
            insetTop,
            Math.Max(0, contentBounds.Width - insetW),
            Math.Max(0, contentBounds.Height - insetH));

        foreach (var child in Children)
            child.Arrange(inner);
    }

    protected override void OnDrawBackground(SKCanvas canvas, SKRect bounds)
    {
        var rect = new SKRect(
            StrokeThickness / 2f,
            StrokeThickness / 2f,
            Math.Max(1f, bounds.Width - StrokeThickness / 2f),
            Math.Max(1f, bounds.Height - StrokeThickness / 2f));

        if (BackgroundColor is { Alpha: > 0 } bg)
        {
            using var fill = new SKPaint { Color = bg, IsAntialias = true, Style = SKPaintStyle.Fill };
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, fill);
        }

        if (StrokeThickness > 0 && StrokeColor.Alpha > 0)
        {
            using var stroke = new SKPaint
            {
                Color = StrokeColor,
                StrokeWidth = StrokeThickness,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, stroke);
        }
    }
}

public sealed class TerminalBorderHandler : TerminalViewHandler<IBorderView, TerminalBorderView>
{
    public static IPropertyMapper<IBorderView, TerminalBorderHandler> Mapper =
        new PropertyMapper<IBorderView, TerminalBorderHandler>(BaseTerminalViewMapper)
        {
            [nameof(IContentView.Content)] = MapContent,
            [nameof(IPadding.Padding)] = MapPadding,
            [nameof(IBorderStroke.Stroke)] = MapStroke,
            [nameof(IBorderStroke.StrokeThickness)] = MapStroke,
            [nameof(IBorderStroke.Shape)] = MapShape
        };

    public TerminalBorderHandler() : base(Mapper)
    {
    }

    protected override TerminalBorderView CreatePlatformView() => new();

    public override void SetVirtualView(IView view)
    {
        base.SetVirtualView(view);
        PlatformView.CrossPlatformMeasure = VirtualView.CrossPlatformMeasure;
        PlatformView.CrossPlatformArrange = VirtualView.CrossPlatformArrange;
    }

    public static void MapContent(TerminalBorderHandler handler, IBorderView border)
    {
        if (handler.MauiContext is null)
            return;

        handler.PlatformView.ClearChildren();
        if (border.PresentedContent is IView child)
        {
            var ch = child.ToHandler(handler.MauiContext);
            if (ch.PlatformView is TerminalView tv)
                handler.PlatformView.AddChild(tv);
        }
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapPadding(TerminalBorderHandler handler, IBorderView border)
    {
        handler.PlatformView.Padding = border.Padding;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapStroke(TerminalBorderHandler handler, IBorderView border)
    {
        handler.PlatformView.StrokeThickness = (float)Math.Max(0, border.StrokeThickness);
        if (border.Stroke is SolidPaint solid && solid.Color is not null)
            handler.PlatformView.StrokeColor = TerminalView.ToSKColor(solid.Color);
        handler.PlatformView.Invalidate();
    }

    public static void MapShape(TerminalBorderHandler handler, IBorderView border)
    {
        if (border.Shape is RoundRectangle rr)
            handler.PlatformView.CornerRadius = (float)rr.CornerRadius.TopLeft;
#pragma warning disable CS0618 // Preserve corner radius support for legacy Frame controls.
        else if (border is Frame frame)
            handler.PlatformView.CornerRadius = frame.CornerRadius;
#pragma warning restore CS0618
        handler.PlatformView.Invalidate();
    }
}

public sealed class TerminalContentViewHandler : TerminalViewHandler<IContentView, TerminalBorderView>
{
    public static IPropertyMapper<IContentView, TerminalContentViewHandler> Mapper =
        new PropertyMapper<IContentView, TerminalContentViewHandler>(BaseTerminalViewMapper)
        {
            [nameof(IContentView.Content)] = MapContent,
            [nameof(IPadding.Padding)] = MapPadding
        };

    public TerminalContentViewHandler() : base(Mapper)
    {
    }

    protected override TerminalBorderView CreatePlatformView() => new() { StrokeThickness = 0f, CornerRadius = 0f };

    public override void SetVirtualView(IView view)
    {
        base.SetVirtualView(view);
        PlatformView.CrossPlatformMeasure = VirtualView.CrossPlatformMeasure;
        PlatformView.CrossPlatformArrange = VirtualView.CrossPlatformArrange;
    }

    public static void MapContent(TerminalContentViewHandler handler, IContentView view)
    {
        if (handler.MauiContext is null)
            return;

        handler.PlatformView.ClearChildren();
        if (view.PresentedContent is IView child)
        {
            var ch = child.ToHandler(handler.MauiContext);
            if (ch.PlatformView is TerminalView tv)
                handler.PlatformView.AddChild(tv);
        }
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapPadding(TerminalContentViewHandler handler, IContentView view)
    {
        handler.PlatformView.Padding = view.Padding;
        handler.PlatformView.InvalidateLayout();
    }
}

/// <summary>
/// Skia-rendered BoxView and ShapeView.
/// </summary>
public sealed class TerminalShapePlatformView : TerminalView
{
    public SKColor FillColor { get; set; } = SKColors.Transparent;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) => new(40, 40);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        var color = FillColor != SKColors.Transparent ? FillColor : (BackgroundColor ?? SKColors.Transparent);
        if (color.Alpha == 0)
            return;

        using var paint = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
        if (CornerRadius > 0)
            canvas.DrawRoundRect(bounds, CornerRadius, CornerRadius, paint);
        else
            canvas.DrawRect(bounds, paint);
    }
}

public sealed class TerminalShapeViewHandler : TerminalViewHandler<IShapeView, TerminalShapePlatformView>
{
    public static IPropertyMapper<IShapeView, TerminalShapeViewHandler> Mapper =
        new PropertyMapper<IShapeView, TerminalShapeViewHandler>(BaseTerminalViewMapper)
        {
            [nameof(IShapeView.Fill)] = MapFill,
            [nameof(BoxView.Color)] = MapColor,
            [nameof(BoxView.CornerRadius)] = MapCornerRadius
        };

    public TerminalShapeViewHandler() : base(Mapper)
    {
    }

    protected override TerminalShapePlatformView CreatePlatformView() => new();

    public static void MapFill(TerminalShapeViewHandler handler, IShapeView view)
    {
        if (view.Fill is SolidPaint solid && solid.Color is not null)
            handler.PlatformView.FillColor = TerminalView.ToSKColor(solid.Color);
        handler.PlatformView.Invalidate();
    }

    public static void MapColor(TerminalShapeViewHandler handler, IShapeView view)
    {
        if (view is BoxView bv && bv.Color is not null)
            handler.PlatformView.FillColor = TerminalView.ToSKColor(bv.Color);
        handler.PlatformView.Invalidate();
    }

    public static void MapCornerRadius(TerminalShapeViewHandler handler, IShapeView view)
    {
        if (view is BoxView bv)
            handler.PlatformView.CornerRadius = (float)bv.CornerRadius.TopLeft;
        handler.PlatformView.Invalidate();
    }
}

/// <summary>
/// Skia-rendered Image view supporting PNG/JPG/WebP, SVG (via Svg.Skia), FileImageSource,
/// StreamImageSource, and FontImageSource.
/// </summary>
public sealed class TerminalImageView : TerminalView
{
    public SKBitmap? Bitmap { get; set; }
    public Aspect Aspect { get; set; } = Aspect.AspectFit;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        if (Bitmap is null || Bitmap.Width <= 0 || Bitmap.Height <= 0)
        {
            return new Size(
                double.IsInfinity(widthConstraint) ? 48 : widthConstraint,
                double.IsInfinity(heightConstraint) ? 48 : heightConstraint);
        }

        double w = Bitmap.Width;
        double h = Bitmap.Height;

        bool hasW = !double.IsInfinity(widthConstraint) && widthConstraint > 0;
        bool hasH = !double.IsInfinity(heightConstraint) && heightConstraint > 0;

        if (hasW && hasH)
        {
            if (Aspect == Aspect.Fill)
                return new Size(widthConstraint, heightConstraint);

            double scale = Math.Min(widthConstraint / w, heightConstraint / h);
            return new Size(Math.Min(widthConstraint, w * scale), Math.Min(heightConstraint, h * scale));
        }

        if (hasW && w > widthConstraint)
        {
            double ratio = widthConstraint / w;
            return new Size(widthConstraint, h * ratio);
        }

        if (hasH && h > heightConstraint)
        {
            double ratio = heightConstraint / h;
            return new Size(w * ratio, heightConstraint);
        }

        return new Size(w, h);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        if (Bitmap is null || Bitmap.Width <= 0 || Bitmap.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        canvas.Save();
        canvas.ClipRect(bounds);

        SKRect dest = bounds;
        switch (Aspect)
        {
            case Aspect.AspectFit:
            {
                float scale = Math.Min(bounds.Width / Bitmap.Width, bounds.Height / Bitmap.Height);
                float w = Bitmap.Width * scale;
                float h = Bitmap.Height * scale;
                dest = new SKRect(
                    bounds.Left + (bounds.Width - w) / 2f,
                    bounds.Top + (bounds.Height - h) / 2f,
                    bounds.Left + (bounds.Width + w) / 2f,
                    bounds.Top + (bounds.Height + h) / 2f);
                break;
            }
            case Aspect.AspectFill:
            {
                float scale = Math.Max(bounds.Width / Bitmap.Width, bounds.Height / Bitmap.Height);
                float w = Bitmap.Width * scale;
                float h = Bitmap.Height * scale;
                dest = new SKRect(
                    bounds.Left + (bounds.Width - w) / 2f,
                    bounds.Top + (bounds.Height - h) / 2f,
                    bounds.Left + (bounds.Width + w) / 2f,
                    bounds.Top + (bounds.Height + h) / 2f);
                break;
            }
            case Aspect.Center:
            {
                float w = Bitmap.Width;
                float h = Bitmap.Height;
                dest = new SKRect(
                    bounds.Left + (bounds.Width - w) / 2f,
                    bounds.Top + (bounds.Height - h) / 2f,
                    bounds.Left + (bounds.Width + w) / 2f,
                    bounds.Top + (bounds.Height + h) / 2f);
                break;
            }
            case Aspect.Fill:
            default:
                dest = bounds;
                break;
        }

        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawBitmap(Bitmap, dest, paint);
        canvas.Restore();
    }
}

public sealed class TerminalImageHandler : TerminalViewHandler<IImage, TerminalImageView>
{
    public static IPropertyMapper<IImage, TerminalImageHandler> Mapper =
        new PropertyMapper<IImage, TerminalImageHandler>(BaseTerminalViewMapper)
        {
            [nameof(IImage.Source)] = MapSource,
            [nameof(IImage.Aspect)] = MapAspect
        };

    public TerminalImageHandler() : base(Mapper)
    {
    }

    protected override TerminalImageView CreatePlatformView() => new();

    public static void MapAspect(TerminalImageHandler handler, IImage image)
    {
        handler.PlatformView.Aspect = image.Aspect;
        handler.PlatformView.Invalidate();
    }

    public static void MapSource(TerminalImageHandler handler, IImage image)
    {
        handler.LoadSource(image.Source);
    }

    private void LoadSource(IImageSource? source)
    {
        if (source is null)
        {
            PlatformView.Bitmap = null;
            PlatformView.Invalidate();
            return;
        }

        if (source is IFontImageSource fontSource)
        {
            int size = (int)Math.Max(24, fontSource.Font.Size > 0 ? fontSource.Font.Size : 32);
            var typeface = TerminalView.GetCachedTypeface(fontSource.Font.Family,
                fontSource.Font.Weight >= FontWeight.Bold,
                fontSource.Font.Slant is FontSlant.Italic or FontSlant.Oblique,
                MauiContext?.Services.GetService<IFontRegistrar>());
            var bmp = new SKBitmap(size, size);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Transparent);
            using var font = new SKFont(typeface, size * 0.75f);
            using var paint = new SKPaint { Color = TerminalView.ToSKColor(fontSource.Color, SKColors.White), IsAntialias = true };
            canvas.DrawText(fontSource.Glyph ?? "★", size / 2f, size * 0.78f, SKTextAlign.Center, font, paint);
            PlatformView.Bitmap = bmp;
            PlatformView.InvalidateLayout();
            return;
        }

        try
        {
            if (source is IFileImageSource fileSource && !string.IsNullOrWhiteSpace(fileSource.File))
            {
                string? resolvedPath = ResolveFileImagePath(fileSource.File);
                if (resolvedPath is not null)
                {
                    PlatformView.Bitmap = DecodeImageFile(resolvedPath);
                }
                else
                {
                    PlatformView.Bitmap = TryLoadEmbeddedResourceImage(fileSource.File);
                }
            }
            else if (source is IStreamImageSource streamSource)
            {
                using var stream = Task.Run(() => streamSource.GetStreamAsync(CancellationToken.None)).GetAwaiter().GetResult();
                if (stream is not null)
                {
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    ms.Position = 0;

                    var decoded = SKBitmap.Decode(ms);
                    if (decoded is not null)
                    {
                        PlatformView.Bitmap = decoded;
                    }
                    else
                    {
                        ms.Position = 0;
                        using var svg = new SKSvg();
                        if (svg.Load(ms) is { } pic)
                        {
                            int w = (int)Math.Max(32, pic.CullRect.Width);
                            int h = (int)Math.Max(32, pic.CullRect.Height);
                            var bmp = new SKBitmap(w, h);
                            using var c = new SKCanvas(bmp);
                            c.Clear(SKColors.Transparent);
                            c.DrawPicture(pic);
                            PlatformView.Bitmap = bmp;
                        }
                    }
                }
            }
        }
        catch
        {
            // Keep null bitmap if loading fails
        }

        PlatformView.InvalidateLayout();
    }

    internal static string? ResolveFileImagePath(string rawFile)
    {
        string normalized = rawFile.Replace('/', System.IO.Path.DirectorySeparatorChar)
                                   .Replace('\\', System.IO.Path.DirectorySeparatorChar);

        if (File.Exists(normalized))
            return System.IO.Path.GetFullPath(normalized);

        string fileName = System.IO.Path.GetFileName(normalized);
        string baseName = System.IO.Path.GetFileNameWithoutExtension(fileName);
        string ext = System.IO.Path.GetExtension(fileName);

        // Candidate filename variations:
        // 1. Exact requested relative path and filename
        // 2. MAUI Resizetizer convention: Source="foo.png" backed by Resources/Images/foo.svg
        // 3. Extensionless Source="foo" backed by .png, .svg, .jpg, .jpeg, .webp
        var candidateNames = new List<string> { normalized, fileName };
        if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
        {
            candidateNames.Add(baseName + ".svg");
        }
        else if (string.IsNullOrEmpty(ext))
        {
            candidateNames.Add(baseName + ".png");
            candidateNames.Add(baseName + ".svg");
            candidateNames.Add(baseName + ".jpg");
            candidateNames.Add(baseName + ".jpeg");
            candidateNames.Add(baseName + ".webp");
        }

        var searchRoots = new List<string>
        {
            AppContext.BaseDirectory,
            System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "Images"),
            System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "AppIcon"),
            System.IO.Path.Combine(AppContext.BaseDirectory, "Resources"),
            Directory.GetCurrentDirectory(),
            System.IO.Path.Combine(Directory.GetCurrentDirectory(), "Resources", "Images"),
            System.IO.Path.Combine(Directory.GetCurrentDirectory(), "Resources")
        };

        // Also walk up 1-3 parent directories from BaseDirectory (useful during dotnet run / xUnit tests)
        string? parent = AppContext.BaseDirectory;
        for (int i = 0; i < 4 && !string.IsNullOrEmpty(parent); i++)
        {
            parent = System.IO.Path.GetDirectoryName(parent.TrimEnd(System.IO.Path.DirectorySeparatorChar));
            if (!string.IsNullOrEmpty(parent))
            {
                searchRoots.Add(System.IO.Path.Combine(parent, "Resources", "Images"));
            }
        }

        foreach (string root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            foreach (string name in candidateNames)
            {
                string candidate = System.IO.Path.Combine(root, name);
                if (File.Exists(candidate))
                    return System.IO.Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static SKBitmap? DecodeImageFile(string path)
    {
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            using var svg = new SKSvg();
            if (svg.Load(path) is { } pic)
            {
                return RasterizeSvgPicture(pic);
            }
            return null;
        }

        return SKBitmap.Decode(path);
    }

    private static SKBitmap RasterizeSvgPicture(SKPicture pic)
    {
        float rawW = Math.Max(1f, pic.CullRect.Width);
        float rawH = Math.Max(1f, pic.CullRect.Height);

        // Ensure crisp rasterization for small vector icons/badges as well as banners
        float minTarget = 160f;
        float scale = rawW < minTarget && rawH < minTarget
            ? minTarget / Math.Max(rawW, rawH)
            : 1f;

        int w = (int)Math.Max(32, Math.Round(rawW * scale));
        int h = (int)Math.Max(32, Math.Round(rawH * scale));
        var bmp = new SKBitmap(w, h);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.Transparent);
        if (Math.Abs(scale - 1f) > 0.001f)
            c.Scale(scale, scale);
        c.DrawPicture(pic);
        return bmp;
    }

    private static SKBitmap? TryLoadEmbeddedResourceImage(string fileName)
    {
        string shortName = System.IO.Path.GetFileName(fileName);
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic)
                continue;

            string? match = null;
            try
            {
                match = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith(shortName, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                // Ignore assemblies that don't support manifest resource enumeration
            }

            if (match is null)
                continue;

            using var stream = asm.GetManifestResourceStream(match);
            if (stream is null)
                continue;

            if (shortName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                using var svg = new SKSvg();
                if (svg.Load(stream) is { } pic)
                    return RasterizeSvgPicture(pic);
            }
            else
            {
                return SKBitmap.Decode(stream);
            }
        }

        return null;
    }
}

/// <summary>
/// GraphicsView handler using Microsoft.Maui.Graphics.Skia (SkiaCanvas) to render any IDrawable
/// directly into the terminal's offscreen Skia surface and forward pointer interactions.
/// </summary>
public sealed class TerminalGraphicsPlatformView : TerminalView
{
    public IDrawable? Drawable { get; set; }
    public IGraphicsView? GraphicsView { get; set; }

    public override bool HandlesInput => true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 200 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 120 : heightConstraint;
        return new Size(w, h);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        if (Drawable is null || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var skiaCanvas = new TerminalMauiSkiaCanvas(canvas);
        Drawable.Draw(skiaCanvas, new RectF(0, 0, bounds.Width, bounds.Height));
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (GraphicsView is null)
            return false;

        var points = new[] { new PointF(e.PixelX, e.PixelY) };
        switch (e.Action)
        {
            case TerminalPointerAction.Pressed:
                GraphicsView.StartInteraction(points);
                Invalidate();
                return true;
            case TerminalPointerAction.Dragged:
            case TerminalPointerAction.Moved when e.Button != TerminalMouseButton.None:
                GraphicsView.DragInteraction(points);
                Invalidate();
                return true;
            case TerminalPointerAction.Released:
                GraphicsView.EndInteraction(points, true);
                Invalidate();
                return true;
            case TerminalPointerAction.Moved:
                GraphicsView.MoveHoverInteraction(points);
                return true;
        }
        return false;
    }
}

public sealed class TerminalGraphicsViewHandler : TerminalViewHandler<IGraphicsView, TerminalGraphicsPlatformView>
{
    public static IPropertyMapper<IGraphicsView, TerminalGraphicsViewHandler> Mapper =
        new PropertyMapper<IGraphicsView, TerminalGraphicsViewHandler>(BaseTerminalViewMapper)
        {
            [nameof(IGraphicsView.Drawable)] = MapDrawable
        };

    public static CommandMapper<IGraphicsView, TerminalGraphicsViewHandler> CommandMapper =
        new(ViewCommandMapper)
        {
            [nameof(IGraphicsView.Invalidate)] = MapInvalidate
        };

    public TerminalGraphicsViewHandler() : base(Mapper, CommandMapper)
    {
    }

    protected override TerminalGraphicsPlatformView CreatePlatformView() => new();

    public override void SetVirtualView(IView view)
    {
        base.SetVirtualView(view);
        PlatformView.GraphicsView = VirtualView;
    }

    public static void MapDrawable(TerminalGraphicsViewHandler handler, IGraphicsView view)
    {
        handler.PlatformView.Drawable = view.Drawable;
        handler.PlatformView.Invalidate();
    }

    public static void MapInvalidate(TerminalGraphicsViewHandler handler, IGraphicsView view, object? arg)
    {
        handler.PlatformView.Invalidate();
    }
}

/// <summary>
/// Built-in SkiaSharp implementation of <see cref="ICanvas"/> for <see cref="GraphicsView"/> rendering.
/// </summary>
internal sealed class TerminalMauiSkiaCanvas : ICanvas
{
    private readonly SKCanvas _canvas;
    private SKColor _strokeColor = SKColors.White;
    private SKColor _fillColor = SKColors.White;
    private SKColor _fontColor = SKColors.White;
    private float _strokeSize = 1f;
    private float _fontSize = 14f;
    private float _alpha = 1f;

    public TerminalMauiSkiaCanvas(SKCanvas canvas) => _canvas = canvas;

    public float DisplayScale { get; set; } = 1f;
    public float StrokeSize { set => _strokeSize = value; }
    public float MiterLimit { set { } }
    public Color StrokeColor { set => _strokeColor = TerminalView.ToSKColor(value, SKColors.White); }
    public LineCap StrokeLineCap { set { } }
    public LineJoin StrokeLineJoin { set { } }
    public float[] StrokeDashPattern { set { } }
    public float StrokeDashOffset { set { } }
    public Color FillColor { set => _fillColor = TerminalView.ToSKColor(value, SKColors.White); }
    public Color FontColor { set => _fontColor = TerminalView.ToSKColor(value, SKColors.White); }
    public MauiFont Font { set { } }
    public float FontSize { set => _fontSize = value; }
    public float Alpha { set => _alpha = value; }
    public bool Antialias { set { } }
    public BlendMode BlendMode { set { } }

    public void DrawLine(float x1, float y1, float x2, float y2)
    {
        using var p = new SKPaint { Color = _strokeColor.WithAlpha((byte)(_strokeColor.Alpha * _alpha)), StrokeWidth = _strokeSize, IsAntialias = true, Style = SKPaintStyle.Stroke };
        _canvas.DrawLine(x1, y1, x2, y2, p);
    }

    public void DrawArc(float x, float y, float width, float height, float startAngle, float endAngle, bool clockwise, bool closed)
    {
        using var p = new SKPaint { Color = _strokeColor, StrokeWidth = _strokeSize, IsAntialias = true, Style = SKPaintStyle.Stroke };
        _canvas.DrawArc(new SKRect(x, y, x + width, y + height), startAngle, endAngle - startAngle, closed, p);
    }

    public void FillArc(float x, float y, float width, float height, float startAngle, float endAngle, bool clockwise)
    {
        using var p = new SKPaint { Color = _fillColor, IsAntialias = true, Style = SKPaintStyle.Fill };
        _canvas.DrawArc(new SKRect(x, y, x + width, y + height), startAngle, endAngle - startAngle, true, p);
    }

    public void DrawRectangle(float x, float y, float width, float height)
    {
        using var p = new SKPaint { Color = _strokeColor, StrokeWidth = _strokeSize, IsAntialias = true, Style = SKPaintStyle.Stroke };
        _canvas.DrawRect(new SKRect(x, y, x + width, y + height), p);
    }

    public void FillRectangle(float x, float y, float width, float height)
    {
        using var p = new SKPaint { Color = _fillColor, IsAntialias = true, Style = SKPaintStyle.Fill };
        _canvas.DrawRect(new SKRect(x, y, x + width, y + height), p);
    }

    public void DrawRoundedRectangle(float x, float y, float width, float height, float cornerRadius)
    {
        using var p = new SKPaint { Color = _strokeColor, StrokeWidth = _strokeSize, IsAntialias = true, Style = SKPaintStyle.Stroke };
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), cornerRadius, cornerRadius, p);
    }

    public void FillRoundedRectangle(float x, float y, float width, float height, float cornerRadius)
    {
        using var p = new SKPaint { Color = _fillColor, IsAntialias = true, Style = SKPaintStyle.Fill };
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), cornerRadius, cornerRadius, p);
    }

    public void DrawEllipse(float x, float y, float width, float height)
    {
        using var p = new SKPaint { Color = _strokeColor, StrokeWidth = _strokeSize, IsAntialias = true, Style = SKPaintStyle.Stroke };
        _canvas.DrawOval(new SKRect(x, y, x + width, y + height), p);
    }

    public void FillEllipse(float x, float y, float width, float height)
    {
        using var p = new SKPaint { Color = _fillColor, IsAntialias = true, Style = SKPaintStyle.Fill };
        _canvas.DrawOval(new SKRect(x, y, x + width, y + height), p);
    }

    public void DrawString(string value, float x, float y, HorizontalAlignment horizontalAlignment)
    {
        using var font = new SKFont(SKTypeface.Default, _fontSize);
        using var p = new SKPaint { Color = _fontColor, IsAntialias = true };
        var align = horizontalAlignment switch
        {
            HorizontalAlignment.Center => SKTextAlign.Center,
            HorizontalAlignment.Right => SKTextAlign.Right,
            _ => SKTextAlign.Left
        };
        _canvas.DrawText(value ?? string.Empty, x, y, align, font, p);
    }

    public void DrawString(string value, float x, float y, float width, float height, HorizontalAlignment horizontalAlignment, VerticalAlignment verticalAlignment, TextFlow textFlow = TextFlow.ClipBounds, float lineSpacingAdjustment = 0)
    {
        float tx = horizontalAlignment switch
        {
            HorizontalAlignment.Center => x + width / 2f,
            HorizontalAlignment.Right => x + width,
            _ => x
        };
        float ty = verticalAlignment switch
        {
            VerticalAlignment.Center => y + height / 2f + _fontSize * 0.35f,
            VerticalAlignment.Bottom => y + height,
            _ => y + _fontSize
        };
        DrawString(value, tx, ty, horizontalAlignment);
    }

    public void DrawText(IAttributedText value, float x, float y, float width, float height) =>
        DrawString(value?.Text ?? string.Empty, x, y + _fontSize, HorizontalAlignment.Left);

    public void DrawPath(PathF path) { }
    public void FillPath(PathF path, WindingMode windingMode) { }
    public void ClipPath(PathF path, WindingMode windingMode = WindingMode.NonZero) { }
    public void ClipRectangle(float x, float y, float width, float height) => _canvas.ClipRect(new SKRect(x, y, x + width, y + height));
    public void SubtractFromClip(float x, float y, float width, float height) => _canvas.ClipRect(new SKRect(x, y, x + width, y + height), SKClipOperation.Difference);
    public void Rotate(float degrees, float x, float y) => _canvas.RotateDegrees(degrees, x, y);
    public void Rotate(float degrees) => _canvas.RotateDegrees(degrees);
    public void Scale(float sx, float sy) => _canvas.Scale(sx, sy);
    public void Translate(float tx, float ty) => _canvas.Translate(tx, ty);
    public void ConcatenateTransform(System.Numerics.Matrix3x2 transform) { }
    public void SaveState() => _canvas.Save();
    public bool RestoreState() { _canvas.Restore(); return true; }
    public void ResetState() { }
    public void SetShadow(SizeF offset, float blur, Color color) { }
    public void SetFillPaint(Paint paint, RectF rectangle)
    {
        if (paint is SolidPaint sp && sp.Color is not null)
            FillColor = sp.Color;
    }
    public void DrawImage(Microsoft.Maui.Graphics.IImage image, float x, float y, float width, float height) { }
    public SizeF GetStringSize(string value, MauiFont font, float fontSize)
    {
        using var skFont = new SKFont(SKTypeface.Default, fontSize);
        return new SizeF(skFont.MeasureText(value ?? string.Empty), fontSize * 1.25f);
    }
    public SizeF GetStringSize(string value, MauiFont font, float fontSize, HorizontalAlignment horizontalAlignment, VerticalAlignment verticalAlignment) =>
        GetStringSize(value, font, fontSize);
}
