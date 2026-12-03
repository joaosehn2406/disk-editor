using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DiskEditor.App.Services;

internal sealed record GuestVolume(string Root, ulong Offset);
internal sealed record GuestEntry(string Name, bool IsDirectory);

internal sealed class GuestFileClient(int port)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _requests = new(1, 1);

    public Task<GuestVolume[]> GetVolumesAsync(CancellationToken token) =>
        RequestAsync<GuestVolume[]>("volumes", null, 0, 0, token);

    public Task<GuestEntry[]> ListAsync(string path, CancellationToken token) =>
        RequestAsync<GuestEntry[]>("list", path, 0, 0, token);

    public Task<long> GetLengthAsync(string path, CancellationToken token) =>
        RequestAsync<long>("length", path, 0, 0, token);

    public Task<byte[]> ReadAsync(string path, long offset, int count, CancellationToken token) =>
        RequestAsync<byte[]>("read", path, offset, count, token);

    private async Task<T> RequestAsync<T>(string command, string? path, long offset, int count,
        CancellationToken cancellationToken)
    {
        await _requests.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(command == "list" ? 30 : 8));
            var token = deadline.Token;
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            await client.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            string id = Guid.NewGuid().ToString("N");
            string request = JsonSerializer.Serialize(new { id, command, path, offset, count }, Json);
            // A quebra inicial descarta qualquer linha parcial de uma conexão anterior.
            await stream.WriteAsync(Encoding.UTF8.GetBytes("\n" + request + "\n"), token).ConfigureAwait(false);
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith('{')) continue;
                using var reply = JsonDocument.Parse(line);
                var body = reply.RootElement;
                if (!body.TryGetProperty("id", out var received) || received.GetString() != id) continue;
                if (body.TryGetProperty("error", out var error))
                    throw new IOException(error.GetString() ?? "O convidado recusou a leitura.");
                return body.GetProperty("data").Deserialize<T>(Json)
                    ?? throw new IOException("O auxiliar da VM retornou uma resposta vazia.");
            }
            throw new IOException("O auxiliar da VM foi desconectado.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("O auxiliar de arquivos da VM não respondeu.");
        }
        catch (Exception ex) when (ex is SocketException or JsonException)
        {
            throw new IOException("Falha na comunicação com o auxiliar de arquivos da VM.", ex);
        }
        finally { _requests.Release(); }
    }
}
