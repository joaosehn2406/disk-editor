using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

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

    [DllImport("diskengine", CallingConvention = CallingConvention.Cdecl)]
    private static extern int de_scan(
        DiskCallback disk,
        PartitionCallback partition,
        IntPtr user);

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
