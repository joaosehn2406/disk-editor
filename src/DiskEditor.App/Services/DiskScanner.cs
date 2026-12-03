using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DiskEditor.App.Services;

/// <summary>Uma partição encontrada: LBA inicial, tamanho em setores e tipo.</summary>
internal sealed record PartitionInfo(
    ulong Start,
    ulong Length,
    string Type);

/// <summary>Um disco encontrado: nome (/dev/...), tamanho, setor, erro e partições.</summary>
internal sealed record DiskInfo(
    string Name,
    ulong Bytes,
    uint Sector,
    string Error,
    List<PartitionInfo> Partitions);

/// <summary>Resultado da detecção: lista de discos e erro geral.</summary>
internal sealed record ScanResult(
    List<DiskInfo> Disks,
    string Error);

/// <summary>Ponte com o C para detectar discos: chama de_scan e de_parse e transforma os callbacks em listas.</summary>
internal static class DiskScanner
{
    /// <summary>Cópia em C# da struct de_partition do diskengine.h.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct NativePartition
    {
        public ulong Start;
        public ulong Length;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 48)]
        public string Type;
    }

    /// <summary>Formato do callback que o C chama para cada disco.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DiskCallback(
        IntPtr user,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        ulong bytes,
        uint sector,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string error);

    /// <summary>Formato do callback que o C chama para cada partição.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PartitionCallback(
        IntPtr user,
        in NativePartition partition);

    /// <summary>Formato da função de leitura que o parser usa para pedir setores.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ReadCallback(IntPtr context, ulong offset, IntPtr buffer, nuint length);

    /// <summary>Função de_scan do libdiskengine.so (linux.c).</summary>
    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_scan(
        DiskCallback disk,
        PartitionCallback partition,
        IntPtr user);

    /// <summary>Função de_parse do libdiskengine.so (parser.c).</summary>
    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_parse(ReadCallback read, IntPtr context, ulong bytes, uint sector,
        PartitionCallback partition, IntPtr user, [Out] byte[] error, nuint errorSize);

    /// <summary>Relê a tabela de partições de um disco negado usando o descritor do auxiliar root.</summary>
    private static DiskInfo ParseElevated(DiskInfo disk)
    {
        Microsoft.Win32.SafeHandles.SafeFileHandle handle;
        try { handle = ElevatedAccess.Open(disk.Name, out _); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return disk with { Error = "Root não conseguiu abrir: " + ex.Message };
        }
        using (handle)
        {
            var partitions = new List<PartitionInfo>();
            string? readError = null;
            ReadCallback read = (_, offset, buffer, length) =>
            {
                try
                {
                    var bytes = new byte[checked((int)length)];
                    int total = 0;
                    while (total < bytes.Length)
                    {
                        int got = RandomAccess.Read(handle, bytes.AsSpan(total), checked((long)offset) + total);
                        if (got == 0) return 0;
                        total += got;
                    }
                    Marshal.Copy(bytes, 0, buffer, bytes.Length);
                    return 1;
                }
                catch (Exception ex)
                {
                    readError = ex.Message;
                    return 0;
                }
            };
            PartitionCallback emit = (IntPtr _, in NativePartition part) =>
                partitions.Add(new PartitionInfo(part.Start, part.Length, part.Type));
            var error = new byte[256];
            int result = de_parse(read, IntPtr.Zero, disk.Bytes, disk.Sector, emit, IntPtr.Zero, error, (nuint)error.Length);
            GC.KeepAlive(read);
            GC.KeepAlive(emit);
            if (result == 0) return disk with { Error = string.Empty, Partitions = partitions };
            int end = Array.IndexOf(error, (byte)0);
            return disk with
            {
                Error = readError ?? Encoding.UTF8.GetString(error, 0, end < 0 ? error.Length : end),
                Partitions = []
            };
        }
    }

    /// <summary>Detecta todos os discos e partições do computador.</summary>
    public static ScanResult Scan()
    {
        var disks = new List<DiskInfo>();

        DiskCallback disk = (_, name, bytes, sector, error) =>
            disks.Add(new DiskInfo(name, bytes, sector, error, []));

        PartitionCallback partition = (_, in nativePartition) =>
            disks[^1].Partitions.Add(new PartitionInfo(
                nativePartition.Start,
                nativePartition.Length,
                nativePartition.Type));

        int result = de_scan(disk, partition, IntPtr.Zero);

        GC.KeepAlive(disk);
        GC.KeepAlive(partition);

        if (ElevatedAccess.IsActive)
        {
            for (int i = 0; i < disks.Count; i++)
            {
                var item = disks[i];
                if (item.Error.Length > 0 && item.Partitions.Count == 0 && item.Bytes > 0 && item.Sector > 0 &&
                    item.Name.StartsWith("/dev/", StringComparison.Ordinal))
                    disks[i] = ParseElevated(item);
            }
        }

        string error = result == 0
            ? string.Empty
            : $"Falha na enumeração de dispositivos (erro {result}).";

        return new ScanResult(disks, error);
    }
}
