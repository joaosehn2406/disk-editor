using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace DiskEditor.App.Services;

/// <summary>Raised when a path needs root and the elevated helper is not running yet.</summary>
internal sealed class ElevationRequiredException(string path, Exception inner)
    : UnauthorizedAccessException($"{path} exige root para gravação.", inner)
{
    public string Path { get; } = path;
}

internal sealed record ElevatedEntry(string Name, bool IsDirectory);

/// <summary>
/// Linux: a root helper started with pkexec (or sudo) opens files, folders and devices and hands the open
/// descriptor back over a Unix socket, so the interface keeps running as the user and still writes anywhere.
/// </summary>
internal static class ElevatedAccess
{
    public const string HelperFlag = "--elevated-helper";
    private const int MaxPacket = 65536;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly object Gate = new();
    private static Socket? _channel;
    private static Process? _process;

    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    public static bool IsSupported => OperatingSystem.IsLinux();

    public static bool IsActive => IsSupported &&
        (Environment.IsPrivilegedProcess || (_channel is { Connected: true } && _process is { HasExited: false }));

    public static bool IsDenied(Exception ex) => ex is UnauthorizedAccessException ||
        (ex is IOException io && (io.HResult & 0xFFFF) is 1 or 13);

    public static async Task<bool> StartAsync(Func<Task<string?>> askSudoPassword, CancellationToken token = default)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("O auxiliar root existe apenas no Linux.");
        if (IsActive) return true;
        Stop();

        bool pkexec = File.Exists("/usr/bin/pkexec");
        if (pkexec)
        {
            var result = await LaunchAsync(sudoPassword: null, token);
            if (result is true) return true;
            if (result is false) return false;
        }

        string? password = await askSudoPassword();
        if (password is null) return false;
        var sudo = await LaunchAsync(password, token);
        if (sudo is true) return true;
        throw new UnauthorizedAccessException("O sudo recusou a senha ou o usuário não está no grupo wheel/sudoers.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task<bool?> LaunchAsync(string? sudoPassword, CancellationToken token)
    {
        string directory = PrivateDirectory();
        string socketPath = System.IO.Path.Combine(directory, $"file-crispr-{Environment.ProcessId}-{Guid.NewGuid():N}.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Seqpacket, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(1);

        var (muxer, assembly) = HelperCommand();
        var start = new ProcessStartInfo
        {
            FileName = sudoPassword is null ? "/usr/bin/pkexec" : "sudo",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        if (sudoPassword is not null)
        {
            foreach (var arg in new[] { "-S", "-k", "-p", "" }) start.ArgumentList.Add(arg);
        }
        foreach (var arg in new[] { muxer, assembly, HelperFlag, socketPath }) start.ArgumentList.Add(arg);

        var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar o auxiliar root.");
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        if (sudoPassword is not null) await process.StandardInput.WriteLineAsync(sudoPassword);
        process.StandardInput.Close();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var accept = listener.AcceptAsync(timeout.Token).AsTask();
        var exit = process.WaitForExitAsync(timeout.Token);
        try
        {
            var finished = await Task.WhenAny(accept, exit);
            if (finished == accept && accept.IsCompletedSuccessfully)
            {
                lock (Gate)
                {
                    _channel = accept.Result;
                    _process = process;
                }
                return true;
            }
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync(CancellationToken.None);
            if (sudoPassword is null && process.ExitCode == 126) return false;
            if (sudoPassword is null) return null;
            string detail = (await stderr).Trim();
            throw new UnauthorizedAccessException(detail.Length > 0 ? detail : "O sudo recusou a autenticação.");
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            throw new TimeoutException("A autenticação de root não foi concluída a tempo.");
        }
        finally
        {
            try { File.Delete(socketPath); } catch (IOException) { }
            if (_process != process) process.Dispose();
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _channel?.Dispose();
            _channel = null;
            if (_process is { HasExited: false } running)
            {
                try { running.Kill(true); } catch (InvalidOperationException) { }
            }
            _process?.Dispose();
            _process = null;
        }
    }

    public static SafeFileHandle Open(string path, out bool writable)
    {
        if (Environment.IsPrivilegedProcess)
        {
            try
            {
                writable = true;
                return File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                writable = false;
                return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
        }
        lock (Gate)
        {
            var channel = RequireChannel();
            SendRequest(channel, new HelperRequest("open", path));
            var (reply, fd) = Receive(channel);
            var response = JsonSerializer.Deserialize<HelperResponse>(reply, Json)
                ?? throw new IOException("Resposta inválida do auxiliar root.");
            if (!response.Ok || fd < 0)
            {
                if (fd >= 0) close(fd);
                throw new IOException(response.Error ?? $"O auxiliar root não abriu {path}.");
            }
            writable = response.Writable;
            return new SafeFileHandle(fd, ownsHandle: true);
        }
    }

    public static List<ElevatedEntry> List(string path)
    {
        if (Environment.IsPrivilegedProcess)
        {
            var local = new List<ElevatedEntry>();
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
                local.Add(new ElevatedEntry(entry.Name, entry is DirectoryInfo));
            return local;
        }
        lock (Gate)
        {
            var channel = RequireChannel();
            SendRequest(channel, new HelperRequest("list", path));
            var entries = new List<ElevatedEntry>();
            while (true)
            {
                var (reply, fd) = Receive(channel);
                if (fd >= 0) close(fd);
                var response = JsonSerializer.Deserialize<HelperResponse>(reply, Json)
                    ?? throw new IOException("Resposta inválida do auxiliar root.");
                if (!response.Ok) throw new IOException(response.Error ?? $"O auxiliar root não listou {path}.");
                if (response.Entries is { } chunk) entries.AddRange(chunk);
                if (response.Done) return entries;
            }
        }
    }

    private static Socket RequireChannel()
    {
        if (_channel is { Connected: true } channel && _process is { HasExited: false }) return channel;
        throw new IOException("O auxiliar root foi encerrado. Libere a edição como root novamente.");
    }

    private static void SendRequest(Socket channel, HelperRequest request) =>
        channel.Send(JsonSerializer.SerializeToUtf8Bytes(request, Json));

    private static (string Json, int Fd) Receive(Socket channel)
    {
        var buffer = new byte[MaxPacket];
        int received = ReceiveWithFd(channel, buffer, out int fd);
        if (received <= 0)
        {
            Stop();
            throw new IOException("O auxiliar root encerrou a conexão.");
        }
        return (Encoding.UTF8.GetString(buffer, 0, received), fd);
    }

    private static (string Muxer, string Assembly) HelperCommand()
    {
        string assembly = typeof(ElevatedAccess).Assembly.Location;
        string runtime = RuntimeEnvironment.GetRuntimeDirectory();
        string muxer = System.IO.Path.GetFullPath(System.IO.Path.Combine(runtime, "..", "..", "..", "dotnet"));
        if (!File.Exists(muxer))
        {
            string? processPath = Environment.ProcessPath;
            muxer = processPath is not null && System.IO.Path.GetFileNameWithoutExtension(processPath) == "dotnet"
                ? processPath
                : "/usr/bin/dotnet";
        }
        return (muxer, assembly);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static string PrivateDirectory()
    {
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrEmpty(runtime) && Directory.Exists(runtime)) return runtime;
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"file-crispr-{Environment.UserName}");
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return directory;
    }

    public static int RunHelper(string socketPath)
    {
        using var channel = new Socket(AddressFamily.Unix, SocketType.Seqpacket, ProtocolType.Unspecified);
        channel.Connect(new UnixDomainSocketEndPoint(socketPath));
        var buffer = new byte[MaxPacket];
        while (true)
        {
            int received;
            try { received = channel.Receive(buffer); }
            catch (SocketException) { return 0; }
            if (received <= 0) return 0;
            HelperRequest? request;
            try { request = JsonSerializer.Deserialize<HelperRequest>(buffer.AsSpan(0, received), Json); }
            catch (JsonException) { request = null; }
            if (request is null)
            {
                Reply(channel, new HelperResponse(false, "Pedido inválido."), -1);
                continue;
            }
            if (request.Op == "open") HelperOpen(channel, request.Path);
            else if (request.Op == "list") HelperList(channel, request.Path);
            else if (request.Op == "btrfsmap") HelperBtrfsMap(channel, request.Path, request.Logical);
            else Reply(channel, new HelperResponse(false, "Operação desconhecida."), -1);
        }
    }

    private static void HelperOpen(Socket channel, string path)
    {
        SafeFileHandle? handle = null;
        bool writable = true;
        string? error = null;
        try { handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            writable = false;
            try { handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
            catch (Exception inner) when (inner is UnauthorizedAccessException or IOException) { error = inner.Message; }
        }
        using (handle)
        {
            if (handle is null)
            {
                Reply(channel, new HelperResponse(false, error), -1);
                return;
            }
            Reply(channel, new HelperResponse(true, null, writable), (int)handle.DangerousGetHandle());
        }
    }

    private static void HelperBtrfsMap(Socket channel, string path, long logical)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var (physical, device) = FileLocator.BtrfsMapLocal(handle, logical);
            Reply(channel, new HelperResponse(true, null, Physical: physical, Device: device), -1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            Reply(channel, new HelperResponse(false, ex.Message), -1);
        }
    }

    public static (long Physical, string Device) BtrfsMap(string path, long logical)
    {
        if (Environment.IsPrivilegedProcess)
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return FileLocator.BtrfsMapLocal(handle, logical);
        }
        lock (Gate)
        {
            var channel = RequireChannel();
            SendRequest(channel, new HelperRequest("btrfsmap", path, logical));
            var (reply, fd) = Receive(channel);
            if (fd >= 0) close(fd);
            var response = JsonSerializer.Deserialize<HelperResponse>(reply, Json)
                ?? throw new IOException("Resposta inválida do auxiliar root.");
            if (!response.Ok) throw new IOException(response.Error ?? "O auxiliar root não mapeou o endereço btrfs.");
            return (response.Physical, response.Device ?? string.Empty);
        }
    }

    private static void HelperList(Socket channel, string path)
    {
        try
        {
            var chunk = new List<ElevatedEntry>();
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                chunk.Add(new ElevatedEntry(entry.Name, entry is DirectoryInfo));
                if (chunk.Count == 200)
                {
                    Reply(channel, new HelperResponse(true, null, Entries: chunk), -1);
                    chunk = [];
                }
            }
            Reply(channel, new HelperResponse(true, null, Entries: chunk, Done: true), -1);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Reply(channel, new HelperResponse(false, ex.Message, Done: true), -1);
        }
    }

    private static void Reply(Socket channel, HelperResponse response, int fd) =>
        SendWithFd(channel, JsonSerializer.SerializeToUtf8Bytes(response, Json), fd);

    private sealed record HelperRequest(string Op, string Path, long Logical = 0);

    private sealed record HelperResponse(bool Ok, string? Error, bool Writable = false,
        List<ElevatedEntry>? Entries = null, bool Done = false, long Physical = 0, string? Device = null);

    private const int SolSocket = 1;
    private const int ScmRights = 1;
    private const int MsgCmsgCloexec = 0x40000000;
    private const int ControlSize = 24;

    [StructLayout(LayoutKind.Sequential)]
    private struct IoVec
    {
        public IntPtr Base;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MessageHeader
    {
        public IntPtr Name;
        public uint NameLength;
        public IntPtr Vector;
        public nuint VectorLength;
        public IntPtr Control;
        public nuint ControlLength;
        public int Flags;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern nint sendmsg(IntPtr socket, ref MessageHeader message, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern nint recvmsg(IntPtr socket, ref MessageHeader message, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    private static unsafe void SendWithFd(Socket channel, byte[] payload, int fd)
    {
        byte* control = stackalloc byte[ControlSize];
        new Span<byte>(control, ControlSize).Clear();
        fixed (byte* data = payload)
        {
            var vector = new IoVec { Base = (IntPtr)data, Length = (nuint)payload.Length };
            var header = new MessageHeader { Vector = (IntPtr)(&vector), VectorLength = 1 };
            if (fd >= 0)
            {
                *(ulong*)control = 20;
                *(int*)(control + 8) = SolSocket;
                *(int*)(control + 12) = ScmRights;
                *(int*)(control + 16) = fd;
                header.Control = (IntPtr)control;
                header.ControlLength = ControlSize;
            }
            if (sendmsg(channel.Handle, ref header, 0) < 0)
                throw new IOException($"sendmsg falhou (errno {Marshal.GetLastPInvokeError()}).");
        }
    }

    private static unsafe int ReceiveWithFd(Socket channel, byte[] buffer, out int fd)
    {
        fd = -1;
        byte* control = stackalloc byte[64];
        new Span<byte>(control, 64).Clear();
        fixed (byte* data = buffer)
        {
            var vector = new IoVec { Base = (IntPtr)data, Length = (nuint)buffer.Length };
            var header = new MessageHeader
            {
                Vector = (IntPtr)(&vector), VectorLength = 1, Control = (IntPtr)control, ControlLength = 64
            };
            nint received = recvmsg(channel.Handle, ref header, MsgCmsgCloexec);
            if (received < 0) throw new IOException($"recvmsg falhou (errno {Marshal.GetLastPInvokeError()}).");
            if (header.ControlLength >= 20 && *(int*)(control + 8) == SolSocket && *(int*)(control + 12) == ScmRights)
                fd = *(int*)(control + 16);
            return (int)received;
        }
    }
}
