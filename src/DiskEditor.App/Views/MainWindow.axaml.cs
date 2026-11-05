using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace DiskEditor.App.Views;

public partial class MainWindow : Window
{
    private static readonly Cursor HorizontalResizeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor VerticalResizeCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor NorthWestResizeCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor NorthEastResizeCursor = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor SouthWestResizeCursor = new(StandardCursorType.BottomLeftCorner);
    private static readonly Cursor SouthEastResizeCursor = new(StandardCursorType.BottomRightCorner);

    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
                WindowTitleBar.UpdateWindowState(WindowState);
        };
        UpdateResponsiveLayout();
    }

    private void OnWindowFramePointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (WindowState != WindowState.Normal || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        WindowEdge? edge = GetResizeEdge(args.GetPosition(WindowFrame));
        if (edge is { } resizeEdge)
        {
            BeginResizeDrag(resizeEdge, args);
            args.Handled = true;
        }
    }

    private void OnWindowFramePointerMoved(object? sender, PointerEventArgs args)
    {
        WindowEdge? edge = WindowState == WindowState.Normal
            ? GetResizeEdge(args.GetPosition(WindowFrame)) : null;
        WindowFrame.Cursor = edge switch
        {
            WindowEdge.NorthWest => NorthWestResizeCursor,
            WindowEdge.NorthEast => NorthEastResizeCursor,
            WindowEdge.SouthWest => SouthWestResizeCursor,
            WindowEdge.SouthEast => SouthEastResizeCursor,
            WindowEdge.North or WindowEdge.South => VerticalResizeCursor,
            WindowEdge.West or WindowEdge.East => HorizontalResizeCursor,
            _ => Cursor.Default
        };
    }

    private void OnWindowFramePointerExited(object? sender, PointerEventArgs args) =>
        WindowFrame.Cursor = Cursor.Default;

    private WindowEdge? GetResizeEdge(Point position)
    {
        const double gripWidth = 5;
        bool west = position.X < gripWidth;
        bool east = position.X >= WindowFrame.Bounds.Width - gripWidth;
        bool north = position.Y < gripWidth;
        bool south = position.Y >= WindowFrame.Bounds.Height - gripWidth;
        return (north, south, west, east) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (true, _, _, true) => WindowEdge.NorthEast,
            (_, true, true, _) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.North,
            (_, true, _, _) => WindowEdge.South,
            (_, _, true, _) => WindowEdge.West,
            (_, _, _, true) => WindowEdge.East,
            _ => null
        };
    }

    private void UpdateResponsiveLayout()
    {
        // Keep all 16 HEX columns and ASCII visible when the window becomes narrow.
        bool hideInspector = Bounds.Width is > 0 and < 1150;
        InspectorPanel.IsVisible = !hideInspector;
        BodyGrid.ColumnDefinitions[2].Width = hideInspector ? new GridLength(0) : new GridLength(224);
    }
}
