using Microsoft.Maui.Hosting;
using Platform.Maui.Terminal.Essentials.Hosting;

namespace Platform.Maui.Terminal.Essentials;

/// <summary>
/// Companion entry point for Platform.Maui.Terminal.Essentials NuGet package.
/// </summary>
public static class TerminalEssentialsPackageExtensions
{
    public static MauiAppBuilder ConfigureTerminalEssentials(this MauiAppBuilder builder) =>
        builder.AddTerminalEssentials();
}
