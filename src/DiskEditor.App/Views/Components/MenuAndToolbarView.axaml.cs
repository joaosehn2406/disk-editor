using Avalonia.Controls;

namespace DiskEditor.App.Views.Components;

public partial class MenuAndToolbarView : UserControl
{
    public MenuAndToolbarView() => InitializeComponent();
    private async void OnOpen(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not DiskEditor.App.ViewModels.MainViewModel vm) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = "Abrir arquivo" });
        if (files.Count == 0) return;
        var path = Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(files[0]);
        if (path == null) return;
        try { vm.OpenFile(path); } catch (System.Exception ex) { vm.StatusText = "Erro ao abrir: " + ex.Message; }
    }
}
