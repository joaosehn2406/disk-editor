using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskEditor.App.Services;

internal sealed record FileExtent(long Logical, long Physical, long Length, uint Flags);

internal sealed record BlockDevice(string Device, string Disk, long Start, long DiskBytes, int DiskSector, bool IsPartition);

/// <summary>Where one byte of an open file lives on the disk.</summary>
internal sealed record DiskLocation(
    string Disk,
    long DiskOffset,
    int SectorSize,
    long DiskBytes,
    string Device,
    long DeviceOffset,
    int ExtentIndex,
    int ExtentCount,
    string? Warning)
{
    public long Lba => DiskOffset / SectorSize;
}

/// <summary>
/// Linux: maps offsets inside a file to absolute disk offsets. Uses FIEMAP for the extents and, on btrfs,
/// the chunk tree (through the root helper) to turn the btrfs logical address into a device offset.
/// </summary>
internal sealed class FileLocator
{
    private const uint ExtentLast = 0x1;
    private const uint ExtentUnknown = 0x2;
    private const uint ExtentDelalloc = 0x4;
    private const uint ExtentEncoded = 0x8;
    private const uint ExtentEncrypted = 0x80;
    private const uint ExtentNotAligned = 0x100;
    private const uint ExtentInline = 0x200;
    private const uint ExtentUnwritten = 0x800;
    private const ulong BtrfsMagic = 0x9123683E;

    private readonly string _path;
    private readonly List<FileExtent> _extents;
    private readonly BlockDevice? _device;
    private readonly Dictionary<int, (BlockDevice Device, long Physical)> _btrfs = new();

    public string FileSystem { get; }
    public bool IsBtrfs { get; }
    public string? Error { get; }

    private FileLocator(string path, string fileSystem, bool btrfs, List<FileExtent> extents, BlockDevice? device, string? error)
    {
        _path = path;
        FileSystem = fileSystem;
        IsBtrfs = btrfs;
        _extents = extents;
        _device = device;
        Error = error;
    }

    public static FileLocator? TryCreate(SafeFileHandle handle, string path)
    {
        if (!OperatingSystem.IsLinux()) return null;
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            int fd = (int)handle.DangerousGetHandle();
            var error = new byte[256];
            if (de_file_info_get(fd, out var info, error, (nuint)error.Length) != 0)
                return new FileLocator(path, "?", false, [], null, Text(error));
            bool btrfs = info.FsMagic == BtrfsMagic;
            string fs = FileSystemName(info.FsMagic);

            var extents = new List<FileExtent>();
            ExtentCallback emit = (IntPtr _, in NativeExtent e) =>
                extents.Add(new FileExtent((long)e.Logical, (long)e.Physical, (long)e.Length, e.Flags));
            int result = de_file_extents(fd, emit, IntPtr.Zero, error, (nuint)error.Length);
            GC.KeepAlive(emit);
            if (result != 0) return new FileLocator(path, fs, btrfs, [], null, Text(error));

            BlockDevice? device = null;
            string? deviceError = null;
            if (!btrfs)
            {
                device = ResolveSysfs($"/sys/dev/block/{info.Major}:{info.Minor}");
                if (device is null)
                    deviceError = $"O sistema de arquivos {fs} não fica num dispositivo de bloco (dev {info.Major}:{info.Minor}).";
            }
            return new FileLocator(path, fs, btrfs, extents, device, deviceError);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new FileLocator(path, "?", false, [], null, "Motor nativo indisponível: " + ex.Message);
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }

    public DiskLocation? Locate(long fileOffset, out string message)
    {
        if (Error is not null)
        {
            message = Error;
            return null;
        }
        int index = _extents.FindIndex(e => fileOffset >= e.Logical && fileOffset < e.Logical + e.Length);
        if (index < 0)
        {
            message = _extents.Count == 0
                ? "Arquivo sem blocos alocados (vazio ou esparso)."
                : "Byte num buraco do arquivo esparso: não ocupa setor no disco.";
            return null;
        }
        var extent = _extents[index];
        if ((extent.Flags & ExtentInline) != 0)
        {
            message = IsBtrfs
                ? "Dados inline: o btrfs guarda este arquivo pequeno dentro dos metadados, sem setor próprio."
                : "Dados inline nos metadados do sistema de arquivos: sem setor próprio.";
            return null;
        }
        if ((extent.Flags & (ExtentUnknown | ExtentDelalloc)) != 0)
        {
            message = "Bloco ainda não alocado no disco (gravação pendente).";
            return null;
        }

        string? warning = null;
        if ((extent.Flags & ExtentEncoded) != 0)
            warning = "Extent comprimido: no disco os bytes estão comprimidos (zstd/lzo/zlib); o offset aponta para o início do bloco comprimido.";
        else if ((extent.Flags & ExtentEncrypted) != 0)
            warning = "Extent criptografado: no disco os bytes não aparecem em claro.";
        else if ((extent.Flags & ExtentUnwritten) != 0)
            warning = "Extent pré-alocado e ainda não escrito: o disco pode conter lixo, o arquivo lê zeros.";
        else if ((extent.Flags & ExtentNotAligned) != 0)
            warning = "Extent não alinhado a bloco.";

        long delta = (extent.Flags & ExtentEncoded) != 0 ? 0 : fileOffset - extent.Logical;
        BlockDevice device;
        long deviceOffset;
        if (IsBtrfs)
        {
            if (!_btrfs.TryGetValue(index, out var mapped))
            {
                if (!ElevatedAccess.IsActive)
                {
                    message = $"btrfs · endereço lógico 0x{extent.Physical + delta:X}. Libere a edição como root " +
                              "(Ferramentas → Editar tudo como root) para converter em setor do disco.";
                    return null;
                }
                try
                {
                    var (physical, devicePath) = ElevatedAccess.BtrfsMap(_path, extent.Physical);
                    var resolved = ResolveDevicePath(devicePath)
                        ?? throw new IOException($"Dispositivo do btrfs não identificado ({devicePath}).");
                    mapped = (resolved, physical);
                    _btrfs[index] = mapped;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    message = "btrfs: " + ex.Message;
                    return null;
                }
            }
            device = mapped.Device;
            deviceOffset = mapped.Physical + delta;
            string checksum = "btrfs confere somas de verificação: alterar o setor direto faz a leitura do arquivo falhar (EIO).";
            warning = warning is null ? checksum : warning + " " + checksum;
        }
        else
        {
            device = _device!;
            deviceOffset = extent.Physical + delta;
        }

        if (!device.IsPartition && !device.Disk.Equals(device.Device, StringComparison.Ordinal))
            warning = (warning is null ? "" : warning + " ") + "Dispositivo mapeado (LVM/LUKS/RAID): offset relativo a " + device.Disk + ".";

        long diskOffset = device.Start + deviceOffset;
        message = string.Empty;
        return new DiskLocation(device.Disk, diskOffset, device.DiskSector, device.DiskBytes, device.Device,
            deviceOffset, index + 1, _extents.Count, warning);
    }

    public static BlockDevice? ResolveDevicePath(string devicePath)
    {
        if (string.IsNullOrEmpty(devicePath)) return null;
        string real = devicePath;
        try { real = new FileInfo(devicePath).ResolveLinkTarget(true)?.FullName ?? devicePath; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return ResolveSysfs("/sys/class/block/" + Path.GetFileName(real));
    }

    public static BlockDevice? ResolveSysfs(string link)
    {
        try
        {
            if (!Directory.Exists(link)) return null;
            string real = new DirectoryInfo(link).ResolveLinkTarget(true)?.FullName ?? link;
            string name = Path.GetFileName(real);
            bool partition = File.Exists(Path.Combine(real, "partition"));
            string diskDirectory = partition ? Path.GetDirectoryName(real)! : real;
            string disk = Path.GetFileName(diskDirectory);
            long start = partition ? ReadLong(Path.Combine(real, "start")) * 512 : 0;
            long bytes = ReadLong(Path.Combine(diskDirectory, "size")) * 512;
            int sector = (int)ReadLong(Path.Combine(diskDirectory, "queue", "logical_block_size"));
            if (sector <= 0) sector = 512;
            return new BlockDevice("/dev/" + name, "/dev/" + disk, start, bytes, sector, partition);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private static long ReadLong(string file) =>
        File.Exists(file) && long.TryParse(File.ReadAllText(file).Trim(), out long value) ? value : 0;

    private static string FileSystemName(ulong magic) => magic switch
    {
        0xEF53 => "ext4",
        0x4D44 => "vfat",
        BtrfsMagic => "btrfs",
        0x58465342 => "xfs",
        0x5346544E => "ntfs",
        0x7366746E => "ntfs3",
        0x2011BAB0 => "exfat",
        0xF2F52010 => "f2fs",
        0x01021994 => "tmpfs",
        0x794C7630 => "overlay",
        0x6969 => "nfs",
        0x65735546 => "fuse",
        _ => $"0x{magic:X}"
    };

    private static string Text(byte[] buffer)
    {
        int end = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileInfo
    {
        public uint Major;
        public uint Minor;
        public ulong FsMagic;
        public ulong Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeExtent
    {
        public ulong Logical;
        public ulong Physical;
        public ulong Length;
        public uint Flags;
        public uint Reserved;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ExtentCallback(IntPtr user, in NativeExtent extent);

    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_file_info_get(int fd, out NativeFileInfo info, [Out] byte[] error, nuint errorSize);

    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_file_extents(int fd, ExtentCallback emit, IntPtr user, [Out] byte[] error, nuint errorSize);

    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_btrfs_map(int fd, ulong logical, out ulong physical, out ulong devid,
        [Out] byte[] device, nuint deviceSize, [Out] byte[] error, nuint errorSize);

    public static (long Physical, string Device) BtrfsMapLocal(SafeFileHandle handle, long logical)
    {
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            var device = new byte[1024];
            var error = new byte[256];
            int result = de_btrfs_map((int)handle.DangerousGetHandle(), (ulong)logical, out ulong physical, out _,
                device, (nuint)device.Length, error, (nuint)error.Length);
            if (result != 0) throw new IOException(Text(error));
            return ((long)physical, Text(device));
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }
}
