using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DiskEditor.App.Services;

internal sealed class QemuVmSession : IAsyncDisposable
{
    public const int LogicalSectorSize = 512;
    public const string DefaultDirectory = @"D:\FileCrispr";
    private readonly Process _process;
    private readonly QmpClient _monitor;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly string _exportName;
    private readonly int _nbdPort;
    private NbdClient? _disk;
    private long? _unverifiedSector;
    private volatile bool _stopping;

    private QemuVmSession(Process process, QmpClient monitor, NbdClient disk, int nbdPort, int filesPort,
        string exportName)
    {
        _process = process;
        _monitor = monitor;
        _disk = disk;
        _nbdPort = nbdPort;
        _exportName = exportName;
        Length = disk.Length;
        GuestFiles = new GuestFileClient(filesPort);
    }

    public long Length { get; }
    public GuestFileClient GuestFiles { get; }
    public int ProcessId => _process.Id;
    public bool IsRunning => !_stopping && !_process.HasExited;
    public bool IsConnected => IsRunning && Volatile.Read(ref _disk) is not null;

    public event Action? Disconnected;

    public static async Task<QemuVmSession> StartAsync(string accelerator, string directory, string qemuDirectory)
    {
        if (accelerator is not ("whpx" or "tcg,thread=multi"))
            throw new ArgumentException("Aceleração inválida.", nameof(accelerator));
        string basePath = Path.Combine(Path.GetFullPath(directory), "win10-base.qcow2");
        string qemu = Path.Combine(qemuDirectory, "qemu-system-x86_64.exe");
        string imageTool = Path.Combine(qemuDirectory, "qemu-img.exe");
        if (!File.Exists(qemu) || !File.Exists(imageTool))
            throw new IOException($"QEMU não encontrado em {qemuDirectory}.");
        if (!File.Exists(basePath))
            throw new IOException($"Imagem base Windows 10 não encontrada em {basePath}.");

        string export = "filecrispr-" + Guid.NewGuid().ToString("N");
        string overlay = Path.Combine(Path.GetDirectoryName(basePath)!, export + ".qcow2");
        await CreateOverlayAsync(imageTool, basePath, overlay).ConfigureAwait(false);

        (int qmpPort, int nbdPort, int filesPort) = GetLoopbackPorts();
        var start = new ProcessStartInfo(qemu)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = qemuDirectory
        };
        string blockNode = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["driver"] = "qcow2", ["node-name"] = "os",
            ["file"] = new { driver = "file", filename = overlay }
        });
        string[] args = ["-M", "pc", "-accel", accelerator, "-smp", "2", "-m", "4096",
            "-name", export, "-nic", "none", "-qmp", $"tcp:127.0.0.1:{qmpPort},server=on,wait=off",
            "-serial", $"tcp:127.0.0.1:{filesPort},server=on,wait=off,nodelay=on",
            "-display", "sdl,show-cursor=on", "-device", "qemu-xhci,id=usb",
            "-device", "usb-tablet,bus=usb.0", "-device", "usb-kbd,bus=usb.0",
            "-blockdev", blockNode, "-device",
            $"ide-hd,drive=os,id=osdisk,bus=ide.0,unit=0,share-rw=on,logical_block_size={LogicalSectorSize}"];
        foreach (string arg in args) start.ArgumentList.Add(arg);

        var messages = new ConcurrentQueue<string>();
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.ErrorDataReceived += (sender, e) =>
        {
            if (e.Data is not { Length: > 0 } line) return;
            messages.Enqueue(line);
            if (messages.Count > 12) messages.TryDequeue(out _);
        };
        QmpClient? monitor = null;
        NbdClient? disk = null;
        bool started = false;
        try
        {
            started = process.Start();
            if (!started) throw new IOException("O processo QEMU não iniciou.");
            process.BeginErrorReadLine();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            monitor = await ConnectMonitorAsync(process, qmpPort, token).ConfigureAwait(false);
            var name = await monitor.ExecuteAsync("query-name", null, token).ConfigureAwait(false);
            if (name.GetProperty("name").GetString() != export)
                throw new IOException("O monitor QMP respondeu por outra sessão.");
            var status = await monitor.ExecuteAsync("query-status", null, token).ConfigureAwait(false);
            if (status.GetProperty("status").GetString() != "running")
                throw new IOException("A VM não está em execução.");

            var devices = await monitor.ExecuteAsync("query-block", null, token).ConfigureAwait(false);
            var boot = devices.EnumerateArray().SingleOrDefault(device =>
                device.TryGetProperty("qdev", out var qdev) &&
                (qdev.GetString() is "osdisk" || qdev.GetString()?.EndsWith("/osdisk", StringComparison.Ordinal) == true));
            if (boot.ValueKind == JsonValueKind.Undefined || !boot.TryGetProperty("inserted", out var inserted) ||
                inserted.GetProperty("node-name").GetString() != "os" || inserted.GetProperty("ro").GetBoolean())
                throw new IOException("O disco de inicialização gravável não está associado ao nó os.");

            await monitor.ExecuteAsync("nbd-server-start", new Dictionary<string, object>
            {
                ["addr"] = new { type = "inet", data = new { host = "127.0.0.1", port = nbdPort.ToString(System.Globalization.CultureInfo.InvariantCulture) } },
                ["max-connections"] = 1
            }, token).ConfigureAwait(false);
            await monitor.ExecuteAsync("block-export-add", new Dictionary<string, object>
            {
                ["type"] = "nbd", ["id"] = export, ["node-name"] = "os", ["name"] = export, ["writable"] = true
            }, token).ConfigureAwait(false);
            var exports = await monitor.ExecuteAsync("query-block-exports", null, token).ConfigureAwait(false);
            if (!exports.EnumerateArray().Any(entry => entry.GetProperty("id").GetString() == export &&
                entry.GetProperty("node-name").GetString() == "os"))
                throw new IOException("QMP não confirmou a exportação do disco ativo.");

            disk = await NbdClient.ConnectAsync(nbdPort, export, token).ConfigureAwait(false);
            if (disk.Length % LogicalSectorSize != 0 || LogicalSectorSize % disk.MinimumBlockSize != 0 ||
                disk.MaximumBlockSize < LogicalSectorSize)
                throw new IOException("O alinhamento NBD não permite gravar um setor lógico por vez.");
            var session = new QemuVmSession(process, monitor, disk, nbdPort, filesPort, export);
            process.Exited += (_, _) => session.Invalidate();
            if (process.HasExited) throw new IOException("QEMU saiu ao abrir o disco virtual.");
            return session;
        }
        catch (Exception ex)
        {
            disk?.Dispose();
            monitor?.Dispose();
            if (started && !process.HasExited) process.Kill();
            process.Dispose();
            string details = string.Join(Environment.NewLine, messages);
            string error = ex is OperationCanceledException ? "Tempo limite ao preparar QMP/NBD." : ex.Message;
            throw new IOException($"Falha ao iniciar a VM ({accelerator}): {error}\n{details}", ex);
        }
    }

    private static async Task CreateOverlayAsync(string imageTool, string basePath, string overlay)
    {
        var start = new ProcessStartInfo(imageTool)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (string arg in new[] { "create", "-f", "qcow2", "-F", "qcow2", "-b", basePath, overlay })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar qemu-img.");
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException($"qemu-img create: {await error.ConfigureAwait(false)}");
    }

    private static (int, int, int) GetLoopbackPorts()
    {
        var first = new TcpListener(IPAddress.Loopback, 0);
        var second = new TcpListener(IPAddress.Loopback, 0);
        var third = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            first.Start();
            second.Start();
            third.Start();
            return (((IPEndPoint)first.LocalEndpoint).Port, ((IPEndPoint)second.LocalEndpoint).Port,
                ((IPEndPoint)third.LocalEndpoint).Port);
        }
        finally
        {
            first.Stop();
            second.Stop();
            third.Stop();
        }
    }

    private static async Task<QmpClient> ConnectMonitorAsync(Process process, int port, CancellationToken token)
    {
        while (!process.HasExited)
        {
            try { return await QmpClient.ConnectAsync(port, token).ConfigureAwait(false); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
        throw new IOException($"QEMU encerrou com código {process.ExitCode}.");
    }

    public async Task<byte[]> ReadAsync(long offset, int count, CancellationToken cancellationToken = default)
    {
        if (offset < 0 || offset >= Length || count < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        count = (int)Math.Min(count, Length - offset);
        if (count == 0) return [];
        long start = offset / LogicalSectorSize * LogicalSectorSize;
        int skip = (int)(offset - start);
        int size = checked((skip + count + LogicalSectorSize - 1) / LogicalSectorSize * LogicalSectorSize);
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var disk = GetDisk();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var buffer = new byte[size];
            int maxRead = (int)Math.Min(disk.MaximumBlockSize, (uint)int.MaxValue);
            maxRead -= maxRead % LogicalSectorSize;
            for (int read = 0; read < size;)
            {
                int chunk = Math.Min(maxRead, size - read);
                await disk.ReadAsync(start + read, buffer.AsMemory(read, chunk), timeout.Token).ConfigureAwait(false);
                read += chunk;
            }
            return buffer.AsSpan(skip, count).ToArray();
        }
        catch (Exception ex) when (IsTransportError(ex))
        {
            Invalidate();
            throw new IOException("Falha na leitura do disco virtual: " + ex.Message, ex);
        }
        finally { _operations.Release(); }
    }

    public async Task<byte[]> ChangeByteAsync(long offset, byte[] preview, byte value)
    {
        if (offset < 0 || offset >= Length || preview.Length != LogicalSectorSize)
            throw new ArgumentOutOfRangeException(nameof(offset));
        long start = offset / LogicalSectorSize * LogicalSectorSize;
        await _operations.WaitAsync().ConfigureAwait(false);
        bool sent = false;
        try
        {
            var disk = GetDisk();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token = timeout.Token;
            var sector = new byte[LogicalSectorSize];
            await disk.ReadAsync(start, sector, token).ConfigureAwait(false);
            if (!sector.AsSpan().SequenceEqual(preview))
                throw new InvalidOperationException("O setor mudou desde a prévia. Reabra a edição para revisar os bytes.");
            int index = (int)(offset - start);
            if (sector[index] == value) return sector;
            var status = await _monitor.ExecuteAsync("query-status", null, token).ConfigureAwait(false);
            if (status.GetProperty("status").GetString() != "running")
                throw new InvalidOperationException("A VM deve estar em execução para gravar o setor.");
            sector[index] = value;
            sent = true;
            _unverifiedSector = start;
            await disk.WriteAsync(start, sector, token).ConfigureAwait(false);
            await disk.FlushAsync(token).ConfigureAwait(false);
            var verified = new byte[LogicalSectorSize];
            await disk.ReadAsync(start, verified, token).ConfigureAwait(false);
            _unverifiedSector = null;
            if (!verified.AsSpan().SequenceEqual(sector))
                throw new InvalidOperationException("A releitura divergiu do setor gravado. Revise o conteúdo antes de editar novamente.");
            return verified;
        }
        catch (Exception ex) when (IsTransportError(ex))
        {
            Invalidate();
            string summary = sent ? "Resultado indeterminado. Confira o setor antes de tentar outra gravação."
                : "A pré-leitura do setor falhou.";
            throw new IOException($"{summary} {ex.Message}", ex);
        }
        finally { _operations.Release(); }
    }

    private static bool IsTransportError(Exception ex) =>
        ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException;

    private NbdClient GetDisk() => Volatile.Read(ref _disk) ?? throw new IOException("Disco virtual desconectado.");

    public async Task<(long Offset, byte[] Data)?> ReconnectAsync()
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsConnected) return null;
            if (!IsRunning) throw new IOException("A VM foi encerrada.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var disk = await NbdClient.ConnectAsync(_nbdPort, _exportName, timeout.Token).ConfigureAwait(false);
            try
            {
                if (!IsRunning || disk.Length != Length || LogicalSectorSize % disk.MinimumBlockSize != 0 ||
                    disk.MaximumBlockSize < LogicalSectorSize)
                    throw new IOException("A geometria da sessão mudou ou a VM foi encerrada.");
                (long, byte[])? verified = null;
                if (_unverifiedSector is long offset)
                {
                    var bytes = new byte[LogicalSectorSize];
                    await disk.ReadAsync(offset, bytes, timeout.Token).ConfigureAwait(false);
                    verified = (offset, bytes);
                    _unverifiedSector = null;
                }
                Volatile.Write(ref _disk, disk);
                if (!IsRunning)
                {
                    Invalidate();
                    throw new IOException("A VM foi encerrada.");
                }
                return verified;
            }
            catch
            {
                disk.Dispose();
                throw;
            }
        }
        finally { _operations.Release(); }
    }

    private void Invalidate()
    {
        if (Interlocked.Exchange(ref _disk, null) is not { } disk) return;
        disk.Dispose();
        if (!_stopping) Disconnected?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        if (_stopping)
        {
            _operations.Release();
            return;
        }
        _stopping = true;
        try
        {
            Invalidate();
            if (_process.HasExited) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _monitor.ExecuteAsync("block-export-del", new { id = _exportName }, timeout.Token).ConfigureAwait(false);
                await _monitor.ExecuteAsync("nbd-server-stop", null, timeout.Token).ConfigureAwait(false);
            }
            finally
            {
                using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (!_process.HasExited)
                    await _monitor.ExecuteAsync("system_powerdown", null, shutdownTimeout.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            _monitor.Dispose();
            _process.Dispose();
            _operations.Release();
        }
    }
}
