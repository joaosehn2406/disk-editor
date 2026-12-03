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

            for (int i = 0; i < disk.Partitions.Count; i++)
            {
                var part = disk.Partitions[i];
                long offset = part.Start <= (ulong)long.MaxValue / Math.Max(1U, disk.Sector)
                    ? (long)(part.Start * disk.Sector)
                    : -1;
                volumes.TryGetValue((disk.Name, offset), out var roots);
                diskNode.Items.Add(OperatingSystem.IsLinux()
                    ? CreateLinuxPartition(disk, part, i, roots)
                    : CreateWindowsPartition(disk, part, i, roots));
            }
        }
    }

    private TreeViewItem CreateWindowsPartition(DiskInfo disk, PartitionInfo part, int i, List<string>? roots)
    {
        TreeViewItem partitionNode;
        if (roots is [var root, ..])
        {
            string label = root.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)
                ? $"Partição {i} (volume sem letra)"
                : $"Partição {i} ({root.TrimEnd('\\')})";
            partitionNode = CreateDirectory(label + $" — LBA {part.Start}", root);
        }
        else
        {
            string description = part.Type.StartsWith("GPT E3C9E316-0B5C-4DB8", StringComparison.OrdinalIgnoreCase)
                ? "Reservada pela Microsoft — sem sistema de arquivos"
                : part.Type.StartsWith("GPT C12A7328-F81F-11D2", StringComparison.OrdinalIgnoreCase)
                    ? "Partição do sistema EFI — sem letra de unidade"
                    : $"Sem letra de unidade ({part.Type}, LBA {part.Start})";
            partitionNode = new TreeViewItem { Header = $"Partição {i} — {description}" };
        }
        BindDisk(partitionNode, disk, part.Start);
        return partitionNode;
    }

    private TreeViewItem CreateLinuxPartition(DiskInfo disk, PartitionInfo part, int i, List<string>? roots)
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

    private void BindDisk(TreeViewItem node, DiskInfo disk, ulong lba)
    {
        if (ToolTip.GetTip(node) is null) ToolTip.SetTip(node, "Duplo clique para abrir os setores do disco físico");
        node.DoubleTapped += async (_, e) =>
        {
            // Ignore events bubbled from a nested partition, directory or file.
            if (e.Handled || !node.IsSelected || DataContext is not MainViewModel vm) return;
            e.Handled = true;
            try { await ElevationPrompt.OpenAsync(this, vm, readOnly => vm.OpenDisk(disk, lba, readOnly)); }
            catch (UnauthorizedAccessException)
            {
                vm.StatusText = OperatingSystem.IsWindows()
                    ? "Acesso negado ao disco. Execute o aplicativo como administrador para ler os setores."
                    : "Acesso negado ao disco. Execute como root (sudo) ou entre no grupo disk.";
            }
            catch (Exception ex) { vm.StatusText = "Erro ao abrir disco: " + ex.Message; }
        };
    }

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
                        Header = OperatingSystem.IsWindows()
                            ? "Acesso negado pelo Windows; tente executar como administrador"
                            : "Acesso negado; libere a edição como root e reabra a pasta"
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
