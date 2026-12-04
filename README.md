[![Build](https://github.com/jhintringer/Platform.Maui.Terminal/actions/workflows/build.yml/badge.svg)](https://github.com/jhintringer/Platform.Maui.Terminal/actions/workflows/build.yml) [![NuGet Package](https://shields.io/nuget/v/Platform.Maui.Terminal)](https://www.nuget.org/packages/Platform.Maui.Terminal) 

# Platform.Maui.Terminal

A full-featured **Terminal (Sixel) Backend for .NET 10 MAUI**, inspired by [`Microsoft.Maui.Platforms.Linux.Gtk4`](https://github.com/Redth/Platform.Maui.Linux.Gtk4) and [`Platform.Maui.Web`](https://github.com/shinyorg/mauiplatforms).

Reference `Platform.Maui.Terminal` in any `.NET 10 MAUI` project to render your entire MAUI application UI inside a Sixel-capable terminal (`Windows Terminal`, `WezTerm`, `foot`, `mlterm`, `xterm -ti vt340`, `kitty`) at full terminal pixel dimensions with dynamic resize reflow, mouse & keyboard input, interactive MAUI controls, and a **Universal Offscreen SkiaSharp Adapter** for rendering `Mapsui`, `WebView`, `SKCanvasView`, `MapLibre`, and `CameraView`.

---

## Features

1. **Zero-Dependency Built-In C# Sixel Encoder (`SixelFrameEncoder`)**
   - Renders the entire MAUI visual tree offscreen onto a SkiaSharp `SKSurface` matching the exact pixel dimensions of the terminal viewport.
   - Encodes 6-pixel vertical Sixel bands (`\x1bP0;1;0q"1;1;{w};{h}...`) with fast RGB332 palette quantization, run-length encoding (`!{count}{char}`), and **FNV-1a dirty-band diffing** wrapped in DEC synchronized output (`\x1b[?2026h` ... `\x1b[?2026l`) for tear-free updates.
2. **Full Viewport & Dynamic Terminal Resize**
   - Queries exact pixel & character cell geometry via Win32 (`GetConsoleScreenBufferInfoEx` / `GetClientRect`), POSIX `TIOCGWINSZ` (`ws_xpixel`, `ws_ypixel`, `ws_col`, `ws_row`), and XTWINOPS (`\x1b[14t`, `\x1b[18t`).
   - Polls for window resizes and calls `IView.Measure(width, height)` + `IView.Arrange(new Rect(0, 0, width, height))` to reflow the entire MAUI page tree dynamically.
3. **Mouse & Keyboard Input (`TerminalInputParser`)**
   - Enables SGR 1006 (`?1006h`) and SGR-Pixels 1016 (`?1016h`) mouse tracking for sub-cell pixel coordinates on clicks, drags, hovers, and scroll wheel events.
   - Full keyboard support (`Tab` / `Shift+Tab` focus traversal, text entry, cursor navigation, shortcuts).
4. **Interactive MAUI Control Handlers**
   - Containers: `Application`, `Window`, `ContentPage`, `TabbedPage`, `NavigationPage`, `Layout` (`Grid`, `VerticalStackLayout`, `HorizontalStackLayout`, `FlexLayout`, `AbsoluteLayout`), `ScrollView`, `Border`, `Frame`, `ContentView`.
   - Interactive controls: `Entry` (caret, selection, password masking, horizontal scroll), `Editor` (multi-line), `Picker` (renders a top-level `TerminalPickerPopupOverlay` dropdown above the visual tree), `Button`, `Switch`, `CheckBox`, `Slider`, `Stepper`, `ProgressBar`, `ActivityIndicator`, `Label`, `Image`, `ShapeView`, `GraphicsView` (`IDrawable` via `TerminalMauiSkiaCanvas`).
   - Buttons honor explicit transparent backgrounds and borders, including hover, press, and disabled feedback. For a chrome-free input layer inside a custom control, set `BackgroundColor="Transparent"`, `BorderColor="Transparent"`, `BorderWidth="0"`, `CornerRadius="0"`, and `Padding="0"`; mouse and keyboard input remain enabled.
   - Unset button padding uses the terminal default (14 pixels horizontally, 8 vertically). Explicit padding, including zero, is preserved so default buttons cannot invalidate surrounding layouts or prevent Entry/Picker hit-testing.
   - Buttons retain keyboard focus and activation without the terminal's default focus outline. Other control focus indicators are unchanged. MAUI `PointerGestureRecognizer` enter, exit, and move events and commands are forwarded with relative positions, including ancestor gestures and hover transitions during pointer capture.
   - `ConfigureFonts` aliases resolve bundled `.ttf`/`.otf` files (copied by the app's project resource rules) and assembly-embedded fonts for labels, button text, and `FontImageSource`. Registered fonts are loaded directly by Skia, so icon fonts such as FontAwesome do not need to be installed on the host. Unregistered family names continue to use system fonts; missing or invalid registered font files report a loading error.
5. **Universal Offscreen SkiaSharp Adapter (`IOffscreenControlAdapter`)**
   - Bridges any SkiaSharp or frame-buffer control into the terminal compositor with bidirectional mouse/wheel/keyboard event forwarding:
     - **`SKCanvasView` / `SKGLView`** (`SkiaCanvasViewOffscreenAdapter`): Invokes `PaintSurface` directly onto a clipped sub-surface of the terminal's `SKSurface` and forwards `SKTouchEventArgs`.
     - **`Mapsui` (`MapsuiOffscreenAdapter` & `TerminalMapsuiView`)**: Renders `Mapsui.Map` directly via `Mapsui.Rendering.Skia.MapRenderer.Render(SKCanvas, Viewport, ...)` with mouse drag-panning, wheel zooming, and feature info taps.
     - **`WebView` (`WebView2OffscreenAdapter`)**: Renders MAUI `WebView` (`UrlWebViewSource` / `HtmlWebViewSource`) offscreen with interactive DOM links, buttons, scroll, and `Eval(script)` support, plus headless Chromium/WebView2 offscreen capture hooks.
     - **`CameraView` / `MapLibre` / Custom Frame Streams (`FrameBufferOffscreenAdapter` & `TerminalCameraView`)**: Accepts `SKBitmap`, `SKImage`, or raw `RGBA8888` byte buffers (`IOffscreenFrameSource`) and blits them into the Sixel compositor.

---

## Screenshots

![Interactive UI](.github/screenshots/screen1.png)
![Mapsui Example](.github/screenshots/screen2.png)
![WebView Rendering](.github/screenshots/screen3.png)
![Native Camera Support](.github/screenshots/screen4.png)
![Resizable](.github/screenshots/screen5.png)

---

## Quick Start (NuGet / Project Reference)

### 1. Project File (`.csproj`)

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <UseMaui>true</UseMaui>
    <SingleProject>true</SingleProject>
    <DefineConstants>$(DefineConstants);TERMINAL;MAUI_TERMINAL</DefineConstants>
    <DisableMauiImplicitPackageReferences>true</DisableMauiImplicitPackageReferences>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.Maui.Controls" Version="$(MauiVersion)" />
    <PackageReference Include="Platform.Maui.Terminal" Version="0.1.0" />
  </ItemGroup>
</Project>
```

The package does not supply MSBuild `.props` or `.targets` to consuming projects.
For apps with resources or MAUI app identity properties, also copy the resource
discovery, `ContentWithTargetPath`, and `AssemblyMetadata` item groups from
`samples\Platform.Maui.Terminal.Sample\Platform.Maui.Terminal.Sample.csproj`
into your app's project file. These rules preserve resource paths in build and
publish output and expose app identity to `TerminalAppInfo`.

### 2. `MauiProgram.cs`

```csharp
using Microsoft.Maui.Hosting;
using Platform.Maui.Terminal.Hosting;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiAppTerminal<App>();

        return builder.Build();
    }
}
```

### 3. `Program.cs`

```csharp
using Microsoft.Maui.Hosting;
using Platform.Maui.Terminal.Platform;

public class Program : TerminalMauiApplication
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public static void Main(string[] args)
    {
        using var app = new Program();
        app.Run(args);
    }
}
```

### 4. Registering Custom Offscreen Skia Controls

Interactive startup (`Run` / `RunAsync`) queries the current terminal's primary
device attributes for SIXEL capability 4. An unsupported terminal, redirected
console, or no response within one second displays an error and
`Press any key to exit...` before returning with exit code 1. The key wait is
skipped when input is redirected. Headless `Initialize` and frame capture remain
available without a SIXEL-capable terminal.

You can attach a custom offscreen renderer to **any** MAUI `View` either via `MauiAppBuilder`:

```csharp
builder.AddTerminalOffscreenAdapter<MyCustomMapControl, MyCustomMapOffscreenAdapter>();
```

or inline via the `TerminalOffscreen` attached property:

```csharp
TerminalOffscreen.SetPaintDelegate(myView, (canvas, rect) =>
{
    // Draw directly onto the terminal's offscreen SKCanvas!
});
```

## Testing

Execute `dotnet test .\tests\Platform.Maui.Terminal.Tests\Platform.Maui.Terminal.Tests.csproj` to run the terminal backend tests, including WebView and SkiaCanvas offscreen rendering. Mapsui and camera integrations remain in the sample and are not part of the test project.
