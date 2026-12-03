using System;
using Avalonia;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

namespace DiskEditor.App;

/// <summary>Arquivo principal: é o primeiro código que roda quando o aplicativo abre.</summary>
sealed class Program
{
    /// <summary>Começa aqui. Com --elevated-helper vira o auxiliar root (sem janela); senão abre a interface.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == Services.ElevatedAccess.HelperFlag)
            return Services.ElevatedAccess.RunHelper(args[1]);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Configura o Avalonia: detecta a plataforma, liga as ferramentas de depuração no modo Debug e o log.</summary>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .LogToTrace();
}
