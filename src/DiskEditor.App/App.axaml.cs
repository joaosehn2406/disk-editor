using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DiskEditor.App.ViewModels;
using DiskEditor.App.Views;

namespace DiskEditor.App;

/// <summary>Aplicação Avalonia: carrega os estilos e cria a janela principal.</summary>
public partial class App : Application
{
    /// <summary>Carrega o App.axaml (cores, fontes e estilos globais).</summary>
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>Cria a MainWindow e liga a ela o MainViewModel, que guarda o estado do editor.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
