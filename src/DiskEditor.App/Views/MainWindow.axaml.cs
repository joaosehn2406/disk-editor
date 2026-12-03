using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using DiskEditor.App.Services;
using DiskEditor.App.ViewModels;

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
        Closed += (_, _) => (DataContext as MainViewModel)?.CloseDocument();
        Closing += OnClosing;
        Opened += OnOpened;
        EditorMenu.ScanPhysicalDisksRequested += async (_, _) => await RequestDiskScanAsync();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                WindowTitleBar.UpdateWindowState(WindowState);
            }
        };
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.VirtualMap))
                DiskPanel.ShowVirtualDisk(vm.VirtualMap);
        };
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--discos-fisicos") >= 0)
        {
            vm.MapDescription = "Use Ferramentas → Detectar discos físicos.";
            return;
        }
        try { await vm.OpenVmAsync("tcg,thread=multi"); }
        catch (Exception ex)
        {
            vm.MapDescription = "Falha ao abrir a VM. Use o menu VM para tentar novamente.";
            vm.StatusText = ex.Message.Split('\n')[0];
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is not MainViewModel vm || (!vm.HasVmSession && !vm.IsVmBusy)) return;
        e.Cancel = true;
        if (vm.IsVmBusy) return;
        try
        {
            await vm.ShutdownVmAsync();
            Close();
        }
        catch (Exception ex) { vm.StatusText = "Falha ao solicitar desligamento: " + ex.Message; }
    }

    private async Task RequestDiskScanAsync()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var prompt = new Window
        {
            Title = "Detectar discos",
            Width = 440,
            Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        var yes = new Button
        {
            Content = "Permitir",
            MinWidth = 90
        };

        var no = new Button
        {
            Content = "Não permitir",
            MinWidth = 90
        };

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { no, yes }
        };
        prompt.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = "Permitir a detecção de discos físicos deste computador?",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                },
                buttons
            }
        };

        yes.Click += (_, _) => prompt.Close(true);
        no.Click += (_, _) => prompt.Close(false);

        if (!await prompt.ShowDialog<bool>(this))
        {
            return;
        }

        vm.StatusText = "Detectando discos…";

        try
        {
            var result = await Task.Run(DiskScanner.Scan);

            DiskPanel.ShowDisks(result);
            vm.StatusText = result.Error.Length > 0
                ? result.Error
                : result.Disks.Count == 0
                    ? "Nenhum disco físico encontrado."
                    : "Discos físicos listados.";
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Falha na detecção: {ex.Message}";
        }
    }

    private void OnWindowFramePointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (WindowState != WindowState.Normal || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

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

    private void OnWindowFramePointerExited(object? sender, PointerEventArgs args)
    {
        WindowFrame.Cursor = Cursor.Default;
    }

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
}
