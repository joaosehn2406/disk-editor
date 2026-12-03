using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System;

namespace DiskEditor.App.Views.Components;

public partial class WindowTitleBarView : UserControl
{
    public WindowTitleBarView()
    {
        InitializeComponent();
        var assembly = typeof(WindowTitleBarView).Assembly;
        string buildId = assembly.ManifestModule.ModuleVersionId.ToString("N");
        TitleLabel.Text = $"File Crispr · compilação {buildId[..8]}";
        ToolTip.SetTip(TitleLabel, $"Compilação {buildId}\nExecutável {Environment.ProcessPath ?? assembly.Location}");
    }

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

    private void OnMinimizeClick(object? sender, RoutedEventArgs args)
    {
        if (HostWindow is { } window)
        {
            window.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs args)
    {
        ToggleMaximize();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs args)
    {
        HostWindow?.Close();
    }

    private void ToggleMaximize()
    {
        if (HostWindow is not { } window)
        {
            return;
        }

        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
}
