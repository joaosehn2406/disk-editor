using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using DiskEditor.App.Services;

namespace DiskEditor.App.ViewModels;

public sealed partial class MainViewModel
{
    internal sealed record DiskBytePreview(string Name, int SectorSize, long Offset, byte[] Sector,
        PhysicalDisk? Device, FileStream? File)
    {
        public long Lba => Offset / SectorSize;
        public int ByteInSector => (int)(Offset % SectorSize);
        public byte Value => Sector[ByteInSector];
    }

    private IReadOnlySet<long> _modifiedOffsets = new HashSet<long>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditByte))]
    public partial bool IsBusy { get; set; }

    public bool CanEditByte => !IsBusy && HasDocument && (_disk?.CanWrite == true || _file?.CanWrite == true);

    private void RefreshActions()
    {
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(CanEditByte));
    }

    internal Task<DiskBytePreview> PreviewDiskByteAsync()
    {
        if (!CanEditByte) throw new InvalidOperationException("Abra um disco ou arquivo com acesso de gravação para editar.");
        long offset = SelectedOffset;
        int sectorSize = LogicalSectorSize;
        long sectorStart = offset / sectorSize * sectorSize;
        var device = _disk;
        var file = _file;
        var sector = file is not null
            ? ReadFileRange(file, sectorStart, (int)Math.Min(sectorSize, file.Length - sectorStart))
            : device!.Read(sectorStart, sectorSize);
        return Task.FromResult(new DiskBytePreview(DocumentName, sectorSize, offset, sector, device, file));
    }

    private static byte[] ReadFileRange(FileStream file, long start, int count)
    {
        var buffer = new byte[Math.Max(0, count)];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = RandomAccess.Read(file.SafeFileHandle, buffer.AsSpan(total), start + total);
            if (read == 0) break;
            total += read;
        }
        return total == buffer.Length ? buffer : buffer.AsSpan(0, total).ToArray();
    }

    private static byte[] ChangeFileByte(FileStream file, DiskBytePreview preview, byte value)
    {
        long start = preview.Offset - preview.ByteInSector;
        byte[] current = ReadFileRange(file, start, preview.Sector.Length);
        if (!current.AsSpan().SequenceEqual(preview.Sector))
            throw new InvalidOperationException("O arquivo mudou desde a prévia. Abra a edição novamente.");
        if (current[preview.ByteInSector] == value) return current;
        RandomAccess.Write(file.SafeFileHandle, new[] { value }, preview.Offset);
        file.Flush(true);
        byte[] verified = ReadFileRange(file, start, preview.Sector.Length);
        if (verified.Length <= preview.ByteInSector || verified[preview.ByteInSector] != value)
            throw new IOException($"O byte no offset 0x{preview.Offset:X} divergiu após a gravação. Confira o conteúdo atual.");
        return verified;
    }

    internal Task ApplyDiskByteAsync(DiskBytePreview preview, byte value)
    {
        if (!CanEditByte || _disk != preview.Device || _file != preview.File)
            throw new InvalidOperationException("O documento aberto mudou. Abra uma nova prévia.");
        IsBusy = true;
        try
        {
            byte[] verified = preview.File is { } file
                ? ChangeFileByte(file, preview, value)
                : preview.Device!.ChangeByte(preview.Offset, preview.Sector, value);
            if (_disk != preview.Device || _file != preview.File) return Task.CompletedTask;
            if (preview.File is not null) RefreshFileLocator();
            if (preview.Value != value)
            {
                _modifiedOffsets = new HashSet<long>(_modifiedOffsets) { preview.Offset };
                OnPropertyChanged(nameof(ModifiedOffsets));
            }
            LoadPage();
            UpdateInspector();
            StatusText = $"LBA {preview.Lba} · byte {preview.ByteInSector} · {preview.Value:X2} → {verified[preview.ByteInSector]:X2}";
        }
        finally { IsBusy = false; }
        return Task.CompletedTask;
    }
}
