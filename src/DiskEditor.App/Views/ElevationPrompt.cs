using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DiskEditor.App.Services;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App.Views;

/// <summary>Modais do acesso root: pergunta se pode editar tudo como root e pede a senha do sudo.</summary>
internal static class ElevationPrompt
{
    /// <summary>Garante o root: pergunta (se preciso), inicia o auxiliar e atualiza a barra de status.</summary>
    public static async Task<bool> EnsureAsync(Visual anchor, MainViewModel vm, string? reason = null, bool ask = true)
    {
        if (ElevatedAccess.IsActive) return true;
        if (TopLevel.GetTopLevel(anchor) is not Window owner) return false;

        if (ask)
        {
            string text = (reason is null ? "" : reason + "\n\n") +
                "Permitir a edição de todos os arquivos, pastas, partições e discos como root?\n" +
                "O sistema vai pedir sua senha (pkexec/sudo) uma vez nesta sessão.";
            if (!await ConfirmAsync(owner, "Editar tudo como root", text, "Permitir edição total", "Não permitir"))
                return false;
        }

        vm.StatusText = "Aguardando a senha de root…";
        try
        {
            bool started = await ElevatedAccess.StartAsync(() => AskPasswordAsync(owner));
            vm.RefreshElevation();
            vm.StatusText = started
                ? "Edição como root liberada: arquivos, pastas e discos abrem para gravação."
                : "Edição como root não autorizada.";
            return started;
        }
        catch (Exception ex)
        {
            vm.RefreshElevation();
            vm.StatusText = "Falha ao obter root: " + ex.Message.Split('\n')[0];
            return false;
        }
    }

    /// <summary>Tenta abrir algo; se exigir root, pede permissão e tenta de novo (ou abre só para leitura).</summary>
    public static async Task OpenAsync(Visual anchor, MainViewModel vm, Action<bool> open)
    {
        try
        {
            open(false);
        }
        catch (ElevationRequiredException ex)
        {
            if (await EnsureAsync(anchor, vm, ex.Message)) open(false);
            else open(true);
        }
    }

    /// <summary>Modal simples de sim ou não.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string text, string yesText, string noText)
    {
        var dialog = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var yes = new Button { Content = yesText, MinWidth = 90, IsDefault = true };
        var no = new Button { Content = noText, MinWidth = 90, IsCancel = true };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 16,
            Children =
            {
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes }
                }
            }
        };
        return await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>Modal que pede a senha do sudo (usado quando não há pkexec).</summary>
    private static async Task<string?> AskPasswordAsync(Window owner)
    {
        var dialog = new Window
        {
            Title = "Senha do sudo", Width = 400, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var field = new TextBox { PasswordChar = '•' };
        var ok = new Button { Content = "Autenticar", MinWidth = 90, IsDefault = true };
        var cancel = new Button { Content = "Cancelar", MinWidth = 90, IsCancel = true };
        ok.Click += (_, _) => dialog.Close(field.Text ?? string.Empty);
        cancel.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) => field.Focus();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            Children =
            {
                new TextBlock { Text = $"Senha de {Environment.UserName} para o sudo", TextWrapping = TextWrapping.Wrap },
                field,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok }
                }
            }
        };
        return await dialog.ShowDialog<string?>(owner);
    }
}
