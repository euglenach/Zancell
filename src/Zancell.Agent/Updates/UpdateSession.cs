using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Velopack.Exceptions;
using Zancell.Core;
using Zancell.Windows;

namespace Zancell.Agent;

internal sealed record UpdateOffer(string Version, Dictionary<string, string> Notes,
    Func<Action<int>, CancellationToken, Task<Action>> Download);

internal sealed partial class AgentState
{
    private int _clientPid;
    private bool _openUpdates;
    private TaskCompletionSource? _disconnected;
    private UpdateStatus _update = UpdateStatus.Idle;
    private UpdateOffer? _offer;
    private Func<CancellationToken, Task<UpdateOffer?>>? _check;
    internal event Action? Restarting;
    internal event Action? ReopenUpdates;
    internal bool Preparing { get { lock (_gate) return _update.Phase == UpdatePhase.Preparing; } }

    internal void ConfigureUpdates(Func<CancellationToken, Task<UpdateOffer?>>? check, UpdateStatus initial)
    {
        if (initial.Failure == UpdateFailure.Recovery) store.Protect();
        _check = check;
        _update = initial;
    }

    internal void RequestUpdates()
    {
        lock (_gate)
        {
            if (_client == null)
            {
                _pendingDeviceId = null;
                _openUpdates = true;
            }
            else _client.Send(new(MessageType.OpenUpdates));
        }
    }

    private void Report(UpdateStatus status)
    {
        // Call under _gate together with the corresponding offer change.
        _update = status;
        _client?.Send(new(MessageType.UpdateStateChanged) { Update = status });
    }

    private void HandleUpdateRequest(PipeSession session, Message request, CancellationToken token)
    {
        lock (_gate)
        {
            if (_update.Busy || _update.Failure == UpdateFailure.Recovery) return;
            if (request.Type == MessageType.CheckForUpdates)
            {
                _offer = null;
                if (_check == null) { Report(new(UpdatePhase.Unavailable)); return; }
                Report(new(UpdatePhase.Checking));
                _ = Task.Run(() => CheckAsync(_check, token));
                return;
            }

            if (_offer == null || _offer.Version != request.TargetVersion || _update.Phase != UpdatePhase.Available)
            {
                Report(_update);
                return;
            }
            var offer = _offer;
            _offer = null;
            if (request.Type == MessageType.DeferUpdate) { Report(UpdateStatus.Idle); return; }
            if (store.ReadOnly || request.Revision != _revision)
            {
                Report(new(UpdatePhase.Failed, Failure: UpdateFailure.Storage));
                return;
            }
            Report(new(UpdatePhase.Downloading, offer.Version, 0));
            _ = Task.Run(() => InstallAsync(offer, session, token));
        }
    }

    private async Task CheckAsync(Func<CancellationToken, Task<UpdateOffer?>> check, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            var offer = await check(timeout.Token).WaitAsync(timeout.Token);
            lock (_gate)
            {
                if (_client == null) { _update = UpdateStatus.Idle; return; }
                _offer = offer;
                Report(offer == null ? new(UpdatePhase.Current) :
                    new(UpdatePhase.Available, offer.Version, Notes: offer.Notes));
            }
        }
        catch (Exception e) { Failed(e, UpdateFailure.Connection); }
    }

    private void Failed(Exception e, UpdateFailure step)
    {
        var failure = step == UpdateFailure.Recovery ? step : e switch
        {
            CryptographicException or ChecksumFailedException or InvalidDataException or JsonException or FormatException
                when step != UpdateFailure.Storage => UpdateFailure.Verification,
            UnauthorizedAccessException => UpdateFailure.Storage,
            HttpRequestException => UpdateFailure.Connection,
            _ => step
        };
        lock (_gate)
        {
            if (failure == UpdateFailure.Recovery) store.Protect();
            _disconnected = null;
            Report(new(UpdatePhase.Failed, Failure: failure));
        }
    }

    private async Task InstallAsync(UpdateOffer offer, PipeSession session, CancellationToken token)
    {
        void Progress(int value)
        {
            lock (_gate)
            {
                int percent = Math.Clamp(value, 0, 100) / 5 * 5;
                if (_update.Phase == UpdatePhase.Downloading && _update.Progress != percent)
                    Report(new(UpdatePhase.Downloading, offer.Version, percent));
            }
        }

        var journal = new UpdateJournal(store.FilePath);
        var step = UpdateFailure.Connection;
        bool prepared = false, closing = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var apply = await offer.Download(Progress, timeout.Token);
            token.ThrowIfCancellationRequested();
            step = UpdateFailure.Storage;
            journal.Prepare(store.Current, offer.Version);
            prepared = true;

            step = UpdateFailure.SettingsOpen;
            int pid;
            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_client != session || _clientPid == 0) throw new InvalidOperationException();
                pid = _clientPid;
                _disconnected = disconnected;
                Report(new(UpdatePhase.Preparing, offer.Version));
            }
            using var client = Process.GetProcessById(pid);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(5));
            closing = true;
            session.Send(new(MessageType.Exit));
            await Task.WhenAll(disconnected.Task.WaitAsync(wait.Token), client.WaitForExitAsync(wait.Token));
            if (client.ExitCode != 0) throw new InvalidOperationException();

            step = UpdateFailure.Apply;
            token.ThrowIfCancellationRequested();
            apply(); // The updater waits for this process to exit.
            Restarting?.Invoke();
        }
        catch (Exception e)
        {
            if (prepared)
            {
                try { journal.Cancel(); }
                catch (Exception cleanup) when (cleanup is UnauthorizedAccessException or IOException)
                { step = UpdateFailure.Recovery; }
            }
            Failed(e, step);
            if (closing && !token.IsCancellationRequested) ReopenUpdates?.Invoke();
        }
    }
}
