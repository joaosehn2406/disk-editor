using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App.Views.Components;

public partial class DataInspectorPanel : UserControl
{
    public DataInspectorPanel() => InitializeComponent();

    private async void OnGoToDisk(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.CurrentDiskLocation is not { } location) return;
        try
        {
            await ElevationPrompt.OpenAsync(this, vm, readOnly => vm.OpenDiskAt(location, readOnly));
        }
        catch (Exception ex)
        {
            vm.StatusText = "Erro ao abrir o setor no disco: " + ex.Message;
        }
    }
}
