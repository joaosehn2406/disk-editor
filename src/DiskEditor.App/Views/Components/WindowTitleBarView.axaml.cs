using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System;

namespace DiskEditor.App.Views.Components;

/// <summary>Barra de título no estilo Windows XP: arrastar, minimizar, maximizar e fechar.</summary>
public partial class WindowTitleBarView : UserControl
{
    /// <summary>Carrega o layout e escreve o título com o número da compilação.</summary>
    public WindowTitleBarView()
    {
        InitializeComponent();
        var assembly = typeof(WindowTitleBarView).Assembly;
        string buildId = assembly.ManifestModule.ModuleVersionId.ToString("N");
        TitleLabel.Text = $"File Crispr · compilação {buildId[..8]}";
        ToolTip.SetTip(TitleLabel, $"Compilação {buildId}\nExecutável {Environment.ProcessPath ?? assembly.Location}");
    }

    /// <summary>Troca o ícone de maximizar ou restaurar conforme o estado da janela.</summary>
    public void UpdateWindowState(WindowState state)
    {
        bool isMaximized = state == WindowState.Maximized;
        MaximizeGlyph.IsVisible = !isMaximized;
        RestoreGlyph.IsVisible = isMaximized;
    }

    private Window? HostWindow
    {
        get => TopLevel.GetTopLevel(this) as Window;
    }

    /// <summary>Arrastar a barra move a janela; duplo clique maximiza.</summary>
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (args.ClickCount >= 2)
        {
            ToggleMaximize();
            args.Handled = true;
            return;
        }
        if (HostWindow is { WindowState: WindowState.Normal } window)
        {
            window.BeginMoveDrag(args);
            args.Handled = true;
        }
    }

    /// <summary>Botão minimizar.</summary>
    private void OnMinimizeClick(object? sender, RoutedEventArgs args)
    {
        if (HostWindow is { } window)
        {
            window.WindowState = WindowState.Minimized;
        }
    }

    /// <summary>Botão maximizar ou restaurar.</summary>
    private void OnMaximizeClick(object? sender, RoutedEventArgs args)
    {
        ToggleMaximize();
    }

    /// <summary>Botão fechar.</summary>
    private void OnCloseClick(object? sender, RoutedEventArgs args)
    {
        HostWindow?.Close();
    }

    /// <summary>Alterna entre maximizada e tamanho normal.</summary>
    private void ToggleMaximize()
    {
        if (HostWindow is not { } window)
        {
            return;
        }

        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
}
