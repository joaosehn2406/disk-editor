using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiskEditor.App.Services;

internal sealed class NbdClient : IDisposable
{
    private const ulong HandshakeMagic = 0x4E42444D41474943;
    private const ulong OptionMagic = 0x49484156454F5054;
    private const ulong OptionReplyMagic = 0x0003E889045565A9;
    private const uint RequestMagic = 0x25609513;
    private const uint ReplyMagic = 0x67446698;
    private const uint OptGo = 7;
    private const ushort InfoExport = 0;
    private const ushort InfoBlockSize = 3;
    private const ushort CmdRead = 0;
    private const ushort CmdWrite = 1;
    private const ushort CmdFlush = 3;
    private readonly TcpClient _socket;
    private readonly NetworkStream _stream;
    private ulong _cookie;

    private NbdClient(TcpClient socket)
    {
        _socket = socket;
        _stream = socket.GetStream();
    }

    public long Length { get; private set; }
    public uint MinimumBlockSize { get; private set; }
    public uint MaximumBlockSize { get; private set; }

    public static async Task<NbdClient> ConnectAsync(int port, string name, CancellationToken cancellationToken)
    {
        var socket = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
            var client = new NbdClient(socket);
            await client.NegotiateAsync(name, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task NegotiateAsync(string name, CancellationToken cancellationToken)
    {
        var greeting = new byte[18];
        await _stream.ReadExactlyAsync(greeting, cancellationToken).ConfigureAwait(false);
        ushort serverFlags = BinaryPrimitives.ReadUInt16BigEndian(greeting.AsSpan(16));
        if (BinaryPrimitives.ReadUInt64BigEndian(greeting) != HandshakeMagic ||
            BinaryPrimitives.ReadUInt64BigEndian(greeting.AsSpan(8)) != OptionMagic || (serverFlags & 1) == 0)
            throw new IOException("O servidor NBD não ofereceu negociação fixed newstyle.");

        var exportName = Encoding.UTF8.GetBytes(name);
        var option = new byte[28 + exportName.Length];
        BinaryPrimitives.WriteUInt32BigEndian(option, (uint)(serverFlags & 3));
        BinaryPrimitives.WriteUInt64BigEndian(option.AsSpan(4), OptionMagic);
        BinaryPrimitives.WriteUInt32BigEndian(option.AsSpan(12), OptGo);
        BinaryPrimitives.WriteUInt32BigEndian(option.AsSpan(16), (uint)(option.Length - 20));
        BinaryPrimitives.WriteUInt32BigEndian(option.AsSpan(20), (uint)exportName.Length);
        exportName.CopyTo(option.AsSpan(24));
        BinaryPrimitives.WriteUInt16BigEndian(option.AsSpan(24 + exportName.Length), 1);
        BinaryPrimitives.WriteUInt16BigEndian(option.AsSpan(26 + exportName.Length), InfoBlockSize);
        await _stream.WriteAsync(option, cancellationToken).ConfigureAwait(false);

        ushort transmissionFlags = 0;
        var reply = new byte[20];
        while (true)
        {
            await _stream.ReadExactlyAsync(reply, cancellationToken).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt64BigEndian(reply) != OptionReplyMagic ||
                BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(8)) != OptGo)
                throw new IOException("Resposta inválida na negociação NBD.");

            uint type = BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(12));
            uint length = BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(16));
            if (length > 4096)
                throw new IOException("Resposta de negociação NBD excede o limite esperado.");
            var payload = new byte[length];
            await _stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            if (type == 1 && length == 0) break; // NBD_REP_ACK
            if (type != 3 || length < 2) // NBD_REP_INFO
                throw new IOException($"NBD_OPT_GO falhou (0x{type:X8}): {Encoding.UTF8.GetString(payload)}");

            switch (BinaryPrimitives.ReadUInt16BigEndian(payload))
            {
                case InfoExport when length == 12:
                    Length = BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(2));
                    transmissionFlags = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(10));
                    break;
                case InfoBlockSize when length == 14:
                    MinimumBlockSize = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(2));
                    MaximumBlockSize = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(10));
                    break;
            }
        }

        const ushort hasFlags = 1, readOnly = 2, sendFlush = 4;
        if (Length <= 0 || MinimumBlockSize == 0 || MaximumBlockSize < MinimumBlockSize ||
            (transmissionFlags & (hasFlags | readOnly | sendFlush)) != (hasFlags | sendFlush))
            throw new IOException("A exportação NBD não oferece geometria, escrita e flush compatíveis.");
    }

    public async Task ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ValidateRange(offset, buffer.Length);
        await SendAsync(CmdRead, offset, buffer.Length, ReadOnlyMemory<byte>.Empty, cancellationToken)
            .ConfigureAwait(false);
        await _stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public Task WriteAsync(long offset, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        ValidateRange(offset, buffer.Length);
        return SendAsync(CmdWrite, offset, buffer.Length, buffer, cancellationToken);
    }

    public Task FlushAsync(CancellationToken cancellationToken) =>
        SendAsync(CmdFlush, 0, 0, ReadOnlyMemory<byte>.Empty, cancellationToken);

    private void ValidateRange(long offset, int length)
    {
        if (offset < 0 || length <= 0 || length > MaximumBlockSize || offset > Length - length ||
            offset % MinimumBlockSize != 0 || length % MinimumBlockSize != 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Intervalo NBD inválido ou desalinhado.");
    }

    private async Task SendAsync(ushort command, long offset, int length, ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        ulong cookie = ++_cookie;
        var header = new byte[28];
        BinaryPrimitives.WriteUInt32BigEndian(header, RequestMagic);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), command);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(8), cookie);
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(16), offset);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), (uint)length);
        await _stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        if (!payload.IsEmpty)
            await _stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);

        var reply = new byte[16];
        await _stream.ReadExactlyAsync(reply, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt32BigEndian(reply) != ReplyMagic ||
            BinaryPrimitives.ReadUInt64BigEndian(reply.AsSpan(8)) != cookie)
            throw new IOException("Resposta NBD fora de sequência.");
        uint error = BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4));
        if (error != 0)
            throw new IOException($"Operação NBD {command} falhou (erro {error}).");
    }

    public void Dispose() => _socket.Dispose();
}
