using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App.Views.Components;

public partial class MenuAndToolbarView : UserControl
{
    public MenuAndToolbarView() => InitializeComponent();

    private void OnGoOffset(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.GoToInput(false);
    private void OnGoLba(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.GoToInput(true);
    private void OnPreviousSector(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.MoveSector(-1);
    private void OnNextSector(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.MoveSector(1);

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
