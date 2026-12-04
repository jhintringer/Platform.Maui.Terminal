using System.Text;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Hosting;
using Platform.Maui.Terminal.Adapters;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Essentials.Hosting;
using Platform.Maui.Terminal.Hosting;
using Platform.Maui.Terminal.Platform;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;
using Xunit;

namespace Platform.Maui.Terminal.Tests;

public sealed class SixelFrameEncoderTests
{
    [Fact]
    public void EncodeFrame_ProducesValidSixelDcsFrameAndSupportsBandDiffing()
    {
        var encoder = new SixelFrameEncoder { EnableBandDiffing = true };
        using var bitmap = new SKBitmap(new SKImageInfo(120, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(15, 23, 42));

        using var rectPaint = new SKPaint { Color = new SKColor(56, 189, 248), Style = SKPaintStyle.Fill };
        canvas.DrawRect(new SKRect(10, 8, 80, 30), rectPaint);

        // First full frame
        string frame1 = encoder.EncodeToString(bitmap, forceFullFrame: true);
        Assert.Contains("\x1b[?2026h", frame1);
        Assert.Contains("\x1bP0;0;0q\"1;1;120;48", frame1);
        Assert.Contains("\x1b\\", frame1);
        Assert.Contains("\x1b[?2026l", frame1);

        // Second identical frame with band diffing enabled should skip emission completely
        string frame2 = encoder.EncodeToString(bitmap, forceFullFrame: false);
        Assert.Equal(string.Empty, frame2);

        // Modify top-left pixel -> complete updated frame is emitted so Sixel terminals replace the frame cleanly
        canvas.DrawRect(new SKRect(2, 1, 14, 4), new SKPaint { Color = SKColors.Red });
        string frame3 = encoder.EncodeToString(bitmap, forceFullFrame: false);
        Assert.NotEmpty(frame3);
        Assert.Contains("\x1bP0;0;0q\"1;1;120;48", frame3);
        Assert.Contains("\x1b\\", frame3);
    }
}

public sealed class TerminalInputParserTests
{
    [Theory]
    [InlineData("\x1b[?62;4;22c", true)]
    [InlineData("\x1b[?64;1;4c", true)]
    [InlineData("\x1b[?62;1;22c", false)]
    [InlineData("\x1b[?62;14;24c", false)]
    [InlineData("\x1b[?4c", false)]
    public void Parse_PrimaryDeviceAttributesDetectsExactSixelCapability(string response, bool supported)
    {
        var parser = new TerminalInputParser();
        var keys = new List<TerminalKeyEventArgs>();
        parser.KeyEvent += (_, e) => keys.Add(e);

        parser.Feed(response);

        Assert.Equal(supported, parser.SixelSupported);
        Assert.Empty(keys);
    }

    [Theory]
    [InlineData("\x1b[>0;4;0c")]
    [InlineData("\x1b[?62;bad;4c")]
    [InlineData("\x1b[?62;;4c")]
    [InlineData("\x1b[?c")]
    public void Parse_InvalidOrSecondaryDeviceAttributesDoesNotConfirmSixel(string response)
    {
        var parser = new TerminalInputParser();
        parser.Feed(response);
        Assert.Null(parser.SixelSupported);
    }

    [Fact]
    public void Parse_SplitDeviceAttributesWaitsForCompleteResponse()
    {
        var parser = new TerminalInputParser();
        var keys = new List<TerminalKeyEventArgs>();
        parser.KeyEvent += (_, e) => keys.Add(e);

        parser.Feed("\x1b[?62;");
        Assert.Null(parser.SixelSupported);
        parser.Feed("4;22");
        Assert.Null(parser.SixelSupported);
        parser.Feed("cA");

        Assert.True(parser.SixelSupported);
        Assert.Single(keys);
        Assert.Equal('A', keys[0].Character);
    }

    [Fact]
    public void Parse_HandlesSplitSgrMouseAcrossChunksWithoutLeakingKeyEvents()
    {
        var parser = new TerminalInputParser
        {
            Geometry = new TerminalGeometry(120, 40, 1200, 800)
        };

        var mouseEvents = new List<TerminalPointerEventArgs>();
        var keyEvents = new List<TerminalKeyEventArgs>();
        parser.PointerEvent += (_, e) => mouseEvents.Add(e);
        parser.KeyEvent += (_, e) => keyEvents.Add(e);

        // Feed split SGR mouse move sequence across 3 chunks
        parser.Feed("\x1b[<35;");
        parser.Feed("42;");
        parser.Feed("15M");

        Assert.Empty(keyEvents);
        Assert.Single(mouseEvents);
        Assert.Equal(TerminalPointerAction.Moved, mouseEvents[0].Action);
    }
    [Fact]
    public void Parse_DecodesSgr1006CellMouseAndSgr1016PixelMouseAndWheel()
    {
        var parser = new TerminalInputParser
        {
            Geometry = new TerminalGeometry(100, 40, 1000, 800), // 10px x 20px per cell
            PixelMouseActive = false
        };

        var mouseEvents = new List<TerminalPointerEventArgs>();
        parser.PointerEvent += (_, e) => mouseEvents.Add(e);

        // SGR 1006 left press at col 5, row 3 -> (45px, 50px)
        parser.Feed("\x1b[<0;5;3M");

        Assert.Single(mouseEvents);
        Assert.Equal(TerminalPointerAction.Pressed, mouseEvents[0].Action);
        Assert.Equal(TerminalMouseButton.Left, mouseEvents[0].Button);
        Assert.InRange(mouseEvents[0].PixelX, 40f, 50f);
        Assert.InRange(mouseEvents[0].PixelY, 40f, 60f);

        // SGR 1016 pixel drag at 1-based (325px, 412px) -> 0-based (324px, 411px)
        parser.PixelMouseActive = true;
        parser.Feed("\x1b[<32;325;412M");

        Assert.Equal(2, mouseEvents.Count);
        Assert.Equal(TerminalPointerAction.Dragged, mouseEvents[1].Action);
        Assert.Equal(324f, mouseEvents[1].PixelX);
        Assert.Equal(411f, mouseEvents[1].PixelY);

        // Scroll wheel down (cb=65)
        parser.Feed("\x1b[<65;200;150M");

        Assert.Equal(3, mouseEvents.Count);
        Assert.Equal(TerminalPointerAction.WheelDown, mouseEvents[2].Action);
        Assert.True(mouseEvents[2].WheelDelta < 0);
    }

    [Fact]
    public void Parse_DecodesXtwinopsResizeAndKeyboardSequences()
    {
        var parser = new TerminalInputParser
        {
            Geometry = new TerminalGeometry(80, 24, 640, 384)
        };

        var resizes = new List<TerminalGeometry>();
        var keys = new List<TerminalKeyEventArgs>();
        parser.ResizeDetected += (_, e) => resizes.Add(e.Geometry);
        parser.KeyEvent += (_, e) => keys.Add(e);

        parser.Feed("\x1b[4;900;1440t\x1b[Z\x1b[AA");

        Assert.Single(resizes);
        Assert.Equal(1440, resizes[0].PixelWidth);
        Assert.Equal(900, resizes[0].PixelHeight);

        Assert.Equal(3, keys.Count);
        Assert.Equal(ConsoleKey.Tab, keys[0].Key);
        Assert.True(keys[0].Shift);
        Assert.Equal(ConsoleKey.UpArrow, keys[1].Key);
        Assert.Equal('A', keys[2].Character);
        Assert.True(keys[2].IsTextInput);
    }
}

public sealed class EndToEndTerminalMauiTests
{
    private sealed class TestTerminalApp : TerminalMauiApplication
    {
        private readonly Func<Page> _pageFactory;
        private readonly Action<TerminalOptions>? _configureOptions;

        public TestTerminalApp(Func<Page> pageFactory, Action<TerminalOptions>? configureOptions = null)
        {
            _pageFactory = pageFactory;
            _configureOptions = configureOptions;
        }

        protected override MauiApp CreateMauiApp()
        {
            TestDynamicApp.PageFactory = _pageFactory;
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiAppTerminal<TestDynamicApp>(_configureOptions)
                .AddTerminalEssentials();
            return builder.Build();
        }
    }

    private sealed class TestDynamicApp : Application
    {
        public static Func<Page>? PageFactory { get; set; }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var page = PageFactory?.Invoke() ?? new ContentPage();
            return new Window(page) { Title = "Test Terminal Window" };
        }
    }

    [Fact]
    public void FullViewportLayout_FillsEntireTerminalAndReactsToTerminalResizes()
    {
        ContentPage? page = null;
        Grid? rootGrid = null;

        using var app = new TestTerminalApp(() =>
        {
            rootGrid = new Grid
            {
                RowDefinitions =
                {
                    new RowDefinition(GridLength.Auto),
                    new RowDefinition(GridLength.Star)
                }
            };
            rootGrid.Add(new Label { Text = "Header" }, 0, 0);
            rootGrid.Add(new Border { BackgroundColor = Colors.DarkSlateBlue }, 0, 1);

            page = new ContentPage { Title = "ResizePage", Content = rootGrid };
            return page;
        });

        using var output = new MemoryStream();
        app.Initialize(1280, 720, output);

        string sixel1 = app.RenderSingleSixelFrame(forceFullFrame: true);
        Assert.Contains("\"1;1;1280;720", sixel1);
        Assert.NotNull(page);
        Assert.NotNull(rootGrid);
        Assert.Equal(1280, page!.Frame.Width, 1);
        Assert.Equal(720, page!.Frame.Height, 1);
        var layoutHandler = Assert.IsAssignableFrom<ILayoutHandler>(rootGrid.Handler);
        Assert.Same(rootGrid.Handler.PlatformView, layoutHandler.PlatformView);

        // Now simulate terminal resize to 1600x900
        app.Compositor.Resize(new TerminalGeometry(200, 56, 1600, 900));
        string sixel2 = app.RenderSingleSixelFrame(forceFullFrame: true);

        Assert.Contains("\"1;1;1600;900", sixel2);
        Assert.Equal(1600, page.Frame.Width, 1);
        Assert.Equal(900, page.Frame.Height, 1);
        Assert.Equal(1600, rootGrid!.Frame.Width, 1);
    }

    [Theory]
    [InlineData("Normal")]
    [InlineData("Hovered")]
    [InlineData("Pressed")]
    [InlineData("Disabled")]
    [InlineData("Focused")]
    public void TransparentButton_DoesNotPaintChrome_InAnyInputState(string state)
    {
        Button? button = null;
        int presses = 0;
        int releases = 0;
        int clicks = 0;
        using var app = new TestTerminalApp(() =>
        {
            button = new Button
            {
                BackgroundColor = Colors.Transparent,
                BorderColor = Colors.Transparent,
                BorderWidth = 0,
                CornerRadius = 0,
                Padding = Thickness.Zero,
                WidthRequest = 80,
                HeightRequest = 80,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            };
            button.Pressed += (_, _) => presses++;
            button.Released += (_, _) => releases++;
            button.Clicked += (_, _) => clicks++;
            return new ContentPage { BackgroundColor = Colors.DarkGreen, Content = button };
        });

        using var output = new MemoryStream();
        app.Initialize(200, 200, output);
        app.RenderSingleFrame();
        var view = (global::Platform.Maui.Terminal.Handlers.TerminalButtonView)button!.Handler!.PlatformView!;
        Assert.Equal(0f, view.BorderWidth);
        Assert.Equal(0f, view.CornerRadius);

        if (state is "Hovered" or "Pressed")
        {
            app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
            {
                Action = TerminalPointerAction.Moved,
                Button = TerminalMouseButton.None,
                PixelX = view.ScreenBounds.MidX,
                PixelY = view.ScreenBounds.MidY
            });
            Assert.True(view.IsHovered);
        }
        if (state == "Pressed")
        {
            app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
            {
                Action = TerminalPointerAction.Pressed,
                Button = TerminalMouseButton.Left,
                PixelX = view.ScreenBounds.MidX,
                PixelY = view.ScreenBounds.MidY
            });
            Assert.True(view.IsPressed);
        }
        if (state == "Disabled")
        {
            button.IsEnabled = false;
            Assert.False(view.IsEnabled);
        }

        if (state == "Focused")
        {
            app.Compositor.FocusManager.SetFocus(view);
            Assert.True(view.IsFocused);
            Assert.True(view.IsFocusable);
        }
        using var frame = app.RenderSingleFrame();
        var bounds = view.ScreenBounds;
        for (int y = (int)bounds.Top; y < (int)bounds.Bottom; y++)
        {
            for (int x = (int)bounds.Left; x < (int)bounds.Right; x++)
                Assert.Equal(SKColors.DarkGreen, frame.GetPixel(x, y));
        }

        if (state != "Pressed")
        {
            view.OnPointerEvent(new TerminalPointerEventArgs
            {
                Action = TerminalPointerAction.Pressed,
                Button = TerminalMouseButton.Left,
                PixelX = 40,
                PixelY = 40
            });
        }
        view.OnPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Released,
            Button = TerminalMouseButton.Left,
            PixelX = 40,
            PixelY = 40
        });
        if (state == "Focused")
            app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.Enter });
        else
            view.OnKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.Enter });
        Assert.Equal(state == "Disabled" ? 0 : 2, presses);
        Assert.Equal(state == "Disabled" ? 0 : 2, releases);
        Assert.Equal(state == "Disabled" ? 0 : 2, clicks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PointerGestures_RaiseHoverEventsCommandsAndVisualStates_DuringCapture(bool useButton)
    {
        View? input = null;
        ContentView? control = null;
        var events = new List<string>();
        var commands = new List<string>();
        Point? position = null;
        Point? parentPosition = null;
        using var app = new TestTerminalApp(() =>
        {
            input = useButton ? new Button { BackgroundColor = Colors.Transparent, BorderWidth = 0 } : new Border();
            input.WidthRequest = 80;
            input.HeightRequest = 80;
            control = new ContentView
            {
                Content = input,
                BackgroundColor = Colors.DarkGreen,
                WidthRequest = 80,
                HeightRequest = 80,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            };
            VisualStateManager.SetVisualStateGroups(control, new VisualStateGroupList
            {
                new VisualStateGroup
                {
                    Name = "CommonStates",
                    States =
                    {
                        new VisualState { Name = "Normal" },
                        new VisualState
                        {
                            Name = "PointerOver",
                            Setters = { new Setter { Property = VisualElement.BackgroundColorProperty, Value = Colors.Blue } }
                        }
                    }
                }
            });
            var pointer = new PointerGestureRecognizer
            {
                PointerEnteredCommand = new Command<string>(parameter => commands.Add(parameter)),
                PointerEnteredCommandParameter = "enter-command",
                PointerExitedCommand = new Command<string>(parameter => commands.Add(parameter)),
                PointerExitedCommandParameter = "exit-command"
            };
            pointer.PointerEntered += (sender, e) =>
            {
                Assert.Same(input, sender);
                position = e.GetPosition(input);
                parentPosition = e.GetPosition(control);
                events.Add("enter");
                VisualStateManager.GoToState(control, "PointerOver");
            };
            pointer.PointerMoved += (_, _) => events.Add("move");
            pointer.PointerExited += (_, _) =>
            {
                events.Add("exit");
                VisualStateManager.GoToState(control, "Normal");
            };
            input.GestureRecognizers.Add(pointer);
            return new ContentPage { Content = control };
        });
        using var output = new MemoryStream();
        app.Initialize(200, 200, output);
        app.RenderSingleFrame();
        var view = (TerminalView)input!.Handler!.PlatformView!;
        var bounds = view.ScreenBounds;
        void Dispatch(TerminalPointerAction action, bool inside = true) => app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = action,
            Button = action == TerminalPointerAction.Moved ? TerminalMouseButton.None : TerminalMouseButton.Left,
            PixelX = inside ? bounds.Left + 10 : 0,
            PixelY = inside ? bounds.Top + 15 : 0
        });

        Dispatch(TerminalPointerAction.Moved);
        Assert.Equal(new[] { "enter", "move" }, events);
        Assert.Equal(new Point(10, 15), position);
        var parentView = (TerminalView)control!.Handler!.PlatformView!;
        Assert.Equal(new Point(bounds.Left + 10 - parentView.ScreenBounds.Left, bounds.Top + 15 - parentView.ScreenBounds.Top), parentPosition);
        Assert.Equal(Colors.Blue, control.BackgroundColor);
        var hoveredFrame = app.RenderSingleFrame();
        Assert.Equal(SKColors.Blue, hoveredFrame.GetPixel((int)bounds.MidX, (int)bounds.MidY));
        Dispatch(TerminalPointerAction.Moved);
        Assert.Equal(new[] { "enter", "move", "move" }, events);
        Dispatch(TerminalPointerAction.Pressed);
        Assert.Same(view, app.Compositor.FocusManager.CapturedView);
        Dispatch(TerminalPointerAction.Dragged, false);
        Assert.Equal(new[] { "enter", "move", "move", "exit" }, events);
        Assert.Equal(Colors.DarkGreen, control.BackgroundColor);
        Assert.False(view.IsHovered);
        Dispatch(TerminalPointerAction.Released, false);
        Assert.Null(app.Compositor.FocusManager.CapturedView);
        Assert.Equal(new[] { "enter-command", "exit-command" }, commands);
        Dispatch(TerminalPointerAction.Moved);
        Assert.Equal(Colors.Blue, control.BackgroundColor);
        Assert.Equal(new[] { "enter", "move", "move", "exit", "enter", "move" }, events);
        input.IsEnabled = false;
        Dispatch(TerminalPointerAction.Moved);
        Assert.Equal("exit", events[^1]);
        Assert.Equal(Colors.DarkGreen, control.BackgroundColor);
    }

    [Fact]
    public void PointerGestures_PreserveAncestorHover_WhenMovingBetweenChildren()
    {
        Grid? parent = null;
        Button? first = null;
        Button? second = null;
        int entered = 0;
        int exited = 0;
        using var app = new TestTerminalApp(() =>
        {
            first = new Button { Text = "First" };
            second = new Button { Text = "Second" };
            Grid.SetColumn(second, 1);
            parent = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }, Children = { first, second } };
            var pointer = new PointerGestureRecognizer();
            pointer.PointerEntered += (_, _) => entered++;
            pointer.PointerExited += (_, _) => exited++;
            parent.GestureRecognizers.Add(pointer);
            return new ContentPage { Content = parent };
        });
        using var output = new MemoryStream();
        app.Initialize(200, 200, output);
        app.RenderSingleFrame();
        foreach (var button in new[] { first!, second! })
        {
            var view = (TerminalView)button.Handler!.PlatformView!;
            app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
            {
                Action = TerminalPointerAction.Moved,
                Button = TerminalMouseButton.None,
                PixelX = view.ScreenBounds.MidX,
                PixelY = view.ScreenBounds.MidY
            });
        }
        Assert.Equal(1, entered);
        Assert.Equal(0, exited);
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Moved,
            Button = TerminalMouseButton.None,
            PixelX = -1,
            PixelY = -1
        });
        Assert.Equal(1, exited);
    }

    [Fact]
    public void InteractiveControls_EntryPickerScrollViewButton_RespondToMouseAndKeyboard()
    {
        Entry? entry = null;
        Picker? picker = null;
        Button? button = null;
        ScrollView? scrollView = null;
        int buttonClicks = 0;

        using var app = new TestTerminalApp(() =>
        {
            entry = new Entry { Text = "Hello", HeightRequest = 38 };
            picker = new Picker { Title = "Select Option", HeightRequest = 38 };
            picker.Items.Add("Alpha");
            picker.Items.Add("Beta");
            picker.Items.Add("Gamma");
            picker.SelectedIndex = 0;

            button = new Button { Text = "Submit", HeightRequest = 38 };
            button.Clicked += (_, _) => buttonClicks++;

            var tallStack = new VerticalStackLayout
            {
                Spacing = 12,
                Padding = new Thickness(16),
                Children =
                {
                    entry,
                    picker,
                    button,
                    new BoxView { HeightRequest = 900, Color = Colors.CadetBlue }
                }
            };

            scrollView = new ScrollView { Content = tallStack };
            return new ContentPage { Title = "Controls", Content = scrollView };
        });

        using var output = new MemoryStream();
        app.Initialize(1000, 500, output);
        app.RenderSingleFrame();

        // 1. Focus Entry by clicking inside its bounds and type "!23" + Backspace
        var entryView = (TerminalView)entry!.Handler!.PlatformView!;
        float entryCenterX = entryView.ScreenBounds.MidX;
        float entryCenterY = entryView.ScreenBounds.MidY;

        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Pressed,
            Button = TerminalMouseButton.Left,
            PixelX = entryCenterX,
            PixelY = entryCenterY
        });
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Released,
            Button = TerminalMouseButton.Left,
            PixelX = entryCenterX,
            PixelY = entryCenterY
        });

        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.D1, Character = '!', Shift = true });
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.D2, Character = '2' });
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.D3, Character = '3' });
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.Backspace, Character = '\b' });

        Assert.Equal("Hello!2", entry.Text);

        // 2. Click Button
        var buttonView = (TerminalView)button!.Handler!.PlatformView!;
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Pressed,
            Button = TerminalMouseButton.Left,
            PixelX = buttonView.ScreenBounds.MidX,
            PixelY = buttonView.ScreenBounds.MidY
        });
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Released,
            Button = TerminalMouseButton.Left,
            PixelX = buttonView.ScreenBounds.MidX,
            PixelY = buttonView.ScreenBounds.MidY
        });

        Assert.Equal(1, buttonClicks);

        // 3. Click Picker to open popup overlay, press DownArrow + Enter to select "Beta"
        var pickerView = (TerminalView)picker!.Handler!.PlatformView!;
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Pressed,
            Button = TerminalMouseButton.Left,
            PixelX = pickerView.ScreenBounds.MidX,
            PixelY = pickerView.ScreenBounds.MidY
        });

        Assert.NotEmpty(app.Compositor.Overlays);
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.DownArrow });
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.Enter, Character = '\r' });

        Assert.Empty(app.Compositor.Overlays);
        Assert.Equal(1, picker.SelectedIndex);
        Assert.Equal("Beta", picker.SelectedItem);

        // 4. Scroll the ScrollView via mouse wheel
        Assert.Equal(0, scrollView!.ScrollY, 1);
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.WheelDown,
            Button = TerminalMouseButton.None,
            PixelX = 300,
            PixelY = 300,
            WheelDelta = -1f
        });
        Assert.True(scrollView.ScrollY > 0, "ScrollView should scroll down on mouse wheel.");
    }

    [Theory]
    [InlineData(double.NaN, double.NaN, double.NaN, double.NaN, 14, 8, 14, 8)]
    [InlineData(0, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(10, 4, 10, 4, 10, 4, 10, 4)]
    [InlineData(double.NaN, 3, 7, double.NaN, 14, 3, 7, 8)]
    public void ButtonPadding_ResolvesUnsetSidesAndPreservesExplicitValues(
        double left, double top, double right, double bottom,
        double expectedLeft, double expectedTop, double expectedRight, double expectedBottom)
    {
        Button? button = null;
        using var app = new TestTerminalApp(() =>
        {
            button = new Button { Text = "Pulse", Padding = new Thickness(left, top, right, bottom) };
            return new ContentPage { Content = button };
        });
        using var output = new MemoryStream();
        app.Initialize(400, 200, output);
        app.RenderSingleFrame();

        var view = Assert.IsType<global::Platform.Maui.Terminal.Handlers.TerminalButtonView>(button!.Handler!.PlatformView);
        Assert.Equal(new Thickness(expectedLeft, expectedTop, expectedRight, expectedBottom), view.Padding);

        button.Padding = Thickness.Zero;
        Assert.Equal(Thickness.Zero, view.Padding);
        button.Padding = new Thickness(double.NaN);
        Assert.Equal(new Thickness(14, 8), view.Padding);
        var desired = view.Measure(double.PositiveInfinity, double.PositiveInfinity);
        Assert.True(double.IsFinite(desired.Width) && desired.Width > 0);
        Assert.True(double.IsFinite(desired.Height) && desired.Height > 0);
    }

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1600)]
    public void ShowcaseLayout_DefaultButtonPadding_DoesNotBreakEntryAndPickerHitTesting(int width)
    {
        Entry? entry = null;
        Entry? password = null;
        Picker? picker = null;
        Button? button = null;
        int clicks = 0;
        using var app = new TestTerminalApp(() =>
        {
            entry = new Entry { Text = "Commander Shepard" };
            password = new Entry { Text = "normandy-sr2", IsPassword = true };
            picker = new Picker { Title = "Telemetry Mode" };
            picker.Items.Add("Band Diffing");
            picker.Items.Add("Full-Frame Refresh");
            picker.SelectedIndex = 0;
            button = new Button { Text = "Execute Telemetry Pulse" };
            button.Clicked += (_, _) => clicks++;

            var cards = new Grid
            {
                ColumnSpacing = 14,
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(new GridLength(360))
                }
            };
            cards.Add(new Border
            {
                Padding = new Thickness(14),
                Content = new VerticalStackLayout
                {
                    Spacing = 8,
                    Children = { new Label { Text = "Operator" }, entry, password, picker }
                }
            }, 0, 0);
            cards.Add(new Border { Content = new BoxView { HeightRequest = 140 } }, 1, 0);

            return new ContentPage
            {
                Content = new ScrollView
                {
                    Content = new VerticalStackLayout
                    {
                        Padding = new Thickness(16),
                        Spacing = 12,
                        Children =
                        {
                            cards,
                            new Border
                            {
                                Padding = new Thickness(14),
                                Content = new HorizontalStackLayout
                                {
                                    Spacing = 18,
                                    Children = { new Label { Text = "Live Stream" }, new Switch(), button }
                                }
                            }
                        }
                    }
                }
            };
        });

        using var output = new MemoryStream();
        app.Initialize(width, 760, output);
        app.RenderSingleFrame();

        void Click(View control)
        {
            var view = Assert.IsAssignableFrom<TerminalView>(control.Handler!.PlatformView);
            var bounds = view.ScreenBounds;
            Assert.True(float.IsFinite(bounds.Width) && bounds.Width > 0, $"{control.GetType().Name} width: {bounds.Width}");
            Assert.True(float.IsFinite(bounds.Height) && bounds.Height > 0, $"{control.GetType().Name} height: {bounds.Height}");
            Assert.Same(view, app.Compositor.RootView!.HitTest(bounds.MidX, bounds.MidY));
            foreach (var action in new[] { TerminalPointerAction.Pressed, TerminalPointerAction.Released })
                app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
                {
                    Action = action,
                    Button = TerminalMouseButton.Left,
                    PixelX = bounds.MidX,
                    PixelY = bounds.MidY
                });
        }

        foreach (var input in new[] { entry!, password! })
        {
            string original = input.Text;
            Click(input);
            Assert.Same(input.Handler!.PlatformView, app.Compositor.FocusManager.FocusedView);
            app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.End });
            app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.A, Character = 'A' });
            Assert.Equal(original + "A", input.Text);
            app.RenderSingleFrame();
        }

        Click(picker!);
        Assert.Single(app.Compositor.Overlays);
        app.RenderSingleFrame();
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.DownArrow });
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs { Key = ConsoleKey.Enter });
        Assert.Empty(app.Compositor.Overlays);
        Assert.Equal(1, picker!.SelectedIndex);
        Assert.Equal("Full-Frame Refresh", picker.SelectedItem);

        Click(button!);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void MouseDragging_SliderScrollViewContentAndScrollbarAndImage_WorksEndToEnd()
    {
        Slider? slider = null;
        ScrollView? scrollView = null;
        Image? image = null;
        Button? cardButton = null;
        int buttonClicks = 0;

        // Create an in-memory PNG for the Image element
        byte[] pngBytes;
        using (var surface = SKSurface.Create(new SKImageInfo(120, 80)))
        {
            surface.Canvas.Clear(new SKColor(16, 185, 129));
            using var snap = surface.Snapshot();
            using var encoded = snap.Encode(SKEncodedImageFormat.Png, 100);
            pngBytes = encoded.ToArray();
        }

        using var app = new TestTerminalApp(() =>
        {
            slider = new Slider { Minimum = 0, Maximum = 100, Value = 10, HeightRequest = 32 };
            image = new Image
            {
                Source = ImageSource.FromStream(() => new MemoryStream(pngBytes)),
                HeightRequest = 80,
                WidthRequest = 120,
                Aspect = Aspect.AspectFit
            };
            cardButton = new Button { Text = "Card Action", HeightRequest = 40 };
            cardButton.Clicked += (_, _) => buttonClicks++;

            var stack = new VerticalStackLayout
            {
                Spacing = 12,
                Padding = new Thickness(16),
                Children =
                {
                    slider,
                    image,
                    cardButton,
                    new BoxView { HeightRequest = 1000, Color = Colors.SlateBlue }
                }
            };

            scrollView = new ScrollView { Content = stack };
            return new ContentPage { Title = "DragAndImageTest", Content = scrollView };
        });

        using var output = new MemoryStream();
        app.Initialize(800, 400, output);
        var frameBmp = app.RenderSingleFrame();

        // 1. Verify Image loaded its Bitmap and rendered into the frame
        var imagePlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalImageView)image!.Handler!.PlatformView!;
        Assert.NotNull(imagePlatformView.Bitmap);
        Assert.Equal(120, imagePlatformView.Bitmap!.Width);
        Assert.Equal(80, imagePlatformView.Bitmap!.Height);

        int imgCenterX = (int)imagePlatformView.ScreenBounds.MidX;
        int imgCenterY = (int)imagePlatformView.ScreenBounds.MidY;
        var renderedPixel = frameBmp.GetPixel(imgCenterX, imgCenterY);
        Assert.Equal(16, renderedPixel.Red);
        Assert.Equal(185, renderedPixel.Green);
        Assert.Equal(129, renderedPixel.Blue);

        // 2. Test dragging the Slider via TerminalPointerAction.Pressed -> Dragged -> Released
        var sliderView = (TerminalView)slider!.Handler!.PlatformView!;
        float sliderY = sliderView.ScreenBounds.MidY;
        float sliderStartX = sliderView.ScreenBounds.Left + 20f;
        float sliderEndX = sliderView.ScreenBounds.Right - 20f;

        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Pressed,
            Button = TerminalMouseButton.Left,
            PixelX = sliderStartX,
            PixelY = sliderY
        });
        double startVal = slider.Value;

        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Dragged,
            Button = TerminalMouseButton.Left,
            PixelX = sliderEndX,
            PixelY = sliderY
        });
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Released,
            Button = TerminalMouseButton.Left,
            PixelX = sliderEndX,
            PixelY = sliderY
        });

        Assert.True(slider.Value > 85.0 && slider.Value > startVal, $"Expected slider value > 85 after drag, got {slider.Value}");

        // 3. Test dragging ScrollView content directly (even starting on a Button inside the ScrollView!)
        var btnView = (TerminalView)cardButton!.Handler!.PlatformView!;
        float dragX = btnView.ScreenBounds.MidX;
        float dragStartY = btnView.ScreenBounds.MidY;

        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Pressed,
            Button = TerminalMouseButton.Left,
            PixelX = dragX,
            PixelY = dragStartY
        });
        // Drag upward by 140px to scroll down
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Dragged,
            Button = TerminalMouseButton.Left,
            PixelX = dragX,
            PixelY = dragStartY - 140f
        });
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Released,
            Button = TerminalMouseButton.Left,
            PixelX = dragX,
            PixelY = dragStartY - 140f
        });

        Assert.Equal(0, buttonClicks); // Button click was cancelled when drag-scrolling started
        Assert.True(scrollView!.ScrollY >= 120.0, $"Expected ScrollY >= 120 after content drag, got {scrollView.ScrollY}");

        // 4. Test dragging the ScrollView scrollbar thumb on the right edge back to the top
        var scrollPlatformView = (TerminalView)scrollView.Handler!.PlatformView!;
        float scrollbarX = scrollPlatformView.ScreenBounds.Right - 6f;
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Pressed,
            Button = TerminalMouseButton.Left,
            PixelX = scrollbarX,
            PixelY = 120f
        });
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Dragged,
            Button = TerminalMouseButton.Left,
            PixelX = scrollbarX,
            PixelY = 8f
        });
        app.Compositor.DispatchPointerEvent(new TerminalPointerEventArgs
        {
            Action = TerminalPointerAction.Released,
            Button = TerminalMouseButton.Left,
            PixelX = scrollbarX,
            PixelY = 8f
        });

        Assert.True(scrollView.ScrollY < 30.0, $"Expected ScrollY near top after scrollbar thumb drag, got {scrollView.ScrollY}");
    }

    [Fact]
    public void UniversalOffscreenAdapters_WebViewAndSkiaCanvas_RenderAndInteractOffscreen()
    {
        WebView? webView = null;
        SKCanvasView? skiaCanvas = null;
        int skiaPaintCalls = 0;

        using var app = new TestTerminalApp(() =>
        {
            webView = new WebView
            {
                Source = new HtmlWebViewSource
                {
                    Html = "<html><head><title>Offscreen Test</title></head><body><h1>Terminal WebView</h1><p>Sixel DOM</p><a href='https://maui.terminal.local/telemetry'>Open Telemetry</a></body></html>"
                }
            };
            skiaCanvas = new SKCanvasView();
            skiaCanvas.PaintSurface += (_, e) =>
            {
                skiaPaintCalls++;
                e.Surface.Canvas.Clear(SKColors.DarkCyan);
            };

            var grid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Star)
                }
            };
            grid.Add(webView, 0, 0);
            grid.Add(skiaCanvas, 1, 0);

            return new ContentPage { Title = "Offscreen Suite", Content = grid };
        });

        using var output = new MemoryStream();
        app.Initialize(1200, 800, output);
        string sixel = app.RenderSingleSixelFrame(forceFullFrame: true);

        Assert.NotEmpty(sixel);
        Assert.True(skiaPaintCalls > 0, "SKCanvasView should be rendered offscreen via SkiaCanvasViewOffscreenAdapter.");

        // Verify WebView JS Eval & re-render
        webView!.Eval("document.title = 'JS Eval Applied'");
        string sixelAfterUpdate = app.RenderSingleSixelFrame(forceFullFrame: true);
        Assert.NotEmpty(sixelAfterUpdate);
    }

    [Fact]
    public void NativeResourceImage_LoadsPngAndSvgFromResourcesImagesFolder_ViaFileImageSource()
    {
        string resourcesImagesDir = Path.Combine(AppContext.BaseDirectory, "Resources", "Images");
        Directory.CreateDirectory(resourcesImagesDir);

        string pngPath = Path.Combine(resourcesImagesDir, "unit_test_native_res.png");
        string svgPath = Path.Combine(resourcesImagesDir, "unit_test_vector_icon.svg");

        try
        {
            using (var surface = SKSurface.Create(new SKImageInfo(96, 64)))
            {
                surface.Canvas.Clear(new SKColor(220, 38, 38)); // Crimson red
                using var snap = surface.Snapshot();
                using var encoded = snap.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(pngPath, encoded.ToArray());
            }

            File.WriteAllText(
                svgPath,
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"80\" viewBox=\"0 0 100 80\"><rect width=\"100\" height=\"80\" fill=\"#2563EB\"/></svg>");

            Image? pngImage = null;
            Image? svgImage = null;

            using var app = new TestTerminalApp(() =>
            {
                // 1. Standard FileImageSource referencing Resources/Images/unit_test_native_res.png by filename
                pngImage = new Image
                {
                    Source = "unit_test_native_res.png",
                    WidthRequest = 96,
                    HeightRequest = 64,
                    Aspect = Aspect.Fill
                };

                // 2. MAUI convention: Source="unit_test_vector_icon.png" backed by Resources/Images/unit_test_vector_icon.svg
                svgImage = new Image
                {
                    Source = "unit_test_vector_icon.png",
                    WidthRequest = 100,
                    HeightRequest = 80,
                    Aspect = Aspect.Fill
                };

                var stack = new VerticalStackLayout
                {
                    Spacing = 12,
                    Padding = new Thickness(16),
                    Children = { pngImage, svgImage }
                };

                return new ContentPage { Title = "NativeResourcesImageTest", Content = stack };
            });

            using var output = new MemoryStream();
            app.Initialize(400, 300, output);
            var frameBmp = app.RenderSingleFrame();

            var pngPlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalImageView)pngImage!.Handler!.PlatformView!;
            Assert.NotNull(pngPlatformView.Bitmap);
            var pngCenterPixel = frameBmp.GetPixel((int)pngPlatformView.ScreenBounds.MidX, (int)pngPlatformView.ScreenBounds.MidY);
            Assert.Equal(220, pngCenterPixel.Red);
            Assert.Equal(38, pngCenterPixel.Green);
            Assert.Equal(38, pngCenterPixel.Blue);

            var svgPlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalImageView)svgImage!.Handler!.PlatformView!;
            Assert.NotNull(svgPlatformView.Bitmap);
            var svgCenterPixel = frameBmp.GetPixel((int)svgPlatformView.ScreenBounds.MidX, (int)svgPlatformView.ScreenBounds.MidY);
            Assert.Equal(37, svgCenterPixel.Red);
            Assert.Equal(99, svgCenterPixel.Green);
            Assert.Equal(235, svgCenterPixel.Blue);
        }
        finally
        {
            if (File.Exists(pngPath)) File.Delete(pngPath);
            if (File.Exists(svgPath)) File.Delete(svgPath);
        }
    }

    [Fact]
    public async Task AppShell_SupportsTabsFlyoutAndRouteNavigation_ViaTerminalShellHandler()
    {
        Routing.RegisterRoute("shell_unit_test_details", typeof(ShellUnitTestDetailsPage));

        Shell? appShell = null;
        ContentPage? homePage = null;
        ContentPage? telemetryPage = null;

        using var app = new TestTerminalApp(() =>
        {
            homePage = new ContentPage
            {
                Title = "Home Dashboard",
                Content = new Label { Text = "Welcome to AppShell Home" }
            };
            telemetryPage = new ContentPage
            {
                Title = "Telemetry Feed",
                Content = new Label { Text = "Live Sixel Telemetry" }
            };

            appShell = new Shell
            {
                Title = "Test AppShell",
                FlyoutBehavior = FlyoutBehavior.Flyout
            };

            var tabBar = new TabBar { Route = "main" };
            tabBar.Items.Add(new ShellContent
            {
                Title = "Home",
                Route = "home",
                Content = homePage
            });
            tabBar.Items.Add(new ShellContent
            {
                Title = "Telemetry",
                Route = "telemetry",
                ContentTemplate = new DataTemplate(() => telemetryPage)
            });

            appShell.Items.Add(tabBar);
            return appShell;
        });

        using var output = new MemoryStream();
        app.Initialize(800, 500, output);

        var frame1 = app.RenderSingleFrame();
        Assert.NotNull(frame1);
        Assert.Same(homePage, appShell!.CurrentPage);

        // 1. Switch to second tab via keyboard shortcut (F2 / index 1)
        app.Compositor.DispatchKeyEvent(new TerminalKeyEventArgs
        {
            Key = ConsoleKey.F2
        });
        app.RenderSingleFrame();
        Assert.Same(telemetryPage, appShell.CurrentPage);

        // 2. Navigate back to //main/home via Shell.GoToAsync
        await appShell.GoToAsync("//main/home");
        app.RenderSingleFrame();
        Assert.Same(homePage, appShell.CurrentPage);

        // 3. Push registered route via Shell.GoToAsync("shell_unit_test_details")
        await appShell.GoToAsync("shell_unit_test_details");
        app.RenderSingleFrame();
        Assert.IsType<ShellUnitTestDetailsPage>(appShell.CurrentPage);

        var shellPlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalShellView)appShell.Handler!.PlatformView!;
        Assert.True(shellPlatformView.CanGoBack);

        // 4. Pop route back via Shell.GoToAsync("..")
        await appShell.GoToAsync("..");
        app.RenderSingleFrame();
        Assert.Same(homePage, appShell.CurrentPage);
        Assert.False(shellPlatformView.CanGoBack);
    }

    [Fact]
    public void AppShell_WhenFlyoutDisabledAndNavBarHidden_RendersZeroShellChrome_MatchingWindowsVisuals()
    {
        Shell? appShell = null;
        ContentPage? firstPage = null;

        using var app = new TestTerminalApp(() =>
        {
            firstPage = new ContentPage
            {
                Title = "FullBleedPage",
                BackgroundColor = Color.FromRgb(220, 38, 38),
                Content = new BoxView
                {
                    Color = Color.FromRgb(220, 38, 38),
                    HorizontalOptions = LayoutOptions.Fill,
                    VerticalOptions = LayoutOptions.Fill
                }
            };

            appShell = new Shell
            {
                Title = "ChromeFreeShell",
                FlyoutBehavior = FlyoutBehavior.Disabled
            };
            Shell.SetNavBarIsVisible(appShell, false);

            var tabBar = new TabBar { Route = "main" };
            tabBar.Items.Add(new ShellContent { Title = "Tab1", Route = "tab1", Content = firstPage });
            tabBar.Items.Add(new ShellContent { Title = "Tab2", Route = "tab2", Content = new ContentPage { Title = "Second" } });
            appShell.Items.Add(tabBar);
            return appShell;
        });

        using var output = new MemoryStream();
        app.Initialize(600, 400, output);
        var frame = app.RenderSingleFrame();

        var shellPlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalShellView)appShell!.Handler!.PlatformView!;
        Assert.Equal(FlyoutBehavior.Disabled, shellPlatformView.EffectiveFlyoutBehavior);
        Assert.False(shellPlatformView.NavBarIsVisible);
        Assert.False(shellPlatformView.HasVisibleShellChrome);
        Assert.Equal(0f, shellPlatformView.EffectiveTopBarHeight);
        Assert.Equal(0f, shellPlatformView.LockedFlyoutWidth);

        // Top-left pixel (y=10) should be the page's crimson red background, NOT a Shell navbar
        var topPixel = frame.GetPixel(100, 10);
        Assert.Equal(220, topPixel.Red);
        Assert.Equal(38, topPixel.Green);
        Assert.Equal(38, topPixel.Blue);

        // Initial Shell.Title should also set the terminal window title even when NavBarIsVisible is false
        Assert.Equal("ChromeFreeShell", app.ConsoleDriver.WindowTitle);

        // Changing Shell.Title while NavBarIsVisible is false must keep the navbar hidden and update the terminal window title
        appShell.Title = "RenamedChromeFreeShell";
        var frameAfterRename = app.RenderSingleFrame();
        Assert.False(shellPlatformView.NavBarIsVisible);
        Assert.False(shellPlatformView.HasVisibleShellChrome);
        Assert.Equal(0f, shellPlatformView.EffectiveTopBarHeight);
        Assert.Equal("RenamedChromeFreeShell", app.ConsoleDriver.WindowTitle);
        var topPixelAfterRename = frameAfterRename.GetPixel(100, 10);
        Assert.Equal(220, topPixelAfterRename.Red);
        Assert.Equal(38, topPixelAfterRename.Green);
        Assert.Equal(38, topPixelAfterRename.Blue);

        // Re-enabling NavBarIsVisible restores the Windows NavigationView top header bar
        Shell.SetNavBarIsVisible(appShell, true);
        app.RenderSingleFrame();
        Assert.True(shellPlatformView.HasVisibleShellChrome);
        Assert.True(shellPlatformView.EffectiveTopBarHeight > 0f);
    }

    [Fact]
    public void AppShell_WhenNavBarIsFalse_AndShellTitleSetOrChanged_KeepsNavBarHidden_AndUpdatesTerminalWindowTitle()
    {
        Shell? appShell = null;

        using var app = new TestTerminalApp(() =>
        {
            var page = new ContentPage
            {
                Title = "PageWithHiddenNavBar",
                BackgroundColor = Color.FromRgb(16, 185, 129),
                Content = new BoxView
                {
                    Color = Color.FromRgb(16, 185, 129),
                    HorizontalOptions = LayoutOptions.Fill,
                    VerticalOptions = LayoutOptions.Fill
                }
            };

            // Add ShellContent directly (like standard AppShell.xaml) BEFORE setting NavBarIsVisible=false and Title
            appShell = new Shell();
            appShell.Items.Add(new ShellContent
            {
                Title = "Home",
                Route = "MainPage",
                Content = page
            });

            Shell.SetNavBarIsVisible(appShell, false);
            appShell.Title = "Initial Shell Window Title";
            return appShell;
        });

        using var output = new MemoryStream();
        app.Initialize(600, 400, output);
        var frame1 = app.RenderSingleFrame();

        var shellPlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalShellView)appShell!.Handler!.PlatformView!;
        Assert.False(shellPlatformView.NavBarIsVisible);
        Assert.Equal(0f, shellPlatformView.EffectiveTopBarHeight);
        Assert.Equal("Initial Shell Window Title", app.ConsoleDriver.WindowTitle);

        // Verify top-left pixel is the emerald page background, not a Shell navbar
        var topPixel1 = frame1.GetPixel(80, 10);
        Assert.Equal(16, topPixel1.Red);
        Assert.Equal(185, topPixel1.Green);
        Assert.Equal(129, topPixel1.Blue);

        string rawOutput1 = System.Text.Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("\x1b]0;Initial Shell Window Title\x07", rawOutput1, StringComparison.Ordinal);

        // Change Shell.Title at runtime while NavBarIsVisible is false
        appShell.Title = "Changed Shell Window Title";
        var frame2 = app.RenderSingleFrame();

        // NavBar must remain hidden and terminal window title must update to the new Shell.Title
        Assert.False(shellPlatformView.NavBarIsVisible);
        Assert.Equal(0f, shellPlatformView.EffectiveTopBarHeight);
        Assert.Equal("Changed Shell Window Title", app.ConsoleDriver.WindowTitle);

        var topPixel2 = frame2.GetPixel(80, 10);
        Assert.Equal(16, topPixel2.Red);
        Assert.Equal(185, topPixel2.Green);
        Assert.Equal(129, topPixel2.Blue);

        string rawOutput2 = System.Text.Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("\x1b]0;Changed Shell Window Title\x07", rawOutput2, StringComparison.Ordinal);
    }

    [Fact]
    public void AppShell_WhenPageHasNoTitleAndFlyoutDisabled_DoesNotRenderShellTitleHeaderBar()
    {
        Shell? appShell = null;

        using var app = new TestTerminalApp(() =>
        {
            var page = new ContentPage
            {
                // Intentionally no Page.Title set (like MainPage.xaml with its own custom header grid)
                BackgroundColor = Color.FromRgb(37, 99, 235),
                Content = new BoxView
                {
                    Color = Color.FromRgb(37, 99, 235),
                    HorizontalOptions = LayoutOptions.Fill,
                    VerticalOptions = LayoutOptions.Fill
                }
            };

            appShell = new Shell
            {
                Title = "Kommand Bro (v1.0.0)",
                FlyoutBehavior = FlyoutBehavior.Disabled
            };
            appShell.Items.Add(new ShellContent
            {
                Title = "Home",
                Route = "MainPage",
                Content = page
            });
            appShell.Items.Add(new ShellContent
            {
                Title = "Second Page",
                Route = "SecondPage",
                Content = new ContentPage()
            });

            return appShell;
        });

        using var output = new MemoryStream();
        app.Initialize(600, 400, output);
        var frame = app.RenderSingleFrame();

        var shellPlatformView = (global::Platform.Maui.Terminal.Handlers.TerminalShellView)appShell!.Handler!.PlatformView!;
        Assert.Equal(0f, shellPlatformView.EffectiveTopBarHeight);
        Assert.False(shellPlatformView.HasVisibleShellChrome);
        Assert.Equal("Kommand Bro (v1.0.0)", app.ConsoleDriver.WindowTitle);

        var topPixel = frame.GetPixel(80, 10);
        Assert.Equal(37, topPixel.Red);
        Assert.Equal(99, topPixel.Green);
        Assert.Equal(235, topPixel.Blue);
    }

    [Fact]
    public void TargetFps_And_SixelBandCaching_WireOptionsAndAccelerateInteractiveUpdates()
    {
        Slider? slider = null;
        Label? statusLabel = null;

        using var app = new TestTerminalApp(() =>
        {
            slider = new Slider(0, 100, 20);
            statusLabel = new Label { Text = "Slider: 20%" };
            slider.ValueChanged += (_, e) =>
            {
                statusLabel.Text = $"Slider: {e.NewValue:F0}%";
            };

            return new ContentPage
            {
                Title = "TargetFpsTest",
                Content = new VerticalStackLayout
                {
                    Padding = new Thickness(24),
                    Spacing = 12,
                    Children = { statusLabel, slider }
                }
            };
        }, options =>
        {
            options.TargetFps = 120;
            options.EnableSixelBandDiffing = true;
        });

        using var output = new MemoryStream();
        app.Initialize(1280, 720, output);

        Assert.Equal(120, app.Options.TargetFps);
        Assert.True(app.Options.EnableSixelBandDiffing);

        var encoder = new SixelFrameEncoder { EnableBandDiffing = true };
        using var stream = new MemoryStream();

        // Warmup initial full 1280x720 frame
        var bmp1 = app.RenderSingleFrame();
        encoder.EncodeFrame(bmp1, stream, forceFullFrame: true);
        Assert.True(stream.Length > 1000);

        // Unchanged frame with EnableBandDiffing=true writes 0 bytes
        stream.SetLength(0);
        encoder.EncodeFrame(bmp1, stream, forceFullFrame: false);
        Assert.Equal(0, stream.Length);

        // Simulate interactive slider drag update and verify fast partial band re-encoding
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int step = 1; step <= 10; step++)
        {
            slider!.Value = 20 + step * 5;
            var bmp = app.RenderSingleFrame();
            stream.SetLength(0);
            encoder.EncodeFrame(bmp, stream, forceFullFrame: false);
            Assert.True(stream.Length > 1000);
        }
        sw.Stop();

        double avgMsPerInteractiveFrame = sw.Elapsed.TotalMilliseconds / 10.0;
        Assert.True(avgMsPerInteractiveFrame < 25.0, $"Expected fast interactive frame render+encode (<25ms), got {avgMsPerInteractiveFrame:F2}ms");
    }
    private sealed class ShellUnitTestDetailsPage : ContentPage
    {
        public ShellUnitTestDetailsPage()
        {
            Title = "Shell Details Route";
            Content = new Label { Text = "Pushed via Shell.Current.GoToAsync" };
        }
    }

}
