using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskEditor.App.Services;

internal static class VolumeLookup
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string name,
        uint access,
        uint share,
        IntPtr security,
        uint creation,
        uint flags,
        IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint code,
        IntPtr input,
        int inputSize,
        byte[] output,
        int outputSize,
        out int returned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstVolume(
        StringBuilder name,
        int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextVolume(
        IntPtr find,
        StringBuilder name,
        int length);

    [DllImport("kernel32.dll")]
    private static extern bool FindVolumeClose(IntPtr find);

    private static void AddVolume(
        Dictionary<(int Disk, long Offset), string> volumes,
        string root,
        string device)
    {
        using var handle = CreateFile(device, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var data = new byte[32];

        if (handle.IsInvalid)
        {
            return;
        }

        bool lookupSucceeded = DeviceIoControl(
            handle,
            0x00560000,
            IntPtr.Zero,
            0,
            data,
            data.Length,
            out int returned,
            IntPtr.Zero);

        if (!lookupSucceeded || returned < 32)
        {
            return;
        }

        if (BitConverter.ToUInt32(data, 0) != 1)
        {
            return;
        }

        volumes.TryAdd((BitConverter.ToInt32(data, 8), BitConverter.ToInt64(data, 16)), root);
    }

    public static Dictionary<(int Disk, long Offset), string> FindMountedVolumes()
    {
        var volumes = new Dictionary<(int, long), string>();
        if (!OperatingSystem.IsWindows())
        {
            return volumes;
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                string root = drive.Name;
                if (root.Length != 3 || root[1] != ':')
                {
                    continue;
                }

                AddVolume(volumes, root, @"\\.\" + root[..2]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        var name = new StringBuilder(1024);
        var find = FindFirstVolume(name, name.Capacity);
        if (find != new IntPtr(-1))
        {
            try
            {
                do
                {
                    string root = name.ToString();
                    AddVolume(volumes, root, root.TrimEnd('\\'));
                    name.Clear();
                } while (FindNextVolume(find, name, name.Capacity));
            }
            finally
            {
                FindVolumeClose(find);
            }
        }

        return volumes;
    }
}
