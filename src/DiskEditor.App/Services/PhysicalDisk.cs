using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DiskEditor.App.Services;

/// <summary>Accesses whole logical sectors through a handle tied to a single physical device (Windows or Linux).</summary>
internal sealed class PhysicalDisk : IDisposable
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const int ErrorAccessDenied = 5;

    private readonly SafeFileHandle _handle;
    public long Length { get; }
    public int SectorSize { get; }
    public bool CanWrite => WriteOpenError is null;
    public string? WriteOpenError { get; }

    public bool IsElevated { get; }

    public PhysicalDisk(string path, long length, int sectorSize, bool allowReadOnly = false)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("A leitura de discos físicos requer Windows ou Linux.");
        if (sectorSize < 512 || sectorSize > 65536 || (sectorSize & (sectorSize - 1)) != 0 || length < sectorSize || length % sectorSize != 0)
            throw new IOException("Geometria do disco inválida.");
        Length = length;
        SectorSize = sectorSize;
        if (OperatingSystem.IsLinux())
        {
            _handle = OpenLinuxDevice(path, allowReadOnly, out string? writeError, out bool elevated);
            WriteOpenError = writeError;
            IsElevated = elevated;
            return;
        }
        _handle = OpenDevice(path, GenericRead | GenericWrite, out int error);
        if (_handle.IsInvalid)
        {
            _handle.Dispose();
            WriteOpenError = $"O Windows recusou a abertura de {path} para gravação. {DescribeError(error)}";
            _handle = OpenDevice(path, GenericRead, out error);
            if (_handle.IsInvalid)
            {
                _handle.Dispose();
                throw new IOException($"{WriteOpenError} A abertura para leitura também falhou. {DescribeError(error)}");
            }
        }
    }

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
        if (OperatingSystem.IsLinux())
        {
            WriteLinux(start, sector, lba);
            return VerifyWrite(start, sector, lba);
        }
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Gravação em disco físico suportada apenas no Windows e no Linux.");
        var position = new NativeOverlapped
        {
            OffsetLow = unchecked((int)start),
            OffsetHigh = (int)(start >> 32)
        };
        // O Windows aplica as restrições dos volumes montados ao receber WriteFile.
        if (!WriteFile(_handle, sector, sector.Length, out int written, ref position))
        {
            int error = Marshal.GetLastPInvokeError();
            string detail = error == ErrorAccessDenied
                ? "Volumes montados podem impedir a gravação direta de setores."
                : "Confira o setor antes de outra gravação.";
            throw new IOException($"O Windows recusou a gravação no LBA {lba}. {DescribeError(error)} {detail}");
        }
        if (written != sector.Length)
            throw new IOException($"Resultado indeterminado no LBA {lba}. O Windows informou {written} de " +
                $"{sector.Length} bytes gravados. Confira o setor antes de outra gravação.");

        if (!FlushFileBuffers(_handle))
        {
            int error = Marshal.GetLastPInvokeError();
            throw new IOException($"Resultado indeterminado no LBA {lba}. Falha ao descarregar o cache de gravação. " +
                $"{DescribeError(error)} Confira o setor antes de outra gravação.");
        }
        return VerifyWrite(start, sector, lba);
    }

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

    private byte[] ReadSectors(long start, int size)
    {
        var buffer = new byte[size];
        if (RandomAccess.Read(_handle, buffer, start) != size)
            throw new IOException("O disco não retornou todos os setores solicitados.");
        return buffer;
    }

    public void Dispose() => _handle.Dispose();

    private static SafeFileHandle OpenLinuxDevice(string path, bool allowReadOnly, out string? writeError,
        out bool elevated)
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

    private void WriteLinux(long start, byte[] sector, long lba)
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

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(SafeFileHandle handle);

    private static SafeFileHandle OpenDevice(string path, uint access, out int error)
    {
        var handle = CreateFileW(path, access, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        error = Marshal.GetLastPInvokeError();
        return handle;
    }

    private static string DescribeError(int error) => $"Win32 {error} — {Marshal.GetPInvokeErrorMessage(error)}";

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr securityAttributes, FileMode creationDisposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle handle, [In] byte[] buffer, int bytesToWrite,
        out int bytesWritten, ref NativeOverlapped position);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle handle);
}
