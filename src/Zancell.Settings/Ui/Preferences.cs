using System.Reflection;
using SkiaSharp;
using Zancell.Core;
using Zancell.Core.Localization;

namespace Zancell.Settings.Ui;

internal sealed partial class SettingsView
{
    private void Preferences()
    {
        float x = _sidebar + 34, width = Math.Min(700, _p.Width - x - 34);
        var heading = _page switch
        {
            Tab.General => nameof(Strings.General),
            Tab.Appearance => nameof(Strings.Appearance),
            _ => nameof(Strings.Placement)
        };
        _p.Text(T[heading], x, 43, width, C.Ink, 22, true);
        _p.Line(x, 82, x + width, 82, C.Edge);
        switch (_page)
        {
            case Tab.General:
                _p.Text(T[nameof(Strings.Language)], x, 117, width, C.Ink, 16, true);
                var languages = LocalizationService.Languages;
                var buttonWidth = (width - 8 * (languages.Count - 1)) / languages.Count;
                for (int i = 0; i < languages.Count; i++)
                {
                    (string value, string label) = languages[i];
                    Button("lang-" + i, R(x + i * (buttonWidth + 8), 146, buttonWidth, 42), T[label],
                        () => model.Edit(Draft with { Language = value }), null, model.CanEdit, model.LanguageChoice == value);
                }
                _p.Text(T[nameof(Strings.RegionalHint)], x, 214, width, C.Muted, 13);
                _p.Line(x, 248, x + width, 248, C.Edge);
                _p.Text(T[nameof(Strings.Info)], x, 283, width, C.Ink, 16, true);
                _p.Box(x, 307, width, 80, C.Field, 9);
                _p.Text(T[nameof(Strings.AppName)], x + 18, 333, width - 222, C.Ink, 15, true);
                _p.Text(T.Format(nameof(Strings.Version), Assembly.GetExecutingAssembly().GetName().Version!.ToString(3)),
                    x + 18, 358, width - 222, C.Muted, 13);
                Button("updates", R(x + width - 190, 328, 172, 38), T[nameof(Strings.CheckNow)],
                    () => CheckUpdates?.Invoke(), enabled: model.Online, primary: true);
                break;
            case Tab.Appearance:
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
                break;
            case Tab.Placement:
                _p.Text(T[nameof(Strings.PlaceHint)], x, 119, width, C.Muted, 14);
                for (int i = 0; i < 2; i++)
                {
                    var option = (Placement)i;
                    bool chosen = Draft.Placement == option;
                    string key = "place-" + i;
                    var rect = R(x, 152 + i * 90, width, 78);
                    var title = T[i == 0 ? nameof(Strings.AutoPlacement) : nameof(Strings.Tray)];
                    var hint = T[i == 0 ? nameof(Strings.AutoHint) : nameof(Strings.TrayHint)];
                    _p.Box(rect, Feedback(key, chosen ? C.Selected : C.Field), 9);
                    _p.Dot(rect.Left + 25, rect.MidY, 8, chosen ? C.Accent : C.Muted, 1.5f);
                    if (chosen) _p.Dot(rect.Left + 25, rect.MidY, 4, C.Accent);
                    _p.Text(title, x + 48, rect.MidY - 12, width - 62, C.Ink, 14, true);
                    _p.Text(hint, x + 48, rect.MidY + 12, width - 62, C.Muted, 13);
                    if (model.CanEdit) Add(key, rect, chosen ? Pair(title, T[nameof(Strings.Selected)]) : title,
                        () => model.Edit(Draft with { Placement = option }));
                }
                _p.Text(Pair(T[nameof(Strings.CurrentPlacement)], T[model.InTray ? nameof(Strings.Tray) : nameof(Strings.Taskbar)]),
                    x, 357, width, C.Ink, 13, true);
                break;
        }
    }
}
