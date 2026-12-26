using SkiaSharp;
using Zancell.Core;
using Zancell.Core.Localization;

namespace Zancell.Settings.Ui;

internal sealed partial class SettingsView
{
    private void Preferences()
    {
        float x = _sidebar + 34, width = Math.Min(700, _p.Width - x - 34);
        var heading = _page == Tab.General ? nameof(Strings.General) : nameof(Strings.Appearance);
        _p.Text(T[heading], x, 43, width, C.Ink, 22, true);
        _p.Line(x, 82, x + width, 82, C.Edge);
        if (_page == Tab.General) General(x, width);
        else Appearance(x, width);
    }

    private void General(float x, float width)
    {
        // Compress the gaps on small windows, including when the error bar is visible.
        float gap = Math.Clamp((_bottom - 340) / 6, 4, 24);
        var row = R(x, 82 + gap, width, 68);
        const string key = "show-taskbar";
        string title = T[nameof(Strings.ShowTaskbarBattery)];
        bool on = Draft.Placement == Placement.Automatic;
        _p.Box(row, model.CanEdit ? Feedback(key, C.Field) : C.Field, 9);
        _p.Text(title, x + 18, row.MidY - 11, width - 96, C.Ink, 15, true);
        _p.Text(T[on ? nameof(Strings.AutoHint) : nameof(Strings.TrayHint)],
            x + 18, row.MidY + 12, width - 96, C.Muted, 13);
        Toggle(key, row, title, on, () => model.Edit(Draft with
        {
            Placement = on ? Placement.Tray : Placement.Automatic
        }), inset: 18);

        float languageY = row.Bottom + gap + 10;
        _p.Text(T[nameof(Strings.Language)], x, languageY, width, C.Ink, 16, true);
        var languages = LocalizationService.Languages;
        var buttonWidth = (width - 8 * (languages.Count - 1)) / languages.Count;
        float buttonY = languageY + 14 + gap / 2;
        for (int i = 0; i < languages.Count; i++)
        {
            (string value, string label) = languages[i];
            Button("lang-" + i, R(x + i * (buttonWidth + 8), buttonY, buttonWidth, 42), T[label],
                () => model.Edit(Draft with { Language = value }), null, model.CanEdit, model.LanguageChoice == value);
        }
        _p.Text(T[nameof(Strings.RegionalHint)], x, buttonY + 60, width, C.Muted, 13);

        float divider = buttonY + 70 + gap;
        _p.Line(x, divider, x + width, divider, C.Edge);
        float infoY = divider + 10 + gap;
        _p.Text(T[nameof(Strings.Info)], x, infoY, width, C.Ink, 16, true);
        var card = R(x, infoY + 14 + gap / 2, width, 72);
        _p.Box(card, C.Field, 9);
        _p.Text(T[nameof(Strings.AppName)], x + 18, card.MidY - 12, width - 222, C.Ink, 15, true);
        _p.Text(T.Format(nameof(Strings.Version), AppBuild.Version),
            x + 18, card.MidY + 12, width - 222, C.Muted, 13);
        Button("updates", R(x + width - 190, card.MidY - 19, 172, 38), T[nameof(Strings.CheckNow)],
            () => OpenUpdates(), enabled: model.Online, primary: true);
    }

    private void Appearance(float x, float width)
    {
        _p.Text(T[nameof(Strings.Theme)], x, 117, width, C.Ink, 16, true);
        _p.Text(T[nameof(Strings.ThemeHint)], x, 145, width, C.Muted, 13);
        var tile = (width - 24) / 3;
        string[] themes = [nameof(Strings.Auto), nameof(Strings.Light), nameof(Strings.Dark)];
        for (int i = 0; i < 3; i++)
        {
            string key = "theme-" + i;
            var theme = (Theme)i;
            bool chosen = Draft.Theme == theme;
            var rect = R(x + i * (tile + 12), 180, tile, 144);
            var p = Palette.Create(theme == Theme.System ? IsLight : theme == Theme.Light, false);
            _p.Box(rect, Feedback(key, chosen ? C.Selected : C.Field), 10);
            _p.Box(rect, chosen ? C.Accent : C.Edge, 10, chosen ? 1.6f : 1);
            var b = R(rect.Left + 14, rect.Top + 14, rect.Width - 28, 78);
            _p.Box(b, p.Background, 6);
            _p.Box(b.Left + 9, b.Top + 12, b.Width * .22f, 7, p.Accent, 3);
            _p.Box(b.Left + 9, b.Top + 26, b.Width * .17f, 5, p.Muted, 2);
            _p.Box(b.Left + .36f * b.Width, b.Top + 6, b.Width * .61f, 66, p.Surface, 4);
            for (int r = 0; r < 3; r++)
                _p.Box(b.Left + b.Width * .43f, b.Top + 17 + r * 14, b.Width * (r == 0 ? .35f : .44f),
                    r == 0 ? 6 : 4, r == 0 ? p.Ink : p.Muted, 3);
            string label = T[themes[i]];
            _p.Text(label, rect.Left + 6, rect.Bottom - 26, rect.Width - 12, chosen ? C.Accent : C.Ink, 13, true, SKTextAlign.Center);
            if (model.CanEdit) Add(key, rect, chosen ? Pair(label, T[nameof(Strings.Selected)]) : label,
                () => model.Edit(Draft with { Theme = theme }));
        }
    }
}
