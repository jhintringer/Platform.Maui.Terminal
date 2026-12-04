using SkiaSharp;

namespace Platform.Maui.Terminal.Terminal;

public interface ITerminalFrameEncoder
{
    string Name { get; }

    void EncodeFrame(
        SKBitmap bitmap,
        Stream outputStream,
        int startCellX = 1,
        int startCellY = 1,
        bool forceFullFrame = false);

    string EncodeToString(
        SKBitmap bitmap,
        int startCellX = 1,
        int startCellY = 1,
        bool forceFullFrame = false);

    void ResetState();
}
