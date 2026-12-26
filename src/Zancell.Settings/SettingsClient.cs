using Zancell.Core;
using Zancell.Windows;

namespace Zancell.Settings;

internal sealed class SettingsClient(SettingsModel model, Window window, string pipeName)
{
    public async Task RunAsync(CancellationToken token)
    {
        int delay = 100;
        while (!token.IsCancellationRequested)
        {
            using var pipe = LocalPipe.Client(pipeName);
            try
            {
                await pipe.ConnectAsync(1200, token);
                if (!LocalPipe.IsLocalServer(pipe)) throw new UnauthorizedAccessException();
                await Protocol.WriteAsync(pipe, new(MessageType.GetSnapshot), token);
                var session = new PipeSession(pipe);
                window.Post(() => model.Send = session.Send);
                delay = 100;
                await session.RunAsync(msg => window.Post(() => model.Receive(msg)), token);
            }
            catch (Exception e) when (PipeSession.Disconnected(e)) { }
            if (token.IsCancellationRequested) return;
            window.Post(() =>
            {
                model.Send = null;
                model.Disconnected();
            });
            await Task.Delay(delay, token);
            delay = Math.Min(delay * 2, 3000);
        }
    }
}
