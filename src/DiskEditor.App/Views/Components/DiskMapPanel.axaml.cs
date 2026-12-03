using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DiskEditor.App.Services;
using DiskEditor.App.ViewModels;
using DiskEditor.App.Views;

namespace DiskEditor.App.Views.Components;

/// <summary>Árvore da esquerda: discos, partições, pastas e arquivos.</summary>
public partial class DiskMapPanel : UserControl
{
    /// <summary>Carrega o layout do painel.</summary>
    public DiskMapPanel() => InitializeComponent();

    /// <summary>Monta a árvore com o resultado da detecção.</summary>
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

            for (int i = 0; i < disk.Partitions.Count; i++)
            {
                var part = disk.Partitions[i];
                long offset = part.Start <= (ulong)long.MaxValue / Math.Max(1U, disk.Sector)
                    ? (long)(part.Start * disk.Sector)
                    : -1;
                volumes.TryGetValue((disk.Name, offset), out var roots);
                diskNode.Items.Add(CreatePartition(disk, part, i, roots));
            }
        }
    }

    /// <summary>Cria o nó de uma partição com dispositivo, tipo, montagem e pastas.</summary>
    private TreeViewItem CreatePartition(DiskInfo disk, PartitionInfo part, int i, List<string>? roots)
    {
        string device = roots is [var first, ..] ? first : $"partição {i + 1}";
        var mountPoints = roots is null ? [] : roots.Skip(1).ToList();
        string kind = DescribeLinuxType(part.Type);
        string mounted = mountPoints.Count > 0 ? string.Join(", ", mountPoints) : "não montada";
        var partitionNode = new TreeViewItem
        {
            Header = $"{device} — {kind} · {mounted} · LBA {part.Start}",
            IsExpanded = false
        };
        foreach (string mountPoint in mountPoints)
            partitionNode.Items.Add(CreateDirectory(mountPoint, mountPoint));
        BindDisk(partitionNode, disk, part.Start);
        ToolTip.SetTip(partitionNode, $"{part.Type} · {part.Length:N0} setores · duplo clique abre os setores para edição");
        return partitionNode;
    }

    /// <summary>Traduz o tipo da partição (GUID do GPT ou código MBR) em um nome legível.</summary>
    private static string DescribeLinuxType(string type)
    {
        string upper = type.ToUpperInvariant();
        return upper switch
        {
            _ when upper.StartsWith("GPT C12A7328-F81F-11D2") || upper == "MBR 0XEF" => "EFI",
            _ when upper.StartsWith("GPT 0FC63DAF-8483-4772") || upper == "MBR 0X83" => "Linux",
            _ when upper.StartsWith("GPT 4F68BCE3-E8CD-4DB1") => "Linux raiz x86-64",
            _ when upper.StartsWith("GPT 933AC7E1-2EB4-4F13") => "Linux /home",
            _ when upper.StartsWith("GPT BC13C2FF-59E6-4262") => "Linux /boot",
            _ when upper.StartsWith("GPT 0657FD6D-A4AB-43C4") || upper == "MBR 0X82" => "Linux swap",
            _ when upper.StartsWith("GPT E6D6D379-F507-44C2") || upper == "MBR 0X8E" => "LVM",
            _ when upper.StartsWith("GPT A19D880F-05FC-4D3B") || upper == "MBR 0XFD" => "RAID",
            _ when upper.StartsWith("GPT CA7D7CCB-63ED-4C53") => "LUKS",
            _ when upper.StartsWith("GPT 21686148-6449-6E6F") => "BIOS boot",
            _ when upper.StartsWith("GPT EBD0A0A2-B9E5-4433") || upper is "MBR 0X07" or "MBR 0X0C" or "MBR 0X0B" => "dados (NTFS/FAT)",
            _ when upper.StartsWith("GPT E3C9E316-0B5C-4DB8") => "reservada Microsoft",
            _ => type
        };
    }

    /// <summary>Duplo clique no nó abre o disco naquele LBA.</summary>
    private void BindDisk(TreeViewItem node, DiskInfo disk, ulong lba)
    {
        if (ToolTip.GetTip(node) is null) ToolTip.SetTip(node, "Duplo clique abre os setores do disco para edição");
        node.DoubleTapped += async (_, e) =>
        {
            // Ignora cliques que vieram de um nó filho (partição, pasta ou arquivo).
            if (e.Handled || !node.IsSelected || DataContext is not MainViewModel vm) return;
            e.Handled = true;
            try { await ElevationPrompt.OpenAsync(this, vm, readOnly => vm.OpenDisk(disk, lba, readOnly)); }
            catch (UnauthorizedAccessException)
            {
                vm.StatusText = "Acesso negado ao disco. Use Ferramentas → Editar tudo como root.";
            }
            catch (Exception ex) { vm.StatusText = "Erro ao abrir disco: " + ex.Message; }
        };
    }

    /// <summary>Cria o nó de uma pasta, que lista o conteúdo quando é expandida.</summary>
    private TreeViewItem CreateDirectory(string label, string path)
    {
        var node = new TreeViewItem { Header = "📁 " + label };
        node.Items.Add(new TreeViewItem { Header = "Carregando..." });

        bool loaded = false;
        bool loading = false;
        node.Expanded += async (_, e) =>
        {
            if (!ReferenceEquals(e.Source, node) || loaded || loading) return;
            loading = true;
            try
            {
                var entries = await ListDirectoryAsync(path);
                node.Items.Clear();
                if (entries is null)
                {
                    node.Items.Add(new TreeViewItem
                    {
                        Header = "Acesso negado; libere a edição como root e reabra a pasta"
                    });
                    return;
                }
                foreach (var entry in entries.Where(entry => entry.IsDirectory)
                    .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase))
                    node.Items.Add(CreateDirectory(entry.Name, Path.Combine(path, entry.Name)));
                foreach (var entry in entries.Where(entry => !entry.IsDirectory)
                    .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase))
                    node.Items.Add(CreateFile(entry.Name, Path.Combine(path, entry.Name)));
                if (node.Items.Count == 0) node.Items.Add(new TreeViewItem { Header = "(Pasta vazia)" });
                loaded = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                node.Items.Clear();
                node.Items.Add(new TreeViewItem { Header = "Não foi possível listar: " + ex.Message });
            }
            finally { loading = false; }
        };

        return node;
    }

    /// <summary>Lista uma pasta; se for negada, pede root e lista pelo auxiliar.</summary>
    private async System.Threading.Tasks.Task<List<ElevatedEntry>?> ListDirectoryAsync(string path)
    {
        try
        {
            var entries = new List<ElevatedEntry>();
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
                entries.Add(new ElevatedEntry(entry.Name, entry is DirectoryInfo));
            return entries;
        }
        catch (UnauthorizedAccessException)
        {
            if (DataContext is not MainViewModel vm ||
                !await ElevationPrompt.EnsureAsync(this, vm, $"A pasta {path} exige root.")) return null;
            return ElevatedAccess.List(path);
        }
    }

    /// <summary>Cria o nó de um arquivo; duplo clique abre para edição.</summary>
    private TreeViewItem CreateFile(string name, string file)
    {
        var item = new TreeViewItem { Header = "📄 " + name };
        ToolTip.SetTip(item, "Duplo clique abre o arquivo para edição");
        item.DoubleTapped += async (_, e) =>
        {
            if (e.Handled || DataContext is not MainViewModel vm) return;
            e.Handled = true;
            try { await ElevationPrompt.OpenAsync(this, vm, readOnly => vm.OpenFile(file, readOnly)); }
            catch (Exception ex) { vm.StatusText = "Erro ao abrir: " + ex.Message; }
        };
        return item;
    }
}
