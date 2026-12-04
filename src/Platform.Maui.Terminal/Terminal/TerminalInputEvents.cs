namespace Platform.Maui.Terminal.Terminal;

public readonly record struct TerminalGeometry(
    int Columns,
    int Rows,
    int PixelWidth,
    int PixelHeight)
{
    public double CellWidth => Columns > 0 ? (double)PixelWidth / Columns : 10.0;
    public double CellHeight => Rows > 0 ? (double)PixelHeight / Rows : 20.0;

    public static TerminalGeometry Default => new(120, 40, 1200, 800);
}

public enum TerminalPointerAction
{
    Moved,
    Pressed,
    Dragged,
    Released,
    WheelUp,
    WheelDown,
    WheelLeft,
    WheelRight
}

public enum TerminalMouseButton
{
    None = 0,
    Left = 1,
    Middle = 2,
    Right = 3
}

public sealed class TerminalPointerEventArgs : EventArgs
{
    public required TerminalPointerAction Action { get; init; }
    public required TerminalMouseButton Button { get; init; }
    public required float PixelX { get; init; }
    public required float PixelY { get; init; }
    public bool Shift { get; init; }
    public bool Alt { get; init; }
    public bool Ctrl { get; init; }
    public int ClickCount { get; init; } = 1;
    public float WheelDelta { get; init; }
    public bool Handled { get; set; }

    public TerminalPointerEventArgs WithLocalOffset(float localX, float localY) => new()
    {
        Action = Action,
        Button = Button,
        PixelX = localX,
        PixelY = localY,
        Shift = Shift,
        Alt = Alt,
        Ctrl = Ctrl,
        ClickCount = ClickCount,
        WheelDelta = WheelDelta,
        Handled = Handled
    };
}

public sealed class TerminalKeyEventArgs : EventArgs
{
    public required ConsoleKey Key { get; init; }
    public char? Character { get; init; }
    public bool Shift { get; init; }
    public bool Alt { get; init; }
    public bool Ctrl { get; init; }
    public bool Handled { get; set; }

    public bool IsTextInput =>
        Character.HasValue && !char.IsControl(Character.Value) && !Ctrl && !Alt;
}

public sealed class TerminalResizeEventArgs(TerminalGeometry geometry) : EventArgs
{
    public TerminalGeometry Geometry { get; } = geometry;
}
