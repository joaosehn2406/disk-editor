using Avalonia;
using Avalonia.Controls;

namespace DiskEditor.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        // The HEX grid keeps enough room to show 16 bytes and ASCII in smaller windows.
        var compact = Bounds.Width is > 0 and < 1200;
        InspectorPanel.IsVisible = !compact;
        BodyGrid.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(242);
        BodyGrid.ColumnSpacing = compact ? 0 : 12;
    }
}
