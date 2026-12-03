using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DiskEditor.App.Services;

namespace DiskEditor.App.ViewModels;

public sealed partial class MainViewModel
{
    internal sealed record DiskBytePreview(string Name, int SectorSize, long Offset, byte[] Sector,
        QemuVmSession? Session, PhysicalDisk? Device)
    {
        public long Lba => Offset / SectorSize;
        public int ByteInSector => (int)(Offset % SectorSize);
        public byte Value => Sector[ByteInSector];
    }

    private QemuVmSession? _vmSession;
    private QemuVmSession? _virtualDisk;
    private GuestDocument? _guestFile;
    private CancellationTokenSource? _vmPageRequest;
    private CancellationTokenSource? _vmInspectorRequest;
    private IReadOnlySet<long> _modifiedOffsets = new HashSet<long>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditByte))]
    [NotifyPropertyChangedFor(nameof(CanUseVm))]
    [NotifyPropertyChangedFor(nameof(CanStopVm))]
    public partial bool IsVmBusy { get; set; }

    public bool HasVmSession => _vmSession is not null;
    public bool CanUseVm => !IsVmBusy;
    public bool CanStopVm => HasVmSession && !IsVmBusy;
    public bool CanEditByte => !IsVmBusy && HasDocument &&
        (_virtualDisk?.IsConnected == true || _disk?.CanWrite == true);

    internal async Task OpenVmAsync(string accelerator)
    {
        if (IsVmBusy) return;
        IsVmBusy = true;
        try
        {
            var session = _vmSession;
            if (session?.IsRunning != true)
            {
                if (session is not null) await session.DisposeAsync();
                _vmSession = null;
                ClearVirtualMap("Iniciando a VM…");
                string directory = QemuVmSession.DefaultDirectory;
                StatusText = "Abrindo sessão QEMU…";
                session = await QemuVmSession.StartAsync(accelerator, directory, Path.Combine(directory, "qemu"));
                _vmSession = session;
                session.Disconnected += () => Dispatcher.UIThread.Post(() => OnVmDisconnected(session));
            }

            bool reconnect = !session.IsConnected;
            var recovered = reconnect ? await session.ReconnectAsync() : null;
            long offset = recovered?.Offset ?? (_virtualDisk == session ? SelectedOffset : 0);
            AttachVirtualDisk(session, offset);
            if (VirtualMap?.Session != session) await LoadVirtualMapAsync(session);
            if (!session.IsConnected) throw new IOException("O disco virtual foi desconectado durante a abertura.");
            StatusText = recovered is null ? $"QEMU PID {session.ProcessId} · disco virtual conectado"
                : $"LBA {offset / LogicalSectorSize} relido após reconexão. Confira os bytes antes de gravar.";
        }
        finally
        {
            IsVmBusy = false;
            RefreshVmActions();
        }
    }

    internal void OpenVirtualPartition(QemuVmSession session, ulong lba)
    {
        if (_vmSession != session || !session.IsConnected ||
            lba >= (ulong)session.Length / QemuVmSession.LogicalSectorSize)
            throw new IOException("O setor pertence a uma sessão da VM indisponível.");
        AttachVirtualDisk(session, (long)lba * QemuVmSession.LogicalSectorSize);
    }

    private void AttachVirtualDisk(QemuVmSession session, long offset)
    {
        _guestOpenRequest++;
        if (_virtualDisk != session)
        {
            CloseDocument();
            _virtualDisk = session;
            LogicalSectorSize = QemuVmSession.LogicalSectorSize;
            DocumentName = "Disco de inicialização da VM";
            DocumentLength = session.Length;
            HasDocument = true;
            OnPropertyChanged(nameof(FileSummaryText));
        }
        bool samePage = ViewportStartOffset == offset / 16 * 16;
        NavigateTo(offset);
        if (samePage) LoadPage();
        RefreshVmActions();
    }

    internal async Task ShutdownVmAsync()
    {
        if (_vmSession is not { } session || IsVmBusy) return;
        IsVmBusy = true;
        _vmSession = null;
        ClearVirtualMap("VM desligada. Use o menu VM para iniciar novamente.");
        if (_virtualDisk == session || _guestFile?.Session == session) CloseDocument();
        try
        {
            await session.DisposeAsync();
            StatusText = "Desligamento da VM solicitado.";
        }
        finally
        {
            IsVmBusy = false;
            RefreshVmActions();
        }
    }

    private void OnVmDisconnected(QemuVmSession session)
    {
        if (_vmSession != session) return;
        ClearVirtualMap("Disco da VM desconectado. Use o menu VM para reconectar.");
        if (_virtualDisk != session && _guestFile?.Session != session) return;
        VisibleBytes = [];
        SelectedValueText = "—";
        InterpretationText = "—";
        RefreshVmActions();
        StatusText = "O disco virtual foi desconectado. Abra a sessão novamente para conferir a leitura.";
    }

    private void CloseVirtualDocument()
    {
        if (_virtualDisk is null && _guestFile is null) return;
        _virtualDisk = null;
        _guestFile = null;
        _vmPageRequest?.Cancel();
        _vmPageRequest?.Dispose();
        _vmPageRequest = null;
        _vmInspectorRequest?.Cancel();
        _vmInspectorRequest?.Dispose();
        _vmInspectorRequest = null;
    }

    private void RefreshVmActions()
    {
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(HasVmSession));
        OnPropertyChanged(nameof(CanStopVm));
        OnPropertyChanged(nameof(CanEditByte));
    }

    private void RequestVmPage()
    {
        var session = _virtualDisk ?? _guestFile?.Session;
        if (session?.IsConnected != true || !HasDocument || ViewportStartOffset >= DocumentLength) return;
        _vmPageRequest?.Cancel();
        _vmPageRequest?.Dispose();
        _vmPageRequest = new CancellationTokenSource();
        VisibleBytes = [];
        int size = _guestFile is null ? 65536 : 8192;
        _ = UpdateVmViewAsync(session, _guestFile, ViewportStartOffset, size, _vmPageRequest.Token, inspector: false);
    }

    private void RequestVmInspector()
    {
        var session = _virtualDisk ?? _guestFile?.Session;
        if (session?.IsConnected != true || !HasDocument || SelectedOffset >= DocumentLength) return;
        _vmInspectorRequest?.Cancel();
        _vmInspectorRequest?.Dispose();
        _vmInspectorRequest = new CancellationTokenSource();
        _ = UpdateVmViewAsync(session, _guestFile, SelectedOffset, 8, _vmInspectorRequest.Token, inspector: true);
    }

    private async Task UpdateVmViewAsync(QemuVmSession session, GuestDocument? file, long offset, int count,
        CancellationToken token, bool inspector)
    {
        try
        {
            byte[] bytes = file is null
                ? await session.ReadAsync(offset, count, token)
                : await session.GuestFiles.ReadAsync(file.Path, offset, (int)Math.Min(count, DocumentLength - offset), token);
            if (token.IsCancellationRequested || !session.IsConnected) return;
            if (inspector) ShowInspectorValues(bytes);
            else VisibleBytes = bytes;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                StatusText = "Erro de leitura da VM: " + ex.Message;
        }
    }

    internal async Task<DiskBytePreview> PreviewDiskByteAsync()
    {
        if (!CanEditByte) throw new InvalidOperationException("Abra um disco com acesso de gravação para editar.");
        long offset = SelectedOffset;
        int sectorSize = LogicalSectorSize;
        long sectorStart = offset / sectorSize * sectorSize;
        var session = _virtualDisk;
        var device = _disk;
        string name = DocumentName;
        var sector = device is not null
            ? device.Read(sectorStart, sectorSize)
            : await session!.ReadAsync(sectorStart, sectorSize);
        return new DiskBytePreview(name, sectorSize, offset, sector, session, device);
    }

    internal async Task ApplyDiskByteAsync(DiskBytePreview preview, byte value)
    {
        if (!CanEditByte || _virtualDisk != preview.Session || _disk != preview.Device)
            throw new InvalidOperationException("O disco aberto mudou. Abra uma nova prévia.");
        IsVmBusy = true;
        try
        {
            byte[] verified = preview.Device is { } device
                ? device.ChangeByte(preview.Offset, preview.Sector, value)
                : await preview.Session!.ChangeByteAsync(preview.Offset, preview.Sector, value);
            if (_virtualDisk != preview.Session || _disk != preview.Device) return;
            if (preview.Value != value)
            {
                _modifiedOffsets = new HashSet<long>(_modifiedOffsets) { preview.Offset };
                OnPropertyChanged(nameof(ModifiedOffsets));
            }
            LoadPage();
            UpdateInspector();
            StatusText = $"LBA {preview.Lba} · byte {preview.ByteInSector} · {preview.Value:X2} → {verified[preview.ByteInSector]:X2}";
        }
        finally { IsVmBusy = false; }
    }
}
