using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;

namespace Zancell.Agent;

internal sealed partial class AgentState(SettingsStore store, bool demo)
{
    private readonly object _gate = new();
    private readonly LocalizationService _language = new();
    private PipeSession? _client;
    private string? _pendingDeviceId;
    private Device[] _devices = [];
    private bool _inTray = true;
    private AppSettings _settings = store.Current;
    private long _revision;
    public event Action? Changed;

    public (AppSettings Settings, Device[] Devices, long Revision) Read()
    {
        lock (_gate) return (_settings, _devices, _revision);
    }

    public void ReportPlacement(bool inTray)
    {
        lock (_gate)
        {
            if (inTray == _inTray) return;
            _inTray = inTray;
            _client?.Send(Snapshot(MessageType.DevicesChanged));
        }
    }

    public void Update(Device[] devices)
    {
        lock (_gate)
        {
            bool changed = !Indicator.SameReadings(_devices, devices);
            _devices = devices;
            if (!changed) return;
            _client?.Send(Snapshot(MessageType.DevicesChanged));
        }
        Changed?.Invoke();
    }

    public void RequestDevice(string? deviceId)
    {
        lock (_gate)
        {
            // Multiple clicks during startup only need the final destination.
            if (_client == null)
            {
                _pendingDeviceId = deviceId;
                _openUpdates = false;
            }
            else if (deviceId != null) _client.Send(new(MessageType.OpenDevice) { DeviceId = deviceId });
        }
    }

    public bool RequestClose()
    {
        lock (_gate)
        {
            _client?.Send(new(MessageType.Exit));
            return _client is not null;
        }
    }

    private Message Snapshot(MessageType type, int request = 0, Problem error = Problem.None) =>
        new(type)
        {
            RequestId = request, Revision = _revision,
            Settings = type == MessageType.DevicesChanged ? null : _settings,
            Devices = type is MessageType.DevicesChanged or MessageType.Snapshot ? _devices : null,
            DeviceId = type == MessageType.Snapshot ? _pendingDeviceId : null,
            ShowUpdates = type == MessageType.Snapshot && _openUpdates,
            Update = type == MessageType.Snapshot && _update.Phase != UpdatePhase.Idle ? _update : null,
            Error = error, Language = _language.Resolve(_settings.Language),
            InTray = _inTray, ReadOnly = store.ReadOnly, Demo = demo
        };

    public async Task ListenAsync(string name, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = LocalPipe.Server(name);
                await pipe.WaitForConnectionAsync(token);
                if (!LocalPipe.IsLocalClient(pipe)) continue;
                using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                helloTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                Message hello = await Protocol.ReadAsync(pipe, helloTimeout.Token);
                if (hello.ProtocolVersion != Message.Version || hello.Type != MessageType.GetSnapshot ||
                    hello.AppVersion != AppBuild.Version)
                {
                    await Protocol.WriteAsync(pipe, new(MessageType.Error) { Error = Problem.Incompatible }, token);
                    continue;
                }
                var session = new PipeSession(pipe);
                lock (_gate)
                {
                    if (_update.Phase == UpdatePhase.Preparing) continue;
                    _client = session;
                    _clientPid = LocalPipe.ClientProcess(pipe);
                    session.Send(Snapshot(MessageType.Snapshot));
                    if (_openUpdates && _update.Phase == UpdatePhase.Installed) _update = UpdateStatus.Idle;
                    _pendingDeviceId = null;
                    _openUpdates = false;
                }
                try { await session.RunAsync(m => HandleRequest(session, m, token), token); }
                finally
                {
                    lock (_gate)
                    {
                        _client = null;
                        _clientPid = 0;
                        if (_update.Phase == UpdatePhase.Available)
                        {
                            _offer = null;
                            _update = UpdateStatus.Idle;
                        }
                        _disconnected?.TrySetResult();
                    }
                }
            }
            catch (Exception e) when (PipeSession.Disconnected(e))
            {
                if (!token.IsCancellationRequested) await Task.Delay(80, token);
            }
        }
    }

    private void HandleRequest(PipeSession session, Message request, CancellationToken token)
    {
        if (request.ProtocolVersion != Message.Version) throw new InvalidDataException();
        if (request.Type == MessageType.GetSnapshot)
        {
            lock (_gate) session.Send(Snapshot(MessageType.Snapshot));
            return;
        }
        if (request.Type is MessageType.CheckForUpdates or MessageType.ApplyUpdate or MessageType.DeferUpdate)
        {
            HandleUpdateRequest(session, request, token);
            return;
        }
        if (request.Type != MessageType.UpdateSettings || request.RequestId <= 0)
            throw new InvalidDataException();

        lock (_gate)
        {
            if (_update.Applying)
            {
                session.Send(Snapshot(MessageType.Error, request.RequestId, Problem.Conflict));
                return;
            }
        }

        // Exactly one pipe reader commits changes. File I/O is outside the UI/state lock.
        Problem error = store.Commit(request.Settings, request.Revision);
        lock (_gate)
        {
            _settings = store.Current;
            _revision = store.Revision;
            session.Send(Snapshot(error == Problem.None ? MessageType.SettingsChanged : MessageType.Error,
                request.RequestId, error));
        }
        if (error == Problem.None) Changed?.Invoke();
    }
}
