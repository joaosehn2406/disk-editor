using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace DiskEditor.App.Services;

internal sealed record PartitionInfo(
    ulong Start,
    ulong Length,
    string Type);

internal sealed record DiskInfo(
    string Name,
    ulong Bytes,
    uint Sector,
    string Error,
    List<PartitionInfo> Partitions);

internal sealed record ScanResult(
    List<DiskInfo> Disks,
    string Error);

internal static class DiskScanner
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct NativePartition
    {
        public ulong Start;
        public ulong Length;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 48)]
        public string Type;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DiskCallback(
        IntPtr user,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        ulong bytes,
        uint sector,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PartitionCallback(
        IntPtr user,
        in NativePartition partition);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ReadCallback(IntPtr context, ulong offset, IntPtr buffer, nuint length);

    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_scan(
        DiskCallback disk,
        PartitionCallback partition,
        IntPtr user);

    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_parse(ReadCallback read, IntPtr context, ulong bytes, uint sector,
        PartitionCallback partition, IntPtr user, [Out] byte[] error, nuint errorSize);

    public static DiskInfo ScanVirtual(QemuVmSession session)
    {
        var partitions = new List<PartitionInfo>();
        string? readError = null;
        uint sector = QemuVmSession.LogicalSectorSize;
        // O parser C é síncrono. O chamador o executa fora da thread da interface.
        ReadCallback read = (_, offset, buffer, length) =>
        {
            try
            {
                byte[] bytes = session.ReadAsync(checked((long)offset), checked((int)length)).GetAwaiter().GetResult();
                if ((nuint)bytes.Length != length) return 0;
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
        int result = de_parse(read, IntPtr.Zero, (ulong)session.Length, sector, emit, IntPtr.Zero,
            error, (nuint)error.Length);
        string message = string.Empty;
        if (result != 0)
        {
            partitions.Clear();
            int end = Array.IndexOf(error, (byte)0);
            message = readError ?? Encoding.UTF8.GetString(error, 0, end < 0 ? error.Length : end);
        }
        return new DiskInfo("Disco de inicialização da VM", (ulong)session.Length, sector, message, partitions);
    }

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

        string error = result == 0
            ? string.Empty
            : $"Falha na enumeração de dispositivos (erro {result}).";

        return new ScanResult(disks, error);
    }
}
