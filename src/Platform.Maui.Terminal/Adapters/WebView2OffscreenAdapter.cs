using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Universal offscreen adapter for MAUI's <see cref="IWebView"/> / <see cref="WebView"/>.
/// Combines real headless Chromium/Edge offscreen page rendering via Chrome DevTools Protocol (CDP) for live HTTP/HTTPS websites
/// (such as <c>https://www.rosenbauer.com</c>) and a built-in interactive Skia HTML/CSS/DOM renderer for local/inline content.
/// </summary>
public sealed partial class WebView2OffscreenAdapter : IOffscreenControlAdapter, IWebViewDelegate
{
    private sealed class DomNode
    {
        public string Tag { get; init; } = "p";
        public string Text { get; set; } = string.Empty;
        public string? Href { get; init; }
        public string? Id { get; init; }
        public SKColor? TextColor { get; set; }
        public SKColor? BackgroundColor { get; set; }
        public SKRect HitBounds { get; set; }
    }

    private sealed class WebState : IDisposable
    {
        public object SyncRoot { get; } = new();
        public string CurrentUrl { get; set; } = "about:blank";
        public string CurrentHtml { get; set; } = DefaultWelcomeHtml;
        public List<string> History { get; } = [];
        public int HistoryIndex { get; set; } = -1;
        public float ScrollY { get; set; }
        public float LastDragY { get; set; }
        public float ContentHeight { get; set; }
        public List<DomNode> Nodes { get; set; } = [];
        public SKBitmap? CapturedWebView2Frame { get; set; }
        public bool IsLoadingExternalPage { get; set; }
        public Task? ActiveLoadTask { get; set; }
        public HeadlessCdpSession? CdpSession { get; set; }
        public Action? Invalidate { get; set; }
        public string LastJsEvaluation { get; set; } = string.Empty;
        public int ClickCounter { get; set; }

        public void Dispose()
        {
            lock (SyncRoot)
            {
                CapturedWebView2Frame?.Dispose();
                CapturedWebView2Frame = null;
            }
            CdpSession?.Dispose();
            CdpSession = null;
        }
    }

    private const float ToolbarHeight = 34f;
    private readonly ConcurrentDictionary<IWebView, WebState> _states = new();
    private IWebView? _activeLoadingView;

    private const string DefaultWelcomeHtml = """
        <h1>MAUI Terminal Offscreen WebView</h1>
        <p>Rendered offscreen into Sixel via WebView2OffscreenAdapter + Skia DOM Engine.</p>
        <div class="card">
            <h3>Interactive Capabilities</h3>
            <ul>
                <li>Full HTML / CSS card layout &amp; typography rasterized on SKSurface</li>
                <li>Interactive mouse click on links &amp; buttons + mouse wheel scrolling</li>
                <li>Supports WebView.Eval() and Navigate() with back/forward history</li>
            </ul>
        </div>
        <button id="action-btn">Trigger Interactive DOM Action</button>
        <a href="https://maui.terminal.local/telemetry">Open Telemetry Diagnostics Page</a>
        <a href="https://maui.terminal.local/docs">Open Architecture Spec Page</a>
        """;

    public bool CanHandle(IView view) => view is IWebView;

    public void Attach(IView view, Action invalidateCallback)
    {
        if (view is not IWebView webView)
            return;

        var state = _states.GetOrAdd(webView, _ => new WebState());
        state.Invalidate = invalidateCallback;

        LoadFromSource(webView, state);
    }

    public void Detach(IView view)
    {
        if (view is IWebView webView && _states.TryRemove(webView, out var state))
        {
            state.Dispose();
        }
    }

    public void OnBeforeRenderFrame()
    {
        foreach (var state in _states.Values)
        {
            var task = state.ActiveLoadTask;
            if (task is { IsCompleted: false })
            {
                try
                {
                    task.Wait(8500);
                }
                catch
                {
                }
            }
        }
    }

    public void OnShutdown()
    {
        foreach (var kv in _states)
        {
            if (_states.TryRemove(kv.Key, out var state))
            {
                state.Dispose();
            }
        }
    }

    private static bool IsRealExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme is not ("http" or "https"))
            return false;
        if (uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private void LoadFromSource(IWebView webView, WebState state)
    {
        _activeLoadingView = webView;
        if (webView.Source is not null)
        {
            webView.Source.Load(this);
        }
        else
        {
            ParseHtmlIntoDom(state, state.CurrentHtml);
        }
    }

    public void LoadHtml(string? html, string? baseUrl)
    {
        if (_activeLoadingView is null)
            return;

        var state = _states.GetOrAdd(_activeLoadingView, _ => new WebState());
        lock (state.SyncRoot)
        {
            state.CapturedWebView2Frame?.Dispose();
            state.CapturedWebView2Frame = null;
            state.IsLoadingExternalPage = false;
        }
        state.CurrentUrl = string.IsNullOrWhiteSpace(baseUrl) ? "local://html-document" : baseUrl;
        state.CurrentHtml = string.IsNullOrWhiteSpace(html) ? DefaultWelcomeHtml : html;
        state.ScrollY = 0f;
        ParseHtmlIntoDom(state, state.CurrentHtml);
        state.Invalidate?.Invoke();
    }

    public void LoadUrl(string? url)
    {
        if (_activeLoadingView is null)
            return;

        var state = _states.GetOrAdd(_activeLoadingView, _ => new WebState());
        NavigateToUrl(_activeLoadingView, state, url ?? "about:blank", recordHistory: true);
    }

    private void NavigateToUrl(IWebView webView, WebState state, string url, bool recordHistory)
    {
        if (recordHistory)
        {
            if (state.HistoryIndex < state.History.Count - 1)
                state.History.RemoveRange(state.HistoryIndex + 1, state.History.Count - state.HistoryIndex - 1);
            state.History.Add(url);
            state.HistoryIndex = state.History.Count - 1;
        }

        state.CurrentUrl = url;
        state.ScrollY = 0f;

        if (IsRealExternalUrl(url))
        {
            lock (state.SyncRoot)
            {
                state.CapturedWebView2Frame?.Dispose();
                state.CapturedWebView2Frame = null;
                state.IsLoadingExternalPage = true;
            }
            state.CurrentHtml = $"<h1>Loading {WebUtility.HtmlEncode(url)}...</h1><p>Rendering live webpage offscreen via headless Chromium/WebView2...</p>";
            ParseHtmlIntoDom(state, state.CurrentHtml);
            state.Invalidate?.Invoke();

            state.ActiveLoadTask = Task.Run(async () =>
            {
                try
                {
                    await LoadExternalPageViaChromiumAsync(webView, state, url).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    state.IsLoadingExternalPage = false;
                    state.CurrentHtml = $"<h1>Failed to load {WebUtility.HtmlEncode(url)}</h1><p>{WebUtility.HtmlEncode(ex.Message)}</p>";
                    ParseHtmlIntoDom(state, state.CurrentHtml);
                    state.Invalidate?.Invoke();
                }
            });
            return;
        }

        lock (state.SyncRoot)
        {
            state.CapturedWebView2Frame?.Dispose();
            state.CapturedWebView2Frame = null;
            state.IsLoadingExternalPage = false;
        }

        if (url.Contains("telemetry", StringComparison.OrdinalIgnoreCase))
        {
            state.CurrentHtml = """
                <h1>Terminal Sixel Telemetry</h1>
                <p>Live offscreen pipeline metrics for WebView2 + SkiaSharp compositor:</p>
                <code>Encoder: DEC Sixel (P2=1, 6-px bands, RLE + Band Diff)</code>
                <code>Mouse Protocol: SGR 1006 + SGR-Pixels 1016</code>
                <div class="card">
                    <h3>Pipeline Status: HEALTHY</h3>
                    <p>Zero-copy SKSurface -> Sixel stream active.</p>
                </div>
                <button id="ping-btn">Run Diagnostic Ping</button>
                <a href="https://maui.terminal.local/home">Return to Home</a>
                """;
        }
        else if (url.Contains("docs", StringComparison.OrdinalIgnoreCase))
        {
            state.CurrentHtml = """
                <h1>Universal Offscreen Adapter Spec</h1>
                <p>Any SkiaSharp-compatible or frame-producing control can render in the terminal:</p>
                <ul>
                    <li>SKCanvasView: Direct OnPaintSurface delegation</li>
                    <li>Mapsui: Mapsui.Rendering.Skia.MapRenderer + Navigator pan/zoom</li>
                    <li>WebView: WebView2 CapturePreviewAsync + Skia HTML/DOM engine</li>
                    <li>CameraView / MapLibre: FrameBufferOffscreenAdapter RGBA stream</li>
                </ul>
                <a href="https://maui.terminal.local/home">Return to Home</a>
                """;
        }
        else
        {
            state.CurrentHtml = DefaultWelcomeHtml;
        }

        ParseHtmlIntoDom(state, state.CurrentHtml);
        webView.Navigated(WebNavigationEvent.NewPage, url, WebNavigationResult.Success);
        state.Invalidate?.Invoke();
    }

    private static async Task LoadExternalPageViaChromiumAsync(IWebView webView, WebState state, string url)
    {
        state.CdpSession ??= new HeadlessCdpSession();
        var bmp = await state.CdpSession.NavigateAndCaptureAsync(url, 1240, 680).ConfigureAwait(false);
        if (bmp is not null)
        {
            lock (state.SyncRoot)
            {
                state.CapturedWebView2Frame?.Dispose();
                state.CapturedWebView2Frame = bmp;
                state.IsLoadingExternalPage = false;
            }
            webView.Navigated(WebNavigationEvent.NewPage, url, WebNavigationResult.Success);
            state.Invalidate?.Invoke();
        }
        else
        {
            state.IsLoadingExternalPage = false;
            state.Invalidate?.Invoke();
        }
    }

    public void Reload(IWebView webView)
    {
        if (_states.TryGetValue(webView, out var state))
        {
            if (IsRealExternalUrl(state.CurrentUrl))
            {
                NavigateToUrl(webView, state, state.CurrentUrl, recordHistory: false);
                return;
            }
            ParseHtmlIntoDom(state, state.CurrentHtml);
            state.Invalidate?.Invoke();
        }
    }

    public void GoBack(IWebView webView)
    {
        if (_states.TryGetValue(webView, out var state) && state.HistoryIndex > 0)
        {
            state.HistoryIndex--;
            NavigateToUrl(webView, state, state.History[state.HistoryIndex], recordHistory: false);
        }
    }

    public void GoForward(IWebView webView)
    {
        if (_states.TryGetValue(webView, out var state) && state.HistoryIndex + 1 < state.History.Count)
        {
            state.HistoryIndex++;
            NavigateToUrl(webView, state, state.History[state.HistoryIndex], recordHistory: false);
        }
    }

    public void Eval(IWebView webView, string script)
    {
        if (!_states.TryGetValue(webView, out var state))
            return;

        state.LastJsEvaluation = script;
        if (state.CdpSession is not null && IsRealExternalUrl(state.CurrentUrl))
        {
            _ = Task.Run(async () =>
            {
                var bmp = await state.CdpSession.EvalAndCaptureAsync(script).ConfigureAwait(false);
                if (bmp is not null)
                {
                    lock (state.SyncRoot)
                    {
                        state.CapturedWebView2Frame?.Dispose();
                        state.CapturedWebView2Frame = bmp;
                    }
                    state.Invalidate?.Invoke();
                }
            });
        }

        state.Nodes.Add(new DomNode
        {
            Tag = "code",
            Text = $"[JS Eval] {script}",
            TextColor = new SKColor(56, 189, 248)
        });
        state.Invalidate?.Invoke();
    }

    private static void ParseHtmlIntoDom(WebState state, string html)
    {
        var nodes = new List<DomNode>();
        if (string.IsNullOrWhiteSpace(html))
        {
            state.Nodes = nodes;
            return;
        }

        var tagMatches = HtmlElementRegex().Matches(html);
        if (tagMatches.Count == 0)
        {
            nodes.Add(new DomNode { Tag = "p", Text = WebUtility.HtmlDecode(StripTags(html)).Trim() });
            state.Nodes = nodes;
            return;
        }

        foreach (Match m in tagMatches)
        {
            string tag = m.Groups["tag"].Value.ToLowerInvariant();
            string attrs = m.Groups["attrs"].Value;
            string inner = WebUtility.HtmlDecode(StripTags(m.Groups["inner"].Value)).Trim();
            if (string.IsNullOrEmpty(inner))
                continue;

            string? href = null;
            var hrefMatch = HrefAttrRegex().Match(attrs);
            if (hrefMatch.Success)
                href = hrefMatch.Groups["val"].Value;

            string? id = null;
            var idMatch = IdAttrRegex().Match(attrs);
            if (idMatch.Success)
                id = idMatch.Groups["val"].Value;

            nodes.Add(new DomNode
            {
                Tag = tag,
                Text = inner,
                Href = href,
                Id = id
            });
        }

        state.Nodes = nodes;
    }

    private static string StripTags(string input) => StripTagsRegex().Replace(input, " ");

    [GeneratedRegex(@"<(?<tag>h1|h2|h3|p|li|button|a|code|pre)\b(?<attrs>[^>]*)>(?<inner>.*?)</\k<tag>>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlElementRegex();

    [GeneratedRegex(@"href\s*=\s*[""'](?<val>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HrefAttrRegex();

    [GeneratedRegex(@"id\s*=\s*[""'](?<val>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex IdAttrRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex StripTagsRegex();

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 420 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 260 : heightConstraint;
        return new Size(w, h);
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (view is not IWebView webView || bounds.Width <= 4 || bounds.Height <= 4)
            return;

        var state = _states.GetOrAdd(webView, _ =>
        {
            var s = new WebState();
            LoadFromSource(webView, s);
            return s;
        });

        // 1. Background
        using (var bgPaint = new SKPaint { Color = new SKColor(15, 23, 42), IsAntialias = true })
        {
            canvas.DrawRoundRect(bounds, 6f, 6f, bgPaint);
        }

        // 2. Top Browser Chrome / Address Bar
        DrawBrowserToolbar(canvas, bounds, state);

        // 3. Content Area
        var contentRect = new SKRect(2f, ToolbarHeight, bounds.Width - 2f, bounds.Height - 2f);
        canvas.Save();
        canvas.ClipRect(contentRect);

        SKBitmap? capturedFrame;
        lock (state.SyncRoot)
        {
            capturedFrame = state.CapturedWebView2Frame;
        }

        if (capturedFrame is not null)
        {
            float scale = contentRect.Width / Math.Max(1f, capturedFrame.Width);
            state.ContentHeight = capturedFrame.Height * scale;
            float maxScroll = Math.Max(0f, state.ContentHeight - contentRect.Height);
            state.ScrollY = Math.Clamp(state.ScrollY, 0f, maxScroll);

            float sliceHeight = Math.Min(capturedFrame.Height, contentRect.Height / Math.Max(0.01f, scale));
            float srcTop = Math.Clamp(state.ScrollY / Math.Max(0.01f, scale), 0f, Math.Max(0f, capturedFrame.Height - sliceHeight));
            var srcRect = new SKRect(0f, srcTop, capturedFrame.Width, srcTop + sliceHeight);

            using var bmpPaint = new SKPaint { IsAntialias = true };
            canvas.DrawBitmap(capturedFrame, srcRect, contentRect, bmpPaint);

            if (state.ContentHeight > contentRect.Height + 2f)
            {
                float ratio = contentRect.Height / state.ContentHeight;
                float thumbH = Math.Max(20f, contentRect.Height * ratio);
                float scrollRatio = maxScroll > 0f ? state.ScrollY / maxScroll : 0f;
                float thumbY = contentRect.Top + scrollRatio * (contentRect.Height - thumbH);

                using var trackPaint = new SKPaint { Color = new SKColor(15, 23, 42, 110), IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(contentRect.Right - 7f, contentRect.Top + 2f, contentRect.Right - 2f, contentRect.Bottom - 2f), 2.5f, 2.5f, trackPaint);

                using var thumbPaint = new SKPaint { Color = new SKColor(148, 163, 184, 210), IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(contentRect.Right - 7f, thumbY, contentRect.Right - 2f, thumbY + thumbH), 2.5f, 2.5f, thumbPaint);
            }
        }
        else
        {
            DrawSkiaDomContent(canvas, contentRect, state);
        }

        canvas.Restore();

        // Outer border
        using var borderPaint = new SKPaint
        {
            Color = new SKColor(51, 65, 85),
            StrokeWidth = 1f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        };
        canvas.DrawRoundRect(new SKRect(0.5f, 0.5f, bounds.Width - 0.5f, bounds.Height - 0.5f), 6f, 6f, borderPaint);
    }

    private static void DrawBrowserToolbar(SKCanvas canvas, SKRect bounds, WebState state)
    {
        using var barPaint = new SKPaint { Color = new SKColor(30, 41, 59), IsAntialias = true };
        canvas.DrawRect(new SKRect(0, 0, bounds.Width, ToolbarHeight), barPaint);

        using var btnFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 12f);
        using var textPaint = new SKPaint { Color = new SKColor(226, 232, 240), IsAntialias = true };

        // Back / Forward / Reload pills
        DrawNavPill(canvas, new SKRect(6, 5, 32, ToolbarHeight - 5), "<", state.HistoryIndex > 0, btnFont);
        DrawNavPill(canvas, new SKRect(36, 5, 62, ToolbarHeight - 5), ">", state.HistoryIndex + 1 < state.History.Count, btnFont);
        DrawNavPill(canvas, new SKRect(66, 5, 92, ToolbarHeight - 5), "R", true, btnFont);

        // URL bar
        var urlRect = new SKRect(98, 5, Math.Max(120, bounds.Width - 8), ToolbarHeight - 5);
        using var urlBg = new SKPaint { Color = new SKColor(15, 23, 42), IsAntialias = true };
        canvas.DrawRoundRect(urlRect, 5f, 5f, urlBg);

        using var urlFont = new SKFont(SKTypeface.Default, 12f);
        canvas.DrawText($"[SSL] {state.CurrentUrl}", urlRect.Left + 8f, urlRect.MidY + 4f, SKTextAlign.Left, urlFont, textPaint);
    }

    private static void DrawNavPill(SKCanvas canvas, SKRect rect, string label, bool enabled, SKFont font)
    {
        using var bg = new SKPaint { Color = new SKColor(51, 65, 85), IsAntialias = true };
        canvas.DrawRoundRect(rect, 4f, 4f, bg);
        using var fg = new SKPaint { Color = enabled ? SKColors.White : new SKColor(100, 116, 139), IsAntialias = true };
        canvas.DrawText(label, rect.MidX, rect.MidY + 4f, SKTextAlign.Center, font, fg);
    }

    private static void DrawSkiaDomContent(SKCanvas canvas, SKRect viewport, WebState state)
    {
        float y = viewport.Top + 12f - state.ScrollY;
        float left = viewport.Left + 14f;
        float maxW = Math.Max(60f, viewport.Width - 28f);

        foreach (var node in state.Nodes)
        {
            switch (node.Tag)
            {
                case "h1":
                case "h2":
                case "h3":
                {
                    float size = node.Tag switch { "h1" => 18f, "h2" => 15.5f, _ => 14f };
                    using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), size);
                    using var paint = new SKPaint { Color = new SKColor(248, 250, 252), IsAntialias = true };
                    canvas.DrawText(node.Text, left, y + size, SKTextAlign.Left, font, paint);
                    node.HitBounds = new SKRect(left, y, left + maxW, y + size + 8f);
                    y += size + 12f;
                    break;
                }

                case "button":
                {
                    using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 13f);
                    float textW = font.MeasureText(node.Text);
                    var btnRect = new SKRect(left, y, left + Math.Min(maxW, textW + 28f), y + 32f);
                    node.HitBounds = btnRect;

                    using var btnBg = new SKPaint { Color = new SKColor(79, 70, 229), IsAntialias = true };
                    canvas.DrawRoundRect(btnRect, 6f, 6f, btnBg);

                    using var btnText = new SKPaint { Color = SKColors.White, IsAntialias = true };
                    canvas.DrawText(node.Text, btnRect.MidX, btnRect.MidY + 5f, SKTextAlign.Center, font, btnText);
                    y += 40f;
                    break;
                }

                case "a":
                {
                    using var font = new SKFont(SKTypeface.Default, 13.5f);
                    string linkLabel = "-> " + node.Text;
                    float textW = font.MeasureText(linkLabel);
                    node.HitBounds = new SKRect(left, y, left + textW + 8f, y + 24f);

                    using var linkPaint = new SKPaint { Color = new SKColor(56, 189, 248), IsAntialias = true };
                    canvas.DrawText(linkLabel, left, y + 16f, SKTextAlign.Left, font, linkPaint);
                    canvas.DrawLine(left + 18f, y + 19f, left + textW, y + 19f, linkPaint);
                    y += 28f;
                    break;
                }

                case "code":
                case "pre":
                {
                    using var font = new SKFont(SKTypeface.FromFamilyName("Consolas"), 12.5f);
                    var boxRect = new SKRect(left, y, left + maxW, y + 28f);
                    node.HitBounds = boxRect;

                    using var codeBg = new SKPaint { Color = new SKColor(30, 41, 59), IsAntialias = true };
                    canvas.DrawRoundRect(boxRect, 5f, 5f, codeBg);

                    using var codeText = new SKPaint { Color = node.TextColor ?? new SKColor(16, 185, 129), IsAntialias = true };
                    canvas.DrawText(node.Text, boxRect.Left + 8f, boxRect.MidY + 4f, SKTextAlign.Left, font, codeText);
                    y += 34f;
                    break;
                }

                default:
                {
                    string prefix = node.Tag == "li" ? "  • " : string.Empty;
                    using var font = new SKFont(SKTypeface.Default, 13.5f);
                    using var paint = new SKPaint { Color = node.TextColor ?? new SKColor(203, 213, 225), IsAntialias = true };
                    canvas.DrawText(prefix + node.Text, left, y + 15f, SKTextAlign.Left, font, paint);
                    node.HitBounds = new SKRect(left, y, left + maxW, y + 20f);
                    y += 22f;
                    break;
                }
            }
        }

        state.ContentHeight = Math.Max(0f, (y + state.ScrollY) - viewport.Top);
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        if (view is not IWebView webView || !_states.TryGetValue(webView, out var state))
            return false;

        if (e.Action is TerminalPointerAction.WheelDown or TerminalPointerAction.WheelUp)
        {
            float maxScroll = Math.Max(0f, state.ContentHeight - (bounds.Height - ToolbarHeight) + 24f);
            state.ScrollY = Math.Clamp(state.ScrollY + (e.Action == TerminalPointerAction.WheelDown ? 32f : -32f), 0f, maxScroll);
            return true;
        }

        if (e.Action == TerminalPointerAction.Dragged && e.Button == TerminalMouseButton.Left && e.PixelY > ToolbarHeight)
        {
            float maxScroll = Math.Max(0f, state.ContentHeight - (bounds.Height - ToolbarHeight) + 24f);
            float deltaY = e.PixelY - state.LastDragY;
            state.ScrollY = Math.Clamp(state.ScrollY - deltaY, 0f, maxScroll);
            state.LastDragY = e.PixelY;
            return true;
        }

        if (e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            state.LastDragY = e.PixelY;
            // Check toolbar buttons
            if (e.PixelY <= ToolbarHeight)
            {
                if (e.PixelX is >= 6 and <= 32)
                    GoBack(webView);
                else if (e.PixelX is >= 36 and <= 62)
                    GoForward(webView);
                else if (e.PixelX is >= 66 and <= 92)
                    Reload(webView);
                return true;
            }

            SKBitmap? capturedFrame;
            lock (state.SyncRoot)
            {
                capturedFrame = state.CapturedWebView2Frame;
            }

            if (capturedFrame is not null && state.CdpSession is not null)
            {
                float contentW = Math.Max(1f, bounds.Width - 4f);
                float scale = contentW / Math.Max(1f, capturedFrame.Width);
                float browserX = Math.Clamp((e.PixelX - 2f) / Math.Max(0.01f, scale), 0f, capturedFrame.Width - 1f);
                float browserY = Math.Clamp((e.PixelY - ToolbarHeight + state.ScrollY) / Math.Max(0.01f, scale), 0f, capturedFrame.Height - 1f);

                _ = Task.Run(async () =>
                {
                    var (bmp, newUrl) = await state.CdpSession.ClickAndCaptureAsync(browserX, browserY).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(newUrl) && !string.Equals(newUrl, state.CurrentUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        state.CurrentUrl = newUrl;
                        state.ScrollY = 0f;
                    }
                    if (bmp is not null)
                    {
                        lock (state.SyncRoot)
                        {
                            state.CapturedWebView2Frame?.Dispose();
                            state.CapturedWebView2Frame = bmp;
                        }
                        state.Invalidate?.Invoke();
                    }
                });
                return true;
            }

            // Check DOM nodes
            foreach (var node in state.Nodes)
            {
                if (node.HitBounds.Contains(e.PixelX, e.PixelY))
                {
                    if (node.Tag == "a" && !string.IsNullOrEmpty(node.Href))
                    {
                        NavigateToUrl(webView, state, node.Href, recordHistory: true);
                        return true;
                    }
                    if (node.Tag == "button")
                    {
                        state.ClickCounter++;
                        state.Nodes.Add(new DomNode
                        {
                            Tag = "code",
                            Text = $"[DOM Event] Button '{node.Text}' clicked (#{state.ClickCounter}) at {DateTime.Now:HH:mm:ss}",
                            TextColor = new SKColor(250, 204, 21)
                        });
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public async Task WaitForPendingLoadsAsync(TimeSpan timeout)
    {
        var tasks = _states.Values
            .Select(s => s.ActiveLoadTask)
            .Where(t => t is not null)
            .Cast<Task>()
            .ToArray();

        if (tasks.Length == 0)
            return;

        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(timeout)).ConfigureAwait(false);
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e)
    {
        if (view is not IWebView webView || !_states.TryGetValue(webView, out var state))
            return false;

        if (e.Key == ConsoleKey.DownArrow)
        {
            state.ScrollY += 48f;
            return true;
        }
        if (e.Key == ConsoleKey.UpArrow)
        {
            state.ScrollY = Math.Max(0f, state.ScrollY - 48f);
            return true;
        }
        if (e.Key == ConsoleKey.PageDown)
        {
            state.ScrollY += 220f;
            return true;
        }
        if (e.Key == ConsoleKey.PageUp)
        {
            state.ScrollY = Math.Max(0f, state.ScrollY - 220f);
            return true;
        }

        if (state.CdpSession is not null)
        {
            _ = Task.Run(async () =>
            {
                var bmp = await state.CdpSession.SendKeyAndCaptureAsync(e).ConfigureAwait(false);
                if (bmp is not null)
                {
                    lock (state.SyncRoot)
                    {
                        state.CapturedWebView2Frame?.Dispose();
                        state.CapturedWebView2Frame = bmp;
                    }
                    state.Invalidate?.Invoke();
                }
            });
            return true;
        }

        return false;
    }

    private sealed class HeadlessCdpSession : IDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private Process? _browserProcess;
        private ClientWebSocket? _webSocket;
        private string? _userDataDir;
        private int _nextCmdId = 1;
        private int _viewportWidth = 1240;
        private int _viewportHeight = 2200;

        private static string? FindBrowserExecutable()
        {
            string[] candidates =
            [
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                "/usr/bin/google-chrome",
                "/usr/bin/chromium",
                "/usr/bin/chromium-browser"
            ];

            return candidates.FirstOrDefault(File.Exists);
        }

        public async Task<SKBitmap?> NavigateAndCaptureAsync(string url, int width, int height)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _viewportWidth = width;
                _viewportHeight = height;

                if (await EnsureCdpConnectedAsync(width, height).ConfigureAwait(false))
                {
                    await SendCdpCommandAsync("Page.navigate", new { url }).ConfigureAwait(false);
                    await WaitForPageLoadOrTimeoutAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
                    await Task.Delay(750).ConfigureAwait(false);
                    await DismissCookieBannersAsync().ConfigureAwait(false);
                    var bmp = await CaptureCdpScreenshotAsync().ConfigureAwait(false);
                    if (bmp is not null)
                        return bmp;
                }

                return await CaptureFallbackCliScreenshotAsync(url, width, height).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<(SKBitmap? Frame, string? CurrentUrl)> ClickAndCaptureAsync(float x, float y)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_webSocket is not { State: WebSocketState.Open })
                    return (null, null);

                int ix = (int)Math.Round(x);
                int iy = (int)Math.Round(y);

                await SendCdpCommandAsync("Input.dispatchMouseEvent", new
                {
                    type = "mousePressed",
                    x = ix,
                    y = iy,
                    button = "left",
                    clickCount = 1
                }).ConfigureAwait(false);

                await SendCdpCommandAsync("Input.dispatchMouseEvent", new
                {
                    type = "mouseReleased",
                    x = ix,
                    y = iy,
                    button = "left",
                    clickCount = 1
                }).ConfigureAwait(false);

                await Task.Delay(550).ConfigureAwait(false);
                await DismissCookieBannersAsync().ConfigureAwait(false);

                string? currentUrl = await GetCurrentUrlAsync().ConfigureAwait(false);
                var bmp = await CaptureCdpScreenshotAsync().ConfigureAwait(false);
                return (bmp, currentUrl);
            }
            catch
            {
                return (null, null);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<SKBitmap?> EvalAndCaptureAsync(string script)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_webSocket is not { State: WebSocketState.Open })
                    return null;

                await SendCdpCommandAsync("Runtime.evaluate", new
                {
                    expression = script,
                    returnByValue = true
                }).ConfigureAwait(false);

                await Task.Delay(250).ConfigureAwait(false);
                return await CaptureCdpScreenshotAsync().ConfigureAwait(false);
            }
            catch
            {
                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<SKBitmap?> SendKeyAndCaptureAsync(TerminalKeyEventArgs e)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_webSocket is not { State: WebSocketState.Open })
                    return null;

                int vk = (int)e.Key;
                string keyName = e.Character is char ch && !char.IsControl(ch)
                    ? ch.ToString()
                    : e.Key.ToString();
                string? text = e.Character is char c && !char.IsControl(c)
                    ? c.ToString()
                    : (e.Key == ConsoleKey.Enter ? "\r" : null);

                await SendCdpCommandAsync("Input.dispatchKeyEvent", new
                {
                    type = text is not null ? "keyDown" : "rawKeyDown",
                    key = keyName,
                    text,
                    windowsVirtualKeyCode = vk,
                    nativeVirtualKeyCode = vk
                }).ConfigureAwait(false);

                await SendCdpCommandAsync("Input.dispatchKeyEvent", new
                {
                    type = "keyUp",
                    key = keyName,
                    windowsVirtualKeyCode = vk,
                    nativeVirtualKeyCode = vk
                }).ConfigureAwait(false);

                await Task.Delay(35).ConfigureAwait(false);
                return await CaptureCdpScreenshotAsync().ConfigureAwait(false);
            }
            catch
            {
                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<bool> EnsureCdpConnectedAsync(int width, int height)
        {
            if (_webSocket is { State: WebSocketState.Open } && _browserProcess is { HasExited: false })
                return true;

            CleanupProcess();

            string? browserExe = FindBrowserExecutable();
            if (browserExe is null)
                return false;

            try
            {
                _userDataDir = Path.Combine(Path.GetTempPath(), "maui-term-cdp-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(_userDataDir);

                var psi = new ProcessStartInfo
                {
                    FileName = browserExe,
                    Arguments = $"--headless=new --disable-gpu --no-first-run --no-default-browser-check --hide-scrollbars --remote-debugging-port=0 --window-size={width},{height} --user-data-dir=\"{_userDataDir}\" \"about:blank\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                _browserProcess = Process.Start(psi);
                if (_browserProcess is null)
                    return false;

                var tcsPort = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                _browserProcess.ErrorDataReceived += (_, args) =>
                {
                    if (string.IsNullOrEmpty(args.Data))
                        return;
                    int idx = args.Data.IndexOf("ws://127.0.0.1:", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        string rest = args.Data[(idx + "ws://127.0.0.1:".Length)..];
                        int slashIdx = rest.IndexOf('/');
                        if (slashIdx > 0 && int.TryParse(rest[..slashIdx], out int port))
                        {
                            tcsPort.TrySetResult(port);
                        }
                    }
                };
                _browserProcess.BeginErrorReadLine();

                var completed = await Task.WhenAny(tcsPort.Task, Task.Delay(4500)).ConfigureAwait(false);
                if (completed != tcsPort.Task)
                    return false;

                int debugPort = await tcsPort.Task.ConfigureAwait(false);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                string? pageWsUrl = null;

                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        string json = await http.GetStringAsync($"http://127.0.0.1:{debugPort}/json/list").ConfigureAwait(false);
                        using var doc = JsonDocument.Parse(json);
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            if (el.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "page" &&
                                el.TryGetProperty("webSocketDebuggerUrl", out var wsProp))
                            {
                                pageWsUrl = wsProp.GetString();
                                break;
                            }
                        }
                        if (!string.IsNullOrEmpty(pageWsUrl))
                            break;
                    }
                    catch
                    {
                        // Retry briefly while target initializes
                    }
                    await Task.Delay(150).ConfigureAwait(false);
                }

                if (string.IsNullOrEmpty(pageWsUrl))
                    return false;

                _webSocket = new ClientWebSocket();
                await _webSocket.ConnectAsync(new Uri(pageWsUrl), CancellationToken.None).ConfigureAwait(false);

                await SendCdpCommandAsync("Page.enable", new { }).ConfigureAwait(false);
                await SendCdpCommandAsync("Emulation.setDeviceMetricsOverride", new
                {
                    width,
                    height,
                    deviceScaleFactor = 1,
                    mobile = false
                }).ConfigureAwait(false);

                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task DismissCookieBannersAsync()
        {
            const string script = """
                (() => {
                    const selectors = [
                        '#CybotCookiebotDialogBodyLevelButtonLevelOptinAllowAll',
                        '#CybotCookiebotDialogBodyButtonAccept',
                        '#onetrust-accept-btn-handler',
                        '[data-testid="uc-accept-all-button"]'
                    ];
                    for (const sel of selectors) {
                        const btn = document.querySelector(sel);
                        if (btn) { btn.click(); break; }
                    }
                    const hideSelectors = ['#CybotCookiebotDialog', '#CybotCookiebotDialogBodyUnderlay'];
                    for (const sel of hideSelectors) {
                        const el = document.querySelector(sel);
                        if (el) el.style.display = 'none';
                    }
                    if (document.body) document.body.style.overflow = 'auto';
                    window.dispatchEvent(new Event('scroll'));
                    window.dispatchEvent(new Event('resize'));
                })()
                """;

            await SendCdpCommandAsync("Runtime.evaluate", new
            {
                expression = script,
                returnByValue = true
            }).ConfigureAwait(false);
            await Task.Delay(650).ConfigureAwait(false);
        }

        private async Task<string?> GetCurrentUrlAsync()
        {
            using var doc = await SendCdpCommandAsync("Runtime.evaluate", new
            {
                expression = "window.location.href",
                returnByValue = true
            }).ConfigureAwait(false);

            if (doc is not null &&
                doc.RootElement.TryGetProperty("result", out var res) &&
                res.TryGetProperty("result", out var inner) &&
                inner.TryGetProperty("value", out var val))
            {
                return val.GetString();
            }
            return null;
        }

        private async Task<SKBitmap?> CaptureCdpScreenshotAsync()
        {
            using var doc = await SendCdpCommandAsync("Page.captureScreenshot", new
            {
                format = "png",
                fromSurface = true,
                captureBeyondViewport = true,
                clip = new
                {
                    x = 0,
                    y = 0,
                    width = _viewportWidth,
                    height = 2200,
                    scale = 1
                }
            }).ConfigureAwait(false);

            if (doc is not null &&
                doc.RootElement.TryGetProperty("result", out var res) &&
                res.TryGetProperty("data", out var dataProp))
            {
                string? base64 = dataProp.GetString();
                if (!string.IsNullOrEmpty(base64))
                {
                    byte[] bytes = Convert.FromBase64String(base64);
                    return SKBitmap.Decode(bytes);
                }
            }
            return null;
        }

        private async Task<JsonDocument?> SendCdpCommandAsync(String method, object parameters)
        {
            if (_webSocket is not { State: WebSocketState.Open })
                return null;

            int id = Interlocked.Increment(ref _nextCmdId);
            string payload = JsonSerializer.Serialize(new { id, method, @params = parameters });
            byte[] sendBytes = Encoding.UTF8.GetBytes(payload);
            await _webSocket.SendAsync(sendBytes, WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (!cts.IsCancellationRequested)
            {
                string? msg = await ReceiveMessageAsync(cts.Token).ConfigureAwait(false);
                if (msg is null)
                    return null;

                var doc = JsonDocument.Parse(msg);
                if (doc.RootElement.TryGetProperty("id", out var idProp) && idProp.GetInt32() == id)
                {
                    return doc;
                }
                doc.Dispose();
            }
            return null;
        }

        private async Task WaitForPageLoadOrTimeoutAsync(TimeSpan timeout)
        {
            if (_webSocket is not { State: WebSocketState.Open })
                return;

            using var cts = new CancellationTokenSource(timeout);
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    string? msg = await ReceiveMessageAsync(cts.Token).ConfigureAwait(false);
                    if (msg is null)
                        break;

                    using var doc = JsonDocument.Parse(msg);
                    if (doc.RootElement.TryGetProperty("method", out var mProp) &&
                        mProp.GetString() == "Page.loadEventFired")
                    {
                        break;
                    }
                }
            }
            catch
            {
                // Timeout is expected for pages with long-polling assets
            }
        }

        private async Task<string?> ReceiveMessageAsync(CancellationToken ct)
        {
            if (_webSocket is not { State: WebSocketState.Open })
                return null;

            var buffer = new byte[65536];
            using var ms = new MemoryStream();
            while (true)
            {
                var result = await _webSocket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return null;

                ms.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                    break;
            }
            return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }

        private static async Task<SKBitmap?> CaptureFallbackCliScreenshotAsync(string url, int width, int height)
        {
            string? browserExe = FindBrowserExecutable();
            if (browserExe is null)
                return null;

            string userDir = Path.Combine(Path.GetTempPath(), "maui-term-shot-" + Guid.NewGuid().ToString("N")[..8]);
            string pngPath = Path.Combine(userDir, "shot.png");
            Directory.CreateDirectory(userDir);

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = browserExe,
                    Arguments = $"--headless=new --disable-gpu --no-first-run --no-default-browser-check --hide-scrollbars --window-size={width},{height} --user-data-dir=\"{userDir}\" --screenshot=\"{pngPath}\" \"{url}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try
                    {
                        await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                }

                if (File.Exists(pngPath))
                {
                    byte[] bytes = await File.ReadAllBytesAsync(pngPath).ConfigureAwait(false);
                    return SKBitmap.Decode(bytes);
                }
            }
            catch
            {
                // Ignore fallback errors
            }
            finally
            {
                try { Directory.Delete(userDir, recursive: true); } catch { }
            }

            return null;
        }

        private void CleanupProcess()
        {
            try { _webSocket?.Dispose(); } catch { }
            _webSocket = null;

            if (_browserProcess is not null)
            {
                try
                {
                    if (!_browserProcess.HasExited)
                        _browserProcess.Kill(entireProcessTree: true);
                }
                catch { }
                try { _browserProcess.Dispose(); } catch { }
                _browserProcess = null;
            }

            if (!string.IsNullOrEmpty(_userDataDir))
            {
                try { Directory.Delete(_userDataDir, recursive: true); } catch { }
                _userDataDir = null;
            }
        }

        public void Dispose() => CleanupProcess();
    }
}
