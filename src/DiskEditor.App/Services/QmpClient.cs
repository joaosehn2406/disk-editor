using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DiskEditor.App.Services;

internal sealed class QmpClient : IDisposable
{
    private readonly TcpClient _socket;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private int _requestId;

    private QmpClient(TcpClient socket)
    {
        _socket = socket;
        var stream = socket.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    }

    public static async Task<QmpClient> ConnectAsync(int port, CancellationToken cancellationToken)
    {
        var socket = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
            var client = new QmpClient(socket);
            using var greeting = await client.ReadMessageAsync(cancellationToken).ConfigureAwait(false);
            if (!greeting.RootElement.TryGetProperty("QMP", out _))
                throw new IOException("Saudação QMP inválida.");
            await client.ExecuteAsync("qmp_capabilities", null, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<JsonElement> ExecuteAsync(string command, object? arguments, CancellationToken cancellationToken)
    {
        int requestId = ++_requestId;
        string payload = arguments is null
            ? JsonSerializer.Serialize(new { execute = command, id = requestId })
            : JsonSerializer.Serialize(new { execute = command, arguments, id = requestId });
        await _writer.WriteLineAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
        while (true)
        {
            using var response = await ReadMessageAsync(cancellationToken).ConfigureAwait(false);
            var message = response.RootElement;
            if (message.TryGetProperty("event", out _)) continue;
            if (!message.TryGetProperty("id", out var id) || id.GetInt32() != requestId)
                throw new IOException("Resposta QMP fora de sequência.");
            if (message.TryGetProperty("error", out var error))
                throw new IOException($"QMP {command}: {error.GetProperty("desc").GetString()}");
            return message.GetProperty("return").Clone();
        }
    }

    private async Task<JsonDocument> ReadMessageAsync(CancellationToken cancellationToken)
    {
        string line = await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new EndOfStreamException("O monitor QMP foi desconectado.");
        return JsonDocument.Parse(line);
    }

    public void Dispose()
    {
        _socket.Dispose();
        _reader.Dispose();
    }
}
