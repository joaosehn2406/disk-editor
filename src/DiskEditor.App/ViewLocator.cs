using System;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App;

/// <summary>Padrão do Avalonia: dado um ViewModel, encontra a View com o mesmo nome.</summary>
[RequiresUnreferencedCode(
    "Default implementation of ViewLocator involves reflection which may be trimmed away.",
    Url = "https://docs.avaloniaui.net/docs/concepts/view-locator")]
public class ViewLocator : IDataTemplate
{
    /// <summary>Cria a View correspondente ao ViewModel recebido.</summary>
    public Control? Build(object? param)
    {
        if (param is null)
        {
            return null;
        }

        var name = param.GetType().FullName!.Replace("ViewModel", "View", StringComparison.Ordinal);
        var type = Type.GetType(name);

        if (type != null)
        {
            return (Control)Activator.CreateInstance(type)!;
        }

        return new TextBlock { Text = "Not Found: " + name };
    }

    /// <summary>Diz se este localizador sabe tratar o objeto (só ViewModels).</summary>
    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
