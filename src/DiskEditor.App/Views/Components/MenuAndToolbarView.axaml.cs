using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App.Views.Components;

public partial class MenuAndToolbarView : UserControl
{
    private bool _editingByte;

    public MenuAndToolbarView() => InitializeComponent();

    internal event EventHandler? ScanPhysicalDisksRequested;
    private void OnScanPhysicalDisks(object? sender, RoutedEventArgs e) =>
        ScanPhysicalDisksRequested?.Invoke(this, EventArgs.Empty);

    private void OnGoOffset(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.GoToInput(false);
    private void OnGoLba(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.GoToInput(true);
    private void OnPreviousSector(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.MoveSector(-1);
    private void OnNextSector(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.MoveSector(1);

    private async void OnStartWhpx(object? sender, RoutedEventArgs e) => await OpenVmAsync("whpx");
    private async void OnStartTcg(object? sender, RoutedEventArgs e) => await OpenVmAsync("tcg,thread=multi");

    private async Task OpenVmAsync(string accelerator)
    {
        if (DataContext is not MainViewModel vm) return;
        try { await vm.OpenVmAsync(accelerator); }
        catch (Exception ex) { await ShowErrorAsync(vm, ex, "Sessão da VM"); }
    }

    private async void OnStopVm(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        try { await vm.ShutdownVmAsync(); }
        catch (Exception ex) { await ShowErrorAsync(vm, ex, "Sessão da VM"); }
    }

    private async void OnEditDiskByte(object? sender, RoutedEventArgs e)
    {
        if (_editingByte || DataContext is not MainViewModel vm || TopLevel.GetTopLevel(this) is not Window owner)
            return;

        _editingByte = true;
        try
        {
            var preview = await vm.PreviewDiskByteAsync();
            var dialog = new Window
            {
                Title = $"Editar byte · {preview.Name}", Width = 440, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var field = new TextBox { Text = preview.Value.ToString("X2", CultureInfo.InvariantCulture), MaxLength = 2 };
            var apply = new Button { Content = preview.Device is null ? "Gravar" : "Gravar no disco físico",
                IsDefault = preview.Device is null };
            var cancel = new Button { Content = "Cancelar", IsCancel = true };
            field.TextChanged += (sender, args) => apply.IsEnabled = TryReadByte(field.Text, out _);
            apply.Click += (_, _) =>
            {
                if (TryReadByte(field.Text, out byte value)) dialog.Close((byte?)value);
            };
            cancel.Click += (_, _) => dialog.Close(null);
            dialog.Opened += (_, _) => { field.Focus(); field.SelectAll(); };
            dialog.Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 8,
                Children =
                {
                    new TextBlock { Text = $"LBA {preview.Lba} · byte {preview.ByteInSector} · atual {preview.Value:X2}" },
                    new TextBlock { Text = "Novo valor hexadecimal" },
                    field,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, apply }
                    }
                }
            };
            if (await dialog.ShowDialog<byte?>(owner) is byte newValue)
                await vm.ApplyDiskByteAsync(preview, newValue);
        }
        catch (Exception ex) { await ShowErrorAsync(vm, ex, "Editar byte"); }
        finally { _editingByte = false; }
    }

    private static bool TryReadByte(string? text, out byte value)
    {
        value = 0;
        return text?.Length == 2 && byte.TryParse(text, NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture, out value);
    }

    private async Task ShowErrorAsync(MainViewModel vm, Exception error, string title)
    {
        vm.StatusText = error.Message.Split('\n')[0];
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new Window
        {
            Title = title, Width = 560, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var close = new Button { Content = "Fechar", IsDefault = true, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12,
            Children =
            {
                new TextBlock { Text = error.Message.Trim(), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                close
            }
        };
        await dialog.ShowDialog(owner);
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not MainViewModel vm)
        {
            return;
        }

        var options = new FilePickerOpenOptions
        {
            Title = "Abrir arquivo"
        };

        var files = await top.StorageProvider.OpenFilePickerAsync(options);
        if (files.Count == 0)
        {
            return;
        }

        var path = StorageProviderExtensions.TryGetLocalPath(files[0]);
        if (path == null)
        {
            return;
        }

        try
        {
            vm.OpenFile(path);
        }
        catch (Exception ex)
        {
            vm.StatusText = "Erro ao abrir: " + ex.Message;
        }
    }
}
