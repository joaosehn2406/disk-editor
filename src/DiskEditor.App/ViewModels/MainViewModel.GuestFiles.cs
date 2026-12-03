using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskEditor.App.Services;

namespace DiskEditor.App.ViewModels;

public sealed partial class MainViewModel
{
    internal sealed record VmDiskMap(QemuVmSession Session, DiskInfo Disk, GuestVolume[] Volumes);
    private sealed record GuestDocument(QemuVmSession Session, string Path);

    private VmDiskMap? _virtualMap;
    private CancellationTokenSource? _guestDiscovery;
    private int _guestOpenRequest;
    internal VmDiskMap? VirtualMap
    {
        get => _virtualMap;
        private set => SetProperty(ref _virtualMap, value);
    }

    private async Task LoadVirtualMapAsync(QemuVmSession session)
    {
        DiskInfo disk;
        try { disk = await Task.Run(() => DiskScanner.ScanVirtual(session)); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            disk = new DiskInfo("Disco de inicialização da VM", (ulong)session.Length,
                QemuVmSession.LogicalSectorSize, "Falha ao carregar o parser de partições: " + ex.Message, []);
        }
        if (_vmSession != session || !session.IsConnected) return;
        VirtualMap = new VmDiskMap(session, disk, []);
        MapDescription = disk.Error.Length > 0 ? "O disco virtual está disponível para leitura por LBA."
            : "Aguardando o auxiliar de arquivos do Windows convidado…";
        if (disk.Partitions.Count == 0)
        {
            if (disk.Error.Length == 0) MapDescription = "O disco virtual não contém uma tabela de partições.";
            return;
        }
        _guestDiscovery = new CancellationTokenSource();
        _ = DiscoverGuestVolumesAsync(session, disk, _guestDiscovery.Token);
    }

    private async Task DiscoverGuestVolumesAsync(QemuVmSession session, DiskInfo disk, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && session.IsConnected)
            {
                try
                {
                    var volumes = await session.GuestFiles.GetVolumesAsync(token);
                    if (token.IsCancellationRequested || _vmSession != session) return;
                    VirtualMap = new VmDiskMap(session, disk, volumes);
                    MapDescription = string.Empty;
                    return;
                }
                catch (IOException) { await Task.Delay(TimeSpan.FromSeconds(4), token); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void ClearVirtualMap(string description)
    {
        _guestDiscovery?.Cancel();
        _guestDiscovery?.Dispose();
        _guestDiscovery = null;
        VirtualMap = null;
        MapDescription = description;
    }

    internal async Task OpenGuestFileAsync(QemuVmSession session, string path)
    {
        int request = ++_guestOpenRequest;
        long length = await session.GuestFiles.GetLengthAsync(path, CancellationToken.None);
        if (request != _guestOpenRequest) return;
        if (_vmSession != session || !session.IsConnected)
            throw new IOException("A sessão da VM mudou enquanto o arquivo era aberto.");
        CloseDocument();
        _guestFile = new GuestDocument(session, path);
        LogicalSectorSize = QemuVmSession.LogicalSectorSize;
        DocumentName = path;
        DocumentLength = length;
        HasDocument = true;
        bool samePage = ViewportStartOffset == 0;
        NavigateTo(0);
        if (samePage) LoadPage();
        OnPropertyChanged(nameof(FileSummaryText));
        RefreshVmActions();
        StatusText = "Arquivo da VM aberto em somente leitura.";
    }
}
