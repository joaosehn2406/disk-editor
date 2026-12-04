using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Globalization;
using DiskEditor.App.Services;
using DiskEditor.App.Utils;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DiskEditor.App.ViewModels;

/// <summary>O cérebro do editor: guarda o que está aberto (arquivo ou disco), a posição selecionada e os bytes visíveis, e decide o que dá para fazer.</summary>
public sealed partial class MainViewModel : ViewModelBase
{
    private FileStream? _file;
    private PhysicalDisk? _disk;
    private bool _fileElevated;
    private FileLocator? _fileLocator;
    private DiskLocation? _diskLocation;
    private string? _filePath;

    [ObservableProperty]
    public partial string DiskLocationText { get; set; } = string.Empty;

    public bool HasDiskLocationInfo => _file is not null && _fileLocator is not null;

    public bool CanGoToDisk => _diskLocation is not null;

    public string OffsetLabel => _file is not null ? "No arquivo:" : "Offset:";

    internal DiskLocation? CurrentDiskLocation => _diskLocation;

    [ObservableProperty]
    public partial string DocumentName { get; set; } = "Nenhum arquivo aberto";

    [ObservableProperty]
    public partial string MapDescription { get; set; } = "Use Ferramentas → Detectar discos físicos.";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Pronto";

    public string FileSummaryText => HasDocument
        ? $"{DocumentLength:N0} bytes"
        : "Nenhum arquivo";

    public string SectorSummaryText => HasDocument && DocumentLength > 0
        ? $"Setor: {SelectedOffset / LogicalSectorSize}"
        : "Setor: —";

    public string SectorNavigationText => HasDocument && DocumentLength > 0
        ? $"Setor {SelectedOffset / LogicalSectorSize} de {(DocumentLength - 1) / LogicalSectorSize} · {LogicalSectorSize} bytes por setor"
        : "Abra um disco ou arquivo para navegar pelos setores";

    public bool CanMovePreviousSector => HasDocument && DocumentLength > 0 && SelectedOffset >= LogicalSectorSize;
    public bool CanMoveNextSector => HasDocument && DocumentLength > 0 &&
        SelectedOffset / LogicalSectorSize < (DocumentLength - 1) / LogicalSectorSize;

    private void RefreshSectorNavigation()
    {
        OnPropertyChanged(nameof(SectorNavigationText));
        OnPropertyChanged(nameof(CanMovePreviousSector));
        OnPropertyChanged(nameof(CanMoveNextSector));
        OnPropertyChanged(nameof(SectorSummaryText));
    }

    public string ModeText => _disk is { } device ? (device.CanWrite ? (device.IsElevated ? "Físico · gravável (root)" : "Físico · gravável") : "Físico · somente leitura")
        : _file is { } file ? (file.CanWrite ? (_fileElevated ? "Arquivo · gravável (root)" : "Arquivo · gravável") : "Arquivo · somente leitura")
        : "Somente leitura";

    public string? PhysicalWriteOpenError => _disk?.WriteOpenError;

    public bool HasPhysicalWriteOpenError => PhysicalWriteOpenError is not null;

    public string SelectionOffsetText => HasDocument && DocumentLength > 0
        ? $"0x{SelectedOffset:X}"
        : "—";

    public string SelectionLbaText => HasDocument && DocumentLength > 0
        ? $"{SelectedOffset / LogicalSectorSize} (blocos de {LogicalSectorSize} bytes)"
        : "—";

    [ObservableProperty]
    public partial string SelectedValueText { get; set; } = "—";

    [ObservableProperty]
    public partial string InterpretationText { get; set; } = "—";

    [ObservableProperty]
    public partial bool HasDocument
    {
        get; set;
    }

    public bool IsEditMode { get; } = false;

    [ObservableProperty]
    public partial long DocumentLength
    {
        get; set;
    }

    [ObservableProperty]
    public partial long SelectedOffset
    {
        get; set;
    }

    [ObservableProperty]
    public partial long ViewportStartOffset
    {
        get; set;
    }

    [ObservableProperty]
    public partial int LogicalSectorSize { get; set; } = 512;

    [ObservableProperty]
    public partial string LbaInput { get; set; } = "0";

    [ObservableProperty]
    public partial string OffsetInput { get; set; } = "0x0";

    /// <summary>Botões Ir: navega pelo campo Offset (início da linha) ou pelo campo LBA (início do setor).</summary>
    public void GoToInput(bool lba)
    {
        if (!lba)
        {
            GoToRow();
            return;
        }
        string input = LbaInput.Trim();
        bool hex = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (hex) input = input[2..];
        if (!long.TryParse(input, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out long value) || value < 0 || !HasDocument || DocumentLength == 0 ||
            value > (DocumentLength - 1) / LogicalSectorSize)
        {
            StatusText = "LBA inválido ou fora dos limites.";
            return;
        }
        NavigateTo(value * LogicalSectorSize);
    }

    /// <summary>Lê o campo Offset em hexadecimal e seleciona o primeiro byte da linha que contém esse endereço.</summary>
    private void GoToRow()
    {
        if (!TryParseHexOffset(OffsetInput, out long value) || !HasDocument || DocumentLength == 0 || value >= DocumentLength)
        {
            StatusText = "Offset inválido ou fora dos limites. Digite em hexadecimal, como na coluna Offset (ex.: 000000B0 ou 0xB2).";
            return;
        }
        long row = value / HexViewportConstants.BytesPerRow * HexViewportConstants.BytesPerRow;
        NavigateTo(row);
        StatusText = row == value
            ? $"Linha 0x{row:X8}"
            : $"Linha 0x{row:X8} (início da linha que contém 0x{value:X})";
    }

    /// <summary>Converte o texto do campo Offset (000000B0, 0xB2 ou B2h) em número.</summary>
    internal static bool TryParseHexOffset(string? text, out long value)
    {
        value = 0;
        string input = (text ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty);
        if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) input = input[2..];
        if (input.EndsWith('h') || input.EndsWith('H')) input = input[..^1];
        return input.Length is > 0 and <= 16 &&
               long.TryParse(input, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) &&
               value >= 0;
    }

    /// <summary>Botões ◀ Setor e Setor ▶: anda um setor para trás ou para frente.</summary>
    public void MoveSector(int direction)
    {
        if (!HasDocument || DocumentLength == 0) return;
        long lba = Math.Clamp(SelectedOffset / LogicalSectorSize + direction, 0,
            (DocumentLength - 1) / LogicalSectorSize);
        NavigateTo(lba * LogicalSectorSize);
    }

    /// <summary>Seleciona um byte e rola a área hex até a linha dele.</summary>
    private void NavigateTo(long offset)
    {
        ViewportStartOffset = offset / 16 * 16;
        if (SelectedOffset == offset) UpdateInspector();
        else SelectedOffset = offset;
    }

    public bool IsRootActive => ElevatedAccess.IsActive;

    /// <summary>Avisa a interface que o acesso root mudou e recalcula a localização no disco.</summary>
    public void RefreshElevation()
    {
        OnPropertyChanged(nameof(IsRootActive));
        UpdateDiskLocation();
    }

    /// <summary>Recalcula os extents do arquivo aberto (onde cada pedaço dele está no disco).</summary>
    private void RefreshFileLocator()
    {
        _fileLocator = _file is not null && _filePath is not null
            ? FileLocator.TryCreate(_file.SafeFileHandle, _filePath)
            : null;
        OnPropertyChanged(nameof(HasDiskLocationInfo));
    }

    /// <summary>Preenche a seção Localização no disco do inspetor para o byte selecionado.</summary>
    private void UpdateDiskLocation()
    {
        _diskLocation = null;
        if (_file is null || _fileLocator is null || !HasDocument || DocumentLength == 0)
        {
            DiskLocationText = string.Empty;
        }
        else
        {
            var location = _fileLocator.Locate(SelectedOffset, out string message);
            _diskLocation = location;
            DiskLocationText = location is null
                ? $"{_fileLocator.FileSystem} · {message}"
                : $"Disco: {location.Disk}\n" +
                  $"Offset: 0x{location.DiskOffset:X}\n" +
                  $"LBA: {location.Lba} · byte {location.DiskOffset % location.SectorSize}\n" +
                  $"Partição: {location.Device} ({_fileLocator.FileSystem}) +0x{location.DeviceOffset:X}\n" +
                  $"Extent {location.ExtentIndex} de {location.ExtentCount}" +
                  (location.Warning is null ? string.Empty : "\n⚠ " + location.Warning);
        }
        OnPropertyChanged(nameof(CanGoToDisk));
        OnPropertyChanged(nameof(HasDiskLocationInfo));
    }

    /// <summary>Botão Ir para o setor no disco: abre o disco e seleciona o byte onde o arquivo está.</summary>
    internal void OpenDiskAt(DiskLocation location, bool allowReadOnly)
    {
        var disk = new DiskInfo(location.Disk, (ulong)location.DiskBytes, (uint)location.SectorSize, string.Empty, []);
        string origin = DocumentName;
        long fileOffset = SelectedOffset;
        OpenDisk(disk, (ulong)location.Lba, allowReadOnly);
        NavigateTo(location.DiskOffset);
        StatusText = $"{origin} @ 0x{fileOffset:X} → {location.Disk} LBA {location.Lba}, byte {location.DiskOffset % location.SectorSize}";
    }

    /// <summary>Abre um disco ou partição (/dev/...) para leitura e gravação e pula para o LBA pedido.</summary>
    internal void OpenDisk(DiskInfo disk, ulong lba = 0, bool allowReadOnly = false)
    {
        if (ResolveDevicePath(disk.Name) is not { } path ||
            disk.Bytes > long.MaxValue || disk.Sector == 0 || disk.Sector > 65536 ||
            lba >= disk.Bytes / disk.Sector)
            throw new IOException("Não foi possível identificar o disco ou o setor solicitado.");
        var source = new PhysicalDisk(path, (long)disk.Bytes, (int)disk.Sector, allowReadOnly);
        try { source.Read((long)lba * source.SectorSize, source.SectorSize); }
        catch { source.Dispose(); throw; }
        CloseDocument();
        _disk = source;
        LogicalSectorSize = source.SectorSize;
        DocumentName = disk.Name;
        DocumentLength = source.Length;
        HasDocument = true;
        NavigateTo((long)lba * source.SectorSize);
        LoadPage();
        OnPropertyChanged(nameof(FileSummaryText));
        OnPropertyChanged(nameof(PhysicalWriteOpenError));
        OnPropertyChanged(nameof(HasPhysicalWriteOpenError));
        RefreshActions();
    }

    /// <summary>Confere que o nome do disco é um caminho /dev/...</summary>
    private static string? ResolveDevicePath(string name) =>
        name.StartsWith("/dev/", StringComparison.Ordinal) ? name : null;

    /// <summary>Fecha o arquivo ou disco aberto e limpa a tela.</summary>
    public void CloseDocument()
    {
        _file?.Dispose();
        _disk?.Dispose();
        _file = null;
        _disk = null;
        _filePath = null;
        _fileLocator = null;
        _diskLocation = null;
        DiskLocationText = string.Empty;
        OnPropertyChanged(nameof(HasDiskLocationInfo));
        OnPropertyChanged(nameof(CanGoToDisk));
        OnPropertyChanged(nameof(OffsetLabel));
        HasDocument = false;
        VisibleBytes = [];
        _modifiedOffsets = new HashSet<long>();
        OnPropertyChanged(nameof(ModifiedOffsets));
        OnPropertyChanged(nameof(PhysicalWriteOpenError));
        OnPropertyChanged(nameof(HasPhysicalWriteOpenError));
        RefreshActions();
    }

    public int PendingChangeCount { get; } = 0;

    public IReadOnlySet<long> ModifiedOffsets => _modifiedOffsets;

    [ObservableProperty]
    public partial byte[] VisibleBytes { get; set; } = [];

    /// <summary>Abre um arquivo para leitura e gravação; se o sistema negar, pede root (ou abre só para leitura).</summary>
    public void OpenFile(string path, bool allowReadOnly = false)
    {
        FileStream file;
        string? writeError = null;
        bool elevated = false;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            if (ElevatedAccess.IsDenied(ex) && ElevatedAccess.IsActive)
            {
                var handle = ElevatedAccess.Open(path, out bool writable);
                file = new FileStream(handle, writable ? FileAccess.ReadWrite : FileAccess.Read);
                elevated = true;
                if (!writable) writeError = "nem o root conseguiu abrir para gravação.";
            }
            else if (ElevatedAccess.IsDenied(ex) && !allowReadOnly)
            {
                throw new ElevationRequiredException(path, ex);
            }
            else
            {
                writeError = ex.Message;
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
        }
        CloseDocument();
        _fileElevated = elevated;
        _filePath = path;
        _file = file;
        RefreshFileLocator();
        OnPropertyChanged(nameof(OffsetLabel));
        LogicalSectorSize = 512;
        DocumentName = path;
        DocumentLength = file.Length;
        HasDocument = true;
        SelectedOffset = 0;
        ViewportStartOffset = 0;
        LoadPage();
        UpdateInspector();
        OnPropertyChanged(nameof(FileSummaryText));
        RefreshActions();
        StatusText = writeError is null
            ? (elevated ? "Arquivo aberto para leitura e gravação como root." : "Arquivo aberto para leitura e gravação.")
            : "Arquivo aberto em somente leitura: " + writeError;
    }

    /// <summary>Quando a área hex rola, carrega a nova página de bytes.</summary>
    partial void OnViewportStartOffsetChanged(long value) => LoadPage();
    partial void OnHasDocumentChanged(bool value) => RefreshSectorNavigation();
    partial void OnDocumentLengthChanged(long value) => RefreshSectorNavigation();
    partial void OnLogicalSectorSizeChanged(int value) => RefreshSectorNavigation();
    /// <summary>Quando a seleção muda, atualiza o inspetor.</summary>
    partial void OnSelectedOffsetChanged(long value) => UpdateInspector();

    /// <summary>Atualiza o inspetor: offset, LBA, valor do byte e localização no disco.</summary>
    private void UpdateInspector()
    {
        OnPropertyChanged(nameof(SelectionOffsetText));
        OnPropertyChanged(nameof(SelectionLbaText));
        RefreshSectorNavigation();
        LbaInput = (SelectedOffset / LogicalSectorSize).ToString(CultureInfo.InvariantCulture);
        OffsetInput = $"0x{SelectedOffset:X}";
        UpdateDiskLocation();
        SelectedValueText = "—";
        InterpretationText = "—";
        if ((_file is null && _disk is null) || !HasDocument || SelectedOffset < 0 || SelectedOffset >= DocumentLength)
        {
            return;
        }

        try
        {
            Span<byte> buffer = stackalloc byte[8];
            int count = 0;
            if (_disk is not null)
            {
                var bytes = _disk.Read(SelectedOffset, 8);
                bytes.CopyTo(buffer);
                count = bytes.Length;
            }
            while (_file is not null && count < buffer.Length)
            {
                int read = RandomAccess.Read(_file.SafeFileHandle, buffer[count..], SelectedOffset + count);
                if (read == 0)
                {
                    break;
                }

                count += read;
            }
            ShowInspectorValues(buffer[..count]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            InterpretationText = "Erro ao ler seleção: " + ex.Message;
        }
    }

    /// <summary>Mostra o byte selecionado como hex, binário, ASCII e inteiros de 8 a 64 bits.</summary>
    private void ShowInspectorValues(ReadOnlySpan<byte> buffer)
    {
        if (buffer.IsEmpty) return;
        byte value = buffer[0];
        SelectedValueText = $"{value:X2} (hex) / {value} (decimal)";
        var result = new StringBuilder();
        result.AppendLine($"Binário: {Convert.ToString(value, 2).PadLeft(8, '0')}");
        result.AppendLine($"ASCII: {(value is >= 32 and <= 126 ? ((char)value).ToString() : "·")}");
        result.AppendLine($"8 bits com sinal: {unchecked((sbyte)value)}");
        result.AppendLine($"8 bits sem sinal: {value}");

        if (buffer.Length >= 2)
        {
            result.AppendLine($"16 bits com sinal: {BinaryPrimitives.ReadInt16LittleEndian(buffer)}");
            result.AppendLine($"16 bits sem sinal: {BinaryPrimitives.ReadUInt16LittleEndian(buffer)}");
        }

        if (buffer.Length >= 4)
        {
            result.AppendLine($"32 bits com sinal: {BinaryPrimitives.ReadInt32LittleEndian(buffer)}");
            result.AppendLine($"32 bits sem sinal: {BinaryPrimitives.ReadUInt32LittleEndian(buffer)}");
        }

        if (buffer.Length >= 8)
        {
            result.AppendLine($"64 bits com sinal: {BinaryPrimitives.ReadInt64LittleEndian(buffer)}");
            result.AppendLine($"64 bits sem sinal: {BinaryPrimitives.ReadUInt64LittleEndian(buffer)}");
        }
        InterpretationText = result.ToString().TrimEnd();
    }

    /// <summary>Lê até 64 KiB a partir do topo da tela para a área hex desenhar.</summary>
    private void LoadPage()
    {
        if (_file is null && _disk is null)
        {
            return;
        }

        try
        {
            if (_disk is not null)
            {
                VisibleBytes = _disk.Read(ViewportStartOffset, 65536);
                StatusText = "Disco físico aberto";
                return;
            }
            VisibleBytes = ReadFileRange(_file!, ViewportStartOffset,
                (int)Math.Max(0, Math.Min(65536, DocumentLength - ViewportStartOffset)));
        }
        catch (Exception ex)
        {
            VisibleBytes = [];
            StatusText = "Erro de leitura: " + ex.Message;
        }
    }
}
