using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;

namespace Zancell.Settings;

// UI-thread state. At most one change is awaiting disk confirmation. New edits coalesce in Draft.
internal sealed class SettingsModel
{
    public LocalizationService Text { get; } = new();
    public AppSettings Draft { get; private set; } = new();
    public Device[] Devices { get; private set; } = [];
    public string LanguageChoice { get; private set; } = "system";
    public bool Online { get; private set; }
    public bool ConnectedBefore { get; private set; }
    public bool CanEdit => Online && !ReadOnly && !Update.Applying && Update.Failure != UpdateFailure.Recovery;
    public bool InTray { get; private set; }
    public bool ReadOnly { get; private set; }
    public bool Demo { get; private set; }
    public Problem Error { get; private set; }
    public bool Waiting => _flight != null;
    public bool CanRetry => CanEdit && _failed != null;
    public bool ShouldClose { get; private set; }
    public string? SelectedId { get; set; }
    public Action? Changed { get; set; }
    public Action<string>? DeviceRequested { get; set; }
    public Action? UpdatesRequested { get; set; }
    public UpdateStatus Update { get; private set; } = UpdateStatus.Idle;
    public Action? ExitRequested { get; set; }
    public Action<Message>? Send { get; set; }
    private AppSettings? _flight, _failed;
    private int _request;
    private long _revision;
    public long Revision => _revision;

    public void Receive(Message message)
    {
        if (message.ProtocolVersion != Message.Version || message.Error == Problem.Incompatible)
        {
            Online = false;
            Error = Problem.Incompatible;
            Changed?.Invoke();
            return;
        }
        if (message.Type == MessageType.Exit) { ExitRequested?.Invoke(); return; }
        if (message.Type == MessageType.OpenUpdates)
        {
            if (Update.Phase == UpdatePhase.Installed) Update = UpdateStatus.Idle;
            UpdatesRequested?.Invoke();
            return;
        }
        if (message.Type == MessageType.UpdateStateChanged && message.Update != null)
        {
            Update = message.Update;
            Changed?.Invoke();
            return;
        }
        if (message.Type == MessageType.OpenDevice)
        {
            RequestDevice(message.DeviceId);
            return;
        }
        if (message.Type == MessageType.DevicesChanged)
        {
            bool changed = InTray != message.InTray ||
                (message.Devices != null && !Indicator.SameReadings(Devices, message.Devices));
            if (message.Devices != null) Devices = message.Devices;
            InTray = message.InTray;
            if (changed) Changed?.Invoke();
            return;
        }
        if (message.Type != MessageType.Snapshot && message.RequestId != _request) return;
        if (message.Settings is not { } saved || !saved.IsValid()) return;

        // Acknowledging a preview that already matches disk need not rebuild the entire view.
        bool sameView = Online && !ShouldClose && message.Error == Problem.None && Error == Problem.None &&
            (message.Type != MessageType.Snapshot || Update == (message.Update ?? UpdateStatus.Idle)) &&
            !(Waiting && Update.Phase == UpdatePhase.Available) &&
            message.ReadOnly == ReadOnly && message.Demo == Demo && InTray == message.InTray &&
            LanguageChoice == saved.Language && Text.Language == message.Language && Draft.SameValues(saved) &&
            (message.Devices == null || Indicator.SameReadings(Devices, message.Devices));
        bool queued = _flight != null && !ReferenceEquals(Draft, _flight);
        bool snapshot = message.Type == MessageType.Snapshot;
        Online = ConnectedBefore = true;
        ReadOnly = message.ReadOnly;
        Demo = message.Demo;
        InTray = message.InTray;
        if (message.Devices != null) Devices = message.Devices;
        _revision = message.Revision;
        _flight = null;
        Error = ReadOnly ? Problem.ReadOnly : message.Error;
        LanguageChoice = saved.Language;
        Text.Apply(message.Language ?? saved.Language);
        if (snapshot || Error != Problem.None || !queued)
        {
            _failed = Error is Problem.Invalid or Problem.SaveFailed ? Draft : null;
            Draft = saved;
        }
        else Submit();
        if (Error != Problem.None) ShouldClose = false;
        if (snapshot)
        {
            Update = message.Update ?? UpdateStatus.Idle;
            if (message.ShowUpdates) UpdatesRequested?.Invoke();
            else RequestDevice(message.DeviceId);
        }
        if (!sameView) Changed?.Invoke();
    }

    public void CheckForUpdates()
    {
        if (!Online || Update.Busy || Update.Failure == UpdateFailure.Recovery) return;
        Update = new(UpdatePhase.Checking);
        Send?.Invoke(new(MessageType.CheckForUpdates));
        Changed?.Invoke();
    }

    public void ChooseUpdate(bool install)
    {
        if (!Online || Update is not { Phase: UpdatePhase.Available, Version: { } version }) return;
        if (install && (!CanEdit || Waiting || Error != Problem.None)) return;
        Update = install ? new(UpdatePhase.Downloading, version, 0) : UpdateStatus.Idle;
        Send?.Invoke(new(install ? MessageType.ApplyUpdate : MessageType.DeferUpdate)
            { TargetVersion = version, Revision = _revision });
        Changed?.Invoke();
    }

    private void RequestDevice(string? id)
    {
        if (id != null && Array.Exists(Devices, d => d.Id == id)) DeviceRequested?.Invoke(id);
    }

    public void Disconnected()
    {
        Online = false;
        _flight = null;
        ShouldClose = false;
        Changed?.Invoke();
    }

    public void Edit(AppSettings next)
    {
        if (!CanEdit || (Error == Problem.None && Draft.SameValues(next))) return;
        // Apply the selected language and translated copy together, only after saving.
        bool onlyLanguage = next.Language != Draft.Language && (next with { Language = Draft.Language }).SameValues(Draft);
        Draft = next;
        _failed = null;
        Error = Problem.None;
        if (_flight == null) Submit();
        if (!onlyLanguage) Changed?.Invoke();
    }

    private void Submit()
    {
        _flight = Draft;
        Send?.Invoke(new(MessageType.UpdateSettings)
        {
            RequestId = ++_request, Revision = _revision, Settings = _flight
        });
    }

    public void Retry()
    {
        if (_failed != null) Edit(_failed);
    }

    public void Discard()
    {
        _failed = null;
        Error = Problem.None;
        Changed?.Invoke();
    }

    public void WaitBeforeClosing() => ShouldClose = true;

    public string Notice => Text[Error switch
    {
        Problem.Conflict => nameof(Strings.Conflict),
        Problem.Invalid => nameof(Strings.Invalid),
        Problem.SaveFailed => nameof(Strings.SaveFailed),
        Problem.ReadOnly => nameof(Strings.ReadOnly),
        Problem.Incompatible => nameof(Strings.Incompatible),
        _ when ConnectedBefore => nameof(Strings.Reconnecting),
        _ => nameof(Strings.Connecting)
    }];
}
