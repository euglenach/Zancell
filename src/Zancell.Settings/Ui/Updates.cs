using System.Globalization;
using Zancell.Core;
using Zancell.Core.Localization;

namespace Zancell.Settings.Ui;

internal sealed partial class SettingsView
{
    internal string? UpdateDescription { get; private set; }
    private (string Body, float Width, uint Dpi, List<string> Lines)? _paragraph;

    public void OpenUpdates(bool showResult = false)
    {
        _page = Tab.Updates;
        _scroll = 0;
        if (model.Update.Phase != UpdatePhase.Available &&
            !(showResult && model.Update.Phase is UpdatePhase.Installed or UpdatePhase.Failed))
            model.CheckForUpdates();
        RequestFrame?.Invoke();
    }

    private void BackToGeneral()
    {
        _page = Tab.General;
        _scroll = 0;
        RequestFrame?.Invoke();
    }

    private void Updates()
    {
        var update = model.Update;
        float x = _sidebar + 34, width = Math.Min(700, _p.Width - x - 34), right = x + width;
        float footer = _bottom - 66;
        bool available = update.Phase == UpdatePhase.Available;
        bool failure = update.Phase == UpdatePhase.Failed;
        string title = update.Phase switch
        {
            UpdatePhase.Checking => T[nameof(Strings.UpdateChecking)],
            UpdatePhase.Current => T[nameof(Strings.UpdateCurrent)],
            UpdatePhase.Available => T.Format(nameof(Strings.UpdateAvailable), update.Version),
            UpdatePhase.Downloading => T.Format(nameof(Strings.UpdateDownload), update.Version, update.Progress / 100d),
            UpdatePhase.Preparing => T[nameof(Strings.UpdatePreparing)],
            UpdatePhase.Failed => T[nameof(Strings.UpdateFailed)],
            UpdatePhase.Installed => T.Format(nameof(Strings.UpdateInstalled), update.Version),
            _ => T[nameof(Strings.UpdateUnavailable)]
        };
        string body = available ? update.ReleaseNotes(T.Language) : T[update.Failure switch
        {
            UpdateFailure.Connection => nameof(Strings.UpdateConnection),
            UpdateFailure.Verification => nameof(Strings.UpdateVerification),
            UpdateFailure.Storage => nameof(Strings.UpdateStorage),
            UpdateFailure.SettingsOpen => nameof(Strings.UpdateSettingsOpen),
            UpdateFailure.Apply => nameof(Strings.UpdateApply),
            UpdateFailure.Recovery => nameof(Strings.UpdateRecovery),
            _ when update.Phase is UpdatePhase.Unavailable or UpdatePhase.Idle => nameof(Strings.NotPackaged),
            _ when update.Applying => nameof(Strings.UpdateRestartHint),
            _ => nameof(Strings.UpdateOnlyManual)
        }];
        UpdateDescription = Pair(available ? Pair(title, T[nameof(Strings.UpdateRestartHint)]) : title, body);

        _p.Text(T[nameof(Strings.UpdateTitle)], x, 43, width - 146, C.Ink, 22, true);
        _p.Text(T.Format(nameof(Strings.Version), AppBuild.Version), right - 146, 45, 146, C.Muted, 13,
            align: SkiaSharp.SKTextAlign.Right);
        _p.Line(x, 82, right, 82, C.Edge);
        _p.Box(x, 104, width, 66, C.Field, 10);
        var ink = failure ? C.Warning : update.Phase is UpdatePhase.Current or UpdatePhase.Installed ? C.Positive : C.Accent;
        _p.Dot(x + 32, 137, 18, C.Surface);
        _p.Icon(failure ? Glyph.Warning : update.Busy ? Glyph.More :
            update.Phase is UpdatePhase.Current or UpdatePhase.Installed ? Glyph.Check : Glyph.Download, x + 32, 137, 19, ink);
        _p.Text(title, x + 64, available ? 126 : 137, width - 78, C.Ink, 15, true);
        if (available) _p.Text(T[nameof(Strings.UpdateRestartHint)], x + 64, 149, width - 78, C.Muted, 13);
        if (update.Progress is int progress)
        {
            _p.Box(x + 12, 165, width - 24, 3, C.Edge, 1.5f);
            _p.Box(x + 12, 165, (width - 24) * progress / 100f, 3, C.Accent, 1.5f);
        }

        if (available) _p.Text(T[nameof(Strings.UpdateChanges)], x, 202, width, C.Ink, 15, true);
        float top = available ? 222 : 191, height = Math.Max(0, footer - top - 4);
        // Reuse only the current paragraph while scrolling or hovering over actions.
        if (_paragraph is not { } paragraph || paragraph.Body != body || paragraph.Width != width || paragraph.Dpi != _dpi)
            _paragraph = paragraph = (body, width, _dpi, Wrap(body, width - 18));
        var lines = paragraph.Lines;
        _scrollMax = Math.Max(0, (int)Math.Ceiling(lines.Count * 23 - height));
        _scroll = Math.Clamp(_scroll, 0, _scrollMax);
        _p.Clip(R(x, top, width, height));
        for (int i = _scroll / 23; i < lines.Count && i * 23 - _scroll < height; i++)
            _p.Text(lines[i], x, top + 11 + i * 23 - _scroll, width - 18, available ? C.Ink : C.Muted);
        _p.Restore();
        Scrollbar(right - 4, top, height, _scroll, _scrollMax);

        _p.Line(x, footer, right, footer, C.Edge);
        bool retry = failure && update.Failure != UpdateFailure.Recovery;
        float y = footer + 14;
        if (available)
        {
            Button("update-later", R(right - 258, y, 104, 38), T[nameof(Strings.UpdateLater)],
                () => { model.ChooseUpdate(false); BackToGeneral(); });
            Button("update-install", R(right - 144, y, 144, 38), T[nameof(Strings.UpdateInstall)],
                () => model.ChooseUpdate(true), enabled: model.CanEdit && !model.Waiting && model.Error == Problem.None, primary: true);
        }
        else
        {
            Button("update-back", R(right - (retry ? 226 : 108), y, 108, 38), T[nameof(Strings.Back)], BackToGeneral);
            if (retry) Button("update-retry", R(right - 108, y, 108, 38), T[nameof(Strings.Retry)],
                model.CheckForUpdates, enabled: model.Online, primary: true);
        }
    }

    // Wrap plain release text without splitting combining marks or emoji.
    private List<string> Wrap(string body, float width)
    {
        var lines = new List<string>();
        foreach (string line in body.ReplaceLineEndings("\n").Split('\n'))
        {
            int start = 0;
            var offsets = StringInfo.ParseCombiningCharacters(line);
            while (start < offsets.Length && _p.Measure(line[offsets[start]..]) > width)
            {
                int lo = start + 1, hi = offsets.Length;
                while (lo + 1 < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (_p.Measure(line[offsets[start]..offsets[mid]]) <= width) lo = mid;
                    else hi = mid;
                }
                if (lo >= offsets.Length) break;
                int cut = lo;
                for (int j = lo; j > start + (lo - start) / 2; j--)
                    if (line[offsets[j]] == ' ') { cut = j; break; }
                lines.Add(line[offsets[start]..offsets[cut]]);
                start = cut;
                while (start < offsets.Length && line[offsets[start]] == ' ') start++;
            }
            if (start < offsets.Length || line.Length == 0) lines.Add(line.Length == 0 ? "" : line[offsets[start]..]);
        }
        return lines;
    }
}
