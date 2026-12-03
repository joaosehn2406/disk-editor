using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DiskEditor.App.Services;

/// <summary>Descobre onde cada partição está montada (/, /home, /boot...).</summary>
internal static class VolumeLookup
{
    /// <summary>Devolve, para cada par (disco, início da partição), o dispositivo e os pontos de montagem.</summary>
    public static Dictionary<(string Disk, long Offset), List<string>> FindMountedVolumes()
    {
        var volumes = new Dictionary<(string, long), List<string>>();
        FindLinuxVolumes(volumes);
        return volumes;
    }

    /// <summary>Cruza /proc/self/mountinfo com o início de cada partição em /sys/block.</summary>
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

    /// <summary>Segue links (ex.: /dev/mapper/x) até o dispositivo real.</summary>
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

    /// <summary>Desfaz os escapes do mountinfo (\040 vira espaço).</summary>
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
