using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using Zancell.Core;

namespace Zancell.Windows;

public sealed class PipeSession(PipeStream pipe)
{
    private readonly Channel<Message> _outbound = Channel.CreateBounded<Message>(
        new BoundedChannelOptions(32) { SingleReader = true });

    public void Send(Message message)
    {
        if (!_outbound.Writer.TryWrite(message)) pipe.Dispose();
    }

    public async Task RunAsync(Action<Message> receive, CancellationToken shutdown)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        var write = WriteAsync(lifetime.Token);
        try
        {
            while (!lifetime.IsCancellationRequested)
                receive(await Protocol.ReadAsync(pipe, lifetime.Token));
        }
        finally
        {
            _outbound.Writer.TryComplete();
            await lifetime.CancelAsync();
            await write;
        }
    }

    private async Task WriteAsync(CancellationToken token)
    {
        try
        {
            await foreach (var message in _outbound.Reader.ReadAllAsync(token))
                await Protocol.WriteAsync(pipe, message, token);
        }
        finally { pipe.Dispose(); }
    }

    public static bool Disconnected(Exception e) => e is IOException or ObjectDisposedException
        or UnauthorizedAccessException or OperationCanceledException or InvalidDataException or JsonException or TimeoutException;
}
