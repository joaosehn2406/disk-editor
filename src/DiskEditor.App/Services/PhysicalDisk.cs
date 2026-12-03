using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskEditor.App.Services;

/// <summary>Acesso bruto a um disco (/dev/...): lê e grava setores inteiros.</summary>
internal sealed class PhysicalDisk : IDisposable
{
    private readonly SafeFileHandle _handle;
    public long Length { get; }
    public int SectorSize { get; }
    public bool CanWrite => WriteOpenError is null;
    public string? WriteOpenError { get; }
    public bool IsElevated { get; }

    /// <summary>Abre o disco para leitura e gravação (pelo auxiliar root, se o acesso for negado).</summary>
    public PhysicalDisk(string path, long length, int sectorSize, bool allowReadOnly = false)
    {
        if (sectorSize < 512 || sectorSize > 65536 || (sectorSize & (sectorSize - 1)) != 0 || length < sectorSize || length % sectorSize != 0)
            throw new IOException("Geometria do disco inválida.");
        Length = length;
        SectorSize = sectorSize;
        _handle = OpenDevice(path, allowReadOnly, out string? writeError, out bool elevated);
        WriteOpenError = writeError;
        IsElevated = elevated;
    }

    /// <summary>Lê bytes a partir de um offset, alinhando a leitura em setores inteiros.</summary>
    public byte[] Read(long offset, int count)
    {
        if (offset < 0 || offset >= Length || count < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        count = (int)Math.Min(count, Length - offset);
        long start = offset / SectorSize * SectorSize;
        int skip = (int)(offset - start);
        int size = checked((skip + count + SectorSize - 1) / SectorSize * SectorSize);
        var buffer = ReadSectors(start, size);
        return buffer.AsSpan(skip, count).ToArray();
    }

    /// <summary>Troca 1 byte: confere a prévia, grava o setor, força o disco e relê para verificar.</summary>
    public byte[] ChangeByte(long offset, byte[] preview, byte value)
    {
        if (WriteOpenError is { } openError) throw new UnauthorizedAccessException(openError);
        if (offset < 0 || offset >= Length || preview.Length != SectorSize)
            throw new ArgumentOutOfRangeException(nameof(offset));
        long start = offset / SectorSize * SectorSize;
        byte[] sector = ReadSectors(start, SectorSize);
        if (!sector.AsSpan().SequenceEqual(preview))
            throw new InvalidOperationException("O setor físico mudou desde a prévia. Abra a edição novamente.");
        int index = (int)(offset - start);
        if (sector[index] == value) return sector;
        sector[index] = value;

        long lba = start / SectorSize;
        WriteSector(start, sector, lba);
        return VerifyWrite(start, sector, lba);
    }

    /// <summary>Grava o setor inteiro (pwrite) e força a saída do cache para o disco (fsync).</summary>
    private void WriteSector(long start, byte[] sector, long lba)
    {
        try
        {
            RandomAccess.Write(_handle, sector, start);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"O Linux recusou a gravação no LBA {lba}: {ex.Message} " +
                "Se a partição estiver montada, o kernel pode bloquear a escrita (CONFIG_BLK_DEV_WRITE_MOUNTED). " +
                "Confira o setor antes de outra gravação.", ex);
        }
        if (fsync(_handle) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new IOException($"Resultado indeterminado no LBA {lba}. fsync falhou (errno {error} — " +
                $"{Marshal.GetPInvokeErrorMessage(error)}). Confira o setor antes de outra gravação.");
        }
    }

    /// <summary>Relê o setor e confere que o disco guardou o que foi gravado.</summary>
    private byte[] VerifyWrite(long start, byte[] sector, long lba)
    {
        byte[] verified;
        try
        {
            verified = ReadSectors(start, SectorSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Resultado indeterminado no LBA {lba}. Falha na releitura. " +
                $"{ex.Message} Confira o setor antes de outra gravação.", ex);
        }
        if (!verified.AsSpan().SequenceEqual(sector))
            throw new IOException($"O setor físico no LBA {lba} divergiu após a gravação. Confira o conteúdo atual.");
        return verified;
    }

    /// <summary>Lê setores inteiros do disco.</summary>
    private byte[] ReadSectors(long start, int size)
    {
        var buffer = new byte[size];
        if (RandomAccess.Read(_handle, buffer, start) != size)
            throw new IOException("O disco não retornou todos os setores solicitados.");
        return buffer;
    }

    /// <summary>Fecha o disco.</summary>
    public void Dispose() => _handle.Dispose();

    /// <summary>Tenta abrir o /dev para gravação; se negado, usa o auxiliar root ou abre só para leitura.</summary>
    private static SafeFileHandle OpenDevice(string path, bool allowReadOnly, out string? writeError, out bool elevated)
    {
        writeError = null;
        elevated = false;
        try
        {
            return File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            if (ElevatedAccess.IsDenied(ex) && ElevatedAccess.IsActive)
            {
                var handle = ElevatedAccess.Open(path, out bool writable);
                elevated = true;
                if (!writable) writeError = $"Nem o root conseguiu abrir {path} para gravação.";
                return handle;
            }
            if (ElevatedAccess.IsDenied(ex) && !allowReadOnly) throw new ElevationRequiredException(path, ex);
            writeError = $"O Linux recusou a abertura de {path} para gravação ({ex.Message}). " +
                "Use Ferramentas → Editar tudo como root.";
        }
        try
        {
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new UnauthorizedAccessException($"{writeError} A abertura para leitura também falhou ({ex.Message}).", ex);
        }
    }

    /// <summary>Chamada fsync da libc: força a gravação a sair do cache e ir para o disco.</summary>
    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(SafeFileHandle handle);
}
