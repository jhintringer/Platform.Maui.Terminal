using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Maui;
using SkiaSharp;

namespace Platform.Maui.Terminal.Compositor;

internal sealed class TerminalFontRegistrar : IFontRegistrar, IDisposable
{
    private sealed record Registration(string Filename, Assembly? Assembly);

    private readonly Dictionary<string, Registration> _fonts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Registration, Lazy<SKTypeface>> _typefaces = new();

    public void Register(string filename, string? alias) => RegisterFont(filename, alias, null);

    public void Register(string filename, string? alias, Assembly assembly) => RegisterFont(filename, alias, assembly);

    private void RegisterFont(string filename, string? alias, Assembly? assembly)
    {
        var registration = new Registration(filename, assembly);
        _fonts[filename] = registration;
        if (!string.IsNullOrWhiteSpace(alias))
            _fonts[alias] = registration;
    }

    public string? GetFont(string font) => _fonts.TryGetValue(font, out var registration) ? registration.Filename : null;

    internal SKTypeface? GetTypeface(string family)
    {
        if (!_fonts.TryGetValue(family, out var registration))
            return null;

        return _typefaces.GetOrAdd(registration, static font => new Lazy<SKTypeface>(() => LoadTypeface(font))).Value;
    }

    private static SKTypeface LoadTypeface(Registration font)
    {
        if (font.Assembly is { } assembly)
        {
            string resource = assembly.GetManifestResourceNames().FirstOrDefault(name =>
                name.Equals(font.Filename, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("." + font.Filename, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Embedded font '{font.Filename}' was not found in '{assembly.FullName}'.");
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new FileNotFoundException($"Embedded font resource '{resource}' could not be opened.");
            return SKTypeface.FromStream(stream)
                ?? throw new InvalidDataException($"Embedded font '{resource}' could not be decoded by Skia.");
        }

        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, font.Filename));
        if (!File.Exists(path))
            throw new FileNotFoundException($"Registered font '{font.Filename}' was not found in the app output.", path);

        return SKTypeface.FromFile(path)
            ?? throw new InvalidDataException($"Registered font '{path}' could not be decoded by Skia.");
    }

    public void Dispose()
    {
        foreach (var typeface in _typefaces.Values)
        {
            if (typeface.IsValueCreated)
                typeface.Value.Dispose();
        }
        _typefaces.Clear();
    }
}