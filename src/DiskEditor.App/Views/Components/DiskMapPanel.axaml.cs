using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DiskEditor.App.Services;
using DiskEditor.App.ViewModels;

namespace DiskEditor.App.Views.Components;

public partial class DiskMapPanel : UserControl
{
    public DiskMapPanel() => InitializeComponent();

    internal void ShowDisks(ScanResult result)
    {
        var volumes = VolumeLookup.FindMountedVolumes();
        DiskTree.Items.Clear();
        foreach (var disk in result.Disks)
        {
            var diskNode = new TreeViewItem
            {
                Header = disk.Name,
                IsExpanded = true
            };

            DiskTree.Items.Add(diskNode);
            BindDisk(diskNode, disk, 0);
            if (!string.IsNullOrEmpty(disk.Error))
            {
                diskNode.Items.Add(new TreeViewItem
                {
                    Header = disk.Error
                });
            }

            int number = -1;
            var lastSpace = disk.Name.LastIndexOf(' ');
            if (lastSpace >= 0 && int.TryParse(disk.Name[(lastSpace + 1)..], out int parsed))
            {
                number = parsed;
            }

            for (int i = 0; i < disk.Partitions.Count; i++)
            {
                var part = disk.Partitions[i];
                long offset = part.Start <= (ulong)long.MaxValue / Math.Max(1U, disk.Sector)
                    ? (long)(part.Start * disk.Sector)
                    : -1;

                if (number >= 0 && volumes.TryGetValue((number, offset), out var root))
                {
                    string label = root.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)
                        ? $"Partição {i} (volume sem letra)"
                        : $"Partição {i} ({root.TrimEnd('\\')})";

                    var partitionNode = CreateDirectory(label + $" — LBA {part.Start}", root);
                    BindDisk(partitionNode, disk, part.Start);
                    diskNode.Items.Add(partitionNode);
                }
                else
                {
                    string description = part.Type.StartsWith("GPT E3C9E316-0B5C-4DB8", StringComparison.OrdinalIgnoreCase)
                        ? "Reservada pela Microsoft — sem sistema de arquivos"
                        : part.Type.StartsWith("GPT C12A7328-F81F-11D2", StringComparison.OrdinalIgnoreCase)
                            ? "Partição do sistema EFI — sem letra de unidade"
                            : $"Sem letra de unidade ({part.Type}, LBA {part.Start})";

                    var partitionNode = new TreeViewItem
                    {
                        Header = $"Partição {i} — {description}"
                    };
                    BindDisk(partitionNode, disk, part.Start);
                    diskNode.Items.Add(partitionNode);
                }
            }
        }
    }

    private void BindDisk(TreeViewItem node, DiskInfo disk, ulong lba)
    {
        ToolTip.SetTip(node, "Duplo clique para abrir os setores em somente leitura");
        node.DoubleTapped += (_, e) =>
        {
            // Ignore events bubbled from a nested partition, directory or file.
            if (e.Handled || !node.IsSelected || DataContext is not MainViewModel vm) return;
            e.Handled = true;
            try { vm.OpenDisk(disk, lba); }
            catch (UnauthorizedAccessException)
            {
                vm.StatusText = "Acesso negado ao disco. Execute o aplicativo como administrador para ler os setores.";
            }
            catch (Exception ex) { vm.StatusText = "Erro ao abrir disco: " + ex.Message; }
        };
    }

    private TreeViewItem CreateDirectory(string label, string path)
    {
        var node = new TreeViewItem
        {
            Header = "📁 " + label
        };

        node.Items.Add(new TreeViewItem
        {
            Header = "Carregando..."
        });

        bool loaded = false;
        node.Expanded += (_, _) =>
        {
            if (loaded)
            {
                return;
            }

            loaded = true;
            node.Items.Clear();
            try
            {
                foreach (var directory in Directory.EnumerateDirectories(path).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                {
                    string label = Path.GetFileName(directory);
                    try
                    {
                        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                        {
                            label += " (link)";
                        }
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                    node.Items.Add(CreateDirectory(label, directory));
                }

                foreach (var file in Directory.EnumerateFiles(path).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                {
                    var item = new TreeViewItem
                    {
                        Header = "📄 " + Path.GetFileName(file)
                    };

                    item.DoubleTapped += (_, e) =>
                    {
                        e.Handled = true;
                        if (DataContext is not MainViewModel vm)
                        {
                            return;
                        }

                        try
                        {
                            vm.OpenFile(file);
                        }
                        catch (Exception ex)
                        {
                            vm.StatusText = "Erro ao abrir: " + ex.Message;
                        }
                    };

                    node.Items.Add(item);
                }

                if (node.Items.Count == 0)
                {
                    node.Items.Add(new TreeViewItem
                    {
                        Header = "(Pasta vazia)"
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                node.Items.Clear();

                string message = ex is UnauthorizedAccessException
                    ? "Acesso negado pelo Windows; tente executar como administrador"
                    : "Não foi possível listar: " + ex.Message;

                node.Items.Add(new TreeViewItem
                {
                    Header = message
                });

                loaded = false;
            }
        };

        return node;
    }
}
