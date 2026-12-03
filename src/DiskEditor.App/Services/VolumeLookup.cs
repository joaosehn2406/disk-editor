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
        Dictionary<(string Disk, long Offset), List<string>> volumes,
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

        volumes.TryAdd(($"Disco físico {BitConverter.ToInt32(data, 8)}", BitConverter.ToInt64(data, 16)), [root]);
    }

    public static Dictionary<(string Disk, long Offset), List<string>> FindMountedVolumes()
    {
        var volumes = new Dictionary<(string, long), List<string>>();
        if (OperatingSystem.IsLinux())
        {
            FindLinuxVolumes(volumes);
            return volumes;
        }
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

    private static void FindLinuxVolumes(Dictionary<(string Disk, long Offset), List<string>> volumes)
    {
        var mounts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try
        {
            foreach (string line in File.ReadLines("/proc/self/mountinfo"))
            {
                string[] fields = line.Split(' ');
                int separator = Array.IndexOf(fields, "-");
                if (separator < 5 || separator + 2 >= fields.Length) continue;
                string source = ResolveDevice(Unescape(fields[separator + 2]));
                if (!source.StartsWith("/dev/", StringComparison.Ordinal)) continue;
                string mountPoint = Unescape(fields[4]);
                if (!mounts.TryGetValue(source, out var list)) mounts[source] = list = [];
                if (!list.Contains(mountPoint)) list.Add(mountPoint);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        IEnumerable<string> disks;
        try { disks = Directory.EnumerateDirectories("/sys/block"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        foreach (string diskDirectory in disks)
        {
            string disk = Path.GetFileName(diskDirectory);
            string diskDevice = "/dev/" + disk;
            if (mounts.TryGetValue(diskDevice, out var wholeDisk))
                volumes.TryAdd((diskDevice, 0), wholeDisk);
            IEnumerable<string> children;
            try { children = Directory.EnumerateDirectories(diskDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string partitionDirectory in children)
            {
                string startFile = Path.Combine(partitionDirectory, "start");
                if (!File.Exists(Path.Combine(partitionDirectory, "partition")) || !File.Exists(startFile)) continue;
                try
                {
                    if (!long.TryParse(File.ReadAllText(startFile).Trim(), out long start)) continue;
                    string partitionDevice = "/dev/" + Path.GetFileName(partitionDirectory);
                    var roots = mounts.TryGetValue(partitionDevice, out var found) ? found : [];
                    roots = [partitionDevice, .. roots];
                    volumes.TryAdd((diskDevice, start * 512), roots);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static string ResolveDevice(string path)
    {
        try
        {
            var target = new FileInfo(path).ResolveLinkTarget(true);
            return target?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return path;
        }
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var result = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 3 < value.Length &&
                value[i + 1] is >= '0' and <= '7' && value[i + 2] is >= '0' and <= '7' && value[i + 3] is >= '0' and <= '7')
            {
                result.Append((char)Convert.ToInt32(value.Substring(i + 1, 3), 8));
                i += 3;
            }
            else result.Append(value[i]);
        }
        return result.ToString();
    }
}
