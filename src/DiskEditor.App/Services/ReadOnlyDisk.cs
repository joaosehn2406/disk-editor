using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace DiskEditor.App.Services;

/// <summary>Reads whole logical sectors; never requests write access to the device.</summary>
internal sealed class ReadOnlyDisk : IDisposable
{
    private readonly SafeFileHandle _handle;
    public long Length { get; }
    public int SectorSize { get; }

    public ReadOnlyDisk(string path, long length, int sectorSize)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("A leitura de discos físicos requer Windows.");
        if (sectorSize < 512 || sectorSize > 65536 || (sectorSize & (sectorSize - 1)) != 0 || length < sectorSize || length % sectorSize != 0)
            throw new IOException("Geometria do disco inválida.");
        Length = length;
        SectorSize = sectorSize;
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    public byte[] Read(long offset, int count)
    {
        if (offset < 0 || offset >= Length || count < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        count = (int)Math.Min(count, Length - offset);
        long start = offset / SectorSize * SectorSize;
        int skip = (int)(offset - start);
        int size = checked((skip + count + SectorSize - 1) / SectorSize * SectorSize);
        var buffer = new byte[size];
        int read = RandomAccess.Read(_handle, buffer, start);
        if (read != size)
            throw new IOException("O disco não retornou todos os setores solicitados.");
        return buffer.AsSpan(skip, count).ToArray();
    }

    public void Dispose() => _handle.Dispose();
}
