using System;
using System.Threading.Tasks;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using DiskEditor.App.Services;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App.Views;

/// <summary>Janela principal: liga os menus, dispara a detecção de discos e trata o redimensionamento da janela sem moldura.</summary>
public partial class MainWindow : Window
{
    private static readonly Cursor HorizontalResizeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor VerticalResizeCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor NorthWestResizeCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor NorthEastResizeCursor = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor SouthWestResizeCursor = new(StandardCursorType.BottomLeftCorner);
    private static readonly Cursor SouthEastResizeCursor = new(StandardCursorType.BottomRightCorner);

    /// <summary>Monta a janela e liga os eventos dos menus (detectar discos, editar como root).</summary>
    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as MainViewModel)?.CloseDocument();
        Opened += OnOpened;
        EditorMenu.ScanPhysicalDisksRequested += async (_, _) => await RequestDiskScanAsync();
        EditorMenu.ElevateRequested += async (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            if (await ElevationPrompt.EnsureAsync(this, vm, ask: false))
                await ScanDisksAsync(vm, !vm.HasDocument);
        };
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                WindowTitleBar.UpdateWindowState(WindowState);
            }
        };
    }

    /// <summary>Ao abrir a janela, já pergunta como detectar os discos.</summary>
    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.MapDescription = "Discos e partições deste computador. Duplo clique abre os setores; arquivos das partições montadas abrem para edição.";
        await RequestDiskScanAsync();
    }

    /// <summary>Menu Ferramentas → Detectar discos físicos.</summary>
    private async Task RequestDiskScanAsync()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        await ChooseAccessAndScanAsync(vm);
    }

    /// <summary>Modal Discos locais: root, só usuário ou não detectar; depois detecta.</summary>
    private async Task ChooseAccessAndScanAsync(MainViewModel vm)
    {
        if (ElevatedAccess.IsActive)
        {
            await ScanDisksAsync(vm);
            return;
        }

        var prompt = new Window
        {
            Title = "Discos locais",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        var root = new Button { Content = "Editar tudo como root", IsDefault = true };
        var user = new Button { Content = "Só como meu usuário" };
        var no = new Button { Content = "Não detectar", IsCancel = true };
        root.Click += (_, _) => prompt.Close("root");
        user.Click += (_, _) => prompt.Close("user");
        no.Click += (_, _) => prompt.Close(null);
        prompt.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = "Detectar os discos e partições deste computador?\n\n" +
                           "Com \"Editar tudo como root\" o sistema pede sua senha uma vez (pkexec/sudo) e " +
                           "todos os discos, partições, pastas e arquivos abrem para leitura e gravação.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Children = { no, user, root }
                }
            }
        };

        string? choice = await prompt.ShowDialog<string?>(this);
        if (choice is null) return;
        bool openFirstDisk = choice == "root" && await ElevationPrompt.EnsureAsync(this, vm, ask: false);
        await ScanDisksAsync(vm, openFirstDisk && !vm.HasDocument);
    }

    /// <summary>Roda a detecção em segundo plano e mostra o resultado na árvore.</summary>
    private async Task ScanDisksAsync(MainViewModel vm, bool openFirstDisk = false)
    {
        vm.StatusText = "Detectando discos…";

        try
        {
            var result = await Task.Run(DiskScanner.Scan);

            DiskPanel.ShowDisks(result);
            vm.StatusText = result.Error.Length > 0
                ? result.Error
                : result.Disks.Count == 0
                    ? "Nenhum disco físico encontrado."
                    : ElevatedAccess.IsActive
                        ? "Discos listados · edição como root liberada."
                        : "Discos físicos listados.";

            if (openFirstDisk && result.Error.Length == 0 && !vm.HasDocument)
            {
                var disk = result.Disks
                    .Where(d => d.Name.StartsWith("/dev/", StringComparison.Ordinal) &&
                                d.Sector > 0 && d.Sector <= 65536 &&
                                d.Bytes <= long.MaxValue && d.Bytes >= d.Sector)
                    .OrderBy(d => d.Name, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (disk is not null)
                {
                    try
                    {
                        vm.OpenDisk(disk);
                        vm.StatusText = $"Setor 0 aberto: {disk.Name}";
                    }
                    catch (Exception ex)
                    {
                        vm.StatusText = $"Não foi possível abrir {disk.Name}: {ex.Message}";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Falha na detecção: {ex.Message}";
        }
    }

    /// <summary>Começa a redimensionar quando o clique é na borda da janela.</summary>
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

    /// <summary>Troca o cursor ao passar pela borda da janela.</summary>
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

    /// <summary>Volta o cursor ao normal.</summary>
    private void OnWindowFramePointerExited(object? sender, PointerEventArgs args)
    {
        WindowFrame.Cursor = Cursor.Default;
    }

    /// <summary>Diz qual borda ou canto está sob o mouse.</summary>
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
