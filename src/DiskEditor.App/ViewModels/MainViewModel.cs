using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DiskEditor.App.ViewModels;

/// <summary>Presentation state for the editor shell. File data will be supplied by the application layer.</summary>
public sealed partial class MainViewModel : ViewModelBase
{
    private FileStream? _file;

    [ObservableProperty]
    public partial string DocumentName { get; set; } = "Nenhum arquivo aberto";

    [ObservableProperty]
    public partial string MapDescription { get; set; } = "Aguardando consentimento para detectar discos.";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Pronto";

    public string FileSummaryText => HasDocument
        ? $"{DocumentLength:N0} bytes"
        : "Nenhum arquivo";

    public string SectorSummaryText => HasDocument && DocumentLength > 0
        ? $"Setor: {SelectedOffset / LogicalSectorSize}"
        : "Setor: —";

    public string ModeText { get; } = "Somente leitura";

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

    public int LogicalSectorSize { get; } = 512;

    public int PendingChangeCount { get; } = 0;

    public IReadOnlySet<long> ModifiedOffsets { get; } = new HashSet<long>();

    [ObservableProperty]
    public partial byte[] VisibleBytes { get; set; } = [];

    public void OpenFile(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _file?.Dispose();
        _file = file;
        DocumentName = path;
        DocumentLength = file.Length;
        HasDocument = true;
        SelectedOffset = 0;
        ViewportStartOffset = 0;
        LoadPage();
        UpdateInspector();
        OnPropertyChanged(nameof(FileSummaryText));
    }

    partial void OnViewportStartOffsetChanged(long value) => LoadPage();
    partial void OnSelectedOffsetChanged(long value) => UpdateInspector();

    private void UpdateInspector()
    {
        OnPropertyChanged(nameof(SelectionOffsetText));
        OnPropertyChanged(nameof(SelectionLbaText));
        OnPropertyChanged(nameof(SectorSummaryText));
        SelectedValueText = "—";
        InterpretationText = "—";
        if (_file is null || !HasDocument || SelectedOffset < 0 || SelectedOffset >= DocumentLength)
        {
            return;
        }

        try
        {
            Span<byte> buffer = stackalloc byte[8];
            int count = 0;
            while (count < buffer.Length)
            {
                int read = RandomAccess.Read(_file.SafeFileHandle, buffer[count..], SelectedOffset + count);
                if (read == 0)
                {
                    break;
                }

                count += read;
            }
            if (count == 0)
            {
                return;
            }

            byte value = buffer[0];
            SelectedValueText = $"{value:X2} (hex) / {value} (decimal)";
            var result = new StringBuilder();
            result.AppendLine($"Binário: {Convert.ToString(value, 2).PadLeft(8, '0')}");
            result.AppendLine($"ASCII: {(value is >= 32 and <= 126 ? ((char)value).ToString() : "·")}");
            result.AppendLine($"8 bits com sinal: {unchecked((sbyte)value)}");
            result.AppendLine($"8 bits sem sinal: {value}");

            if (count >= 2)
            {
                result.AppendLine($"16 bits com sinal: {BinaryPrimitives.ReadInt16LittleEndian(buffer)}");
                result.AppendLine($"16 bits sem sinal: {BinaryPrimitives.ReadUInt16LittleEndian(buffer)}");
            }

            if (count >= 4)
            {
                result.AppendLine($"32 bits com sinal: {BinaryPrimitives.ReadInt32LittleEndian(buffer)}");
                result.AppendLine($"32 bits sem sinal: {BinaryPrimitives.ReadUInt32LittleEndian(buffer)}");
            }

            if (count >= 8)
            {
                result.AppendLine($"64 bits com sinal: {BinaryPrimitives.ReadInt64LittleEndian(buffer)}");
                result.AppendLine($"64 bits sem sinal: {BinaryPrimitives.ReadUInt64LittleEndian(buffer)}");
            }

            InterpretationText = result.ToString().TrimEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            InterpretationText = "Erro ao ler seleção: " + ex.Message;
        }
    }

    private void LoadPage()
    {
        if (_file is null)
        {
            return;
        }

        try
        {
            _file.Position = ViewportStartOffset;
            var bytes = new byte[(int)Math.Min(65536, DocumentLength - ViewportStartOffset)];
            int read = _file.ReadAtLeast(bytes, bytes.Length, false);
            VisibleBytes = bytes.AsSpan(0, read).ToArray();
            StatusText = "Pronto";
        }
        catch (Exception ex)
        {
            VisibleBytes = [];
            StatusText = "Erro de leitura: " + ex.Message;
        }
    }
}
