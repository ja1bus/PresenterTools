using PresenterTools.Core.Models;

namespace PresenterTools.Core.Settings;

/// <summary>Settings 画面のタブ（初期化の単位）。</summary>
public enum SettingsSection
{
    General,
    CursorHighlight,
    ClickEffect,
    Laser,
    Magnifier,
    KeyDisplay,
    /// <summary>画面ペン（V1.7.0）。画面では Laser の次のタブだが、値は既存の番号を変えないよう末尾。</summary>
    Pen,
    /// <summary>メモ（V1.12.0。docs/design-1.12.0.md M9）。画面では Key Display の次のタブだが、値は既存の番号を変えないよう末尾。</summary>
    Memo,
}

/// <summary>
/// 設定を既定値へ戻す（SPEC §10.2）。Settings 画面の編集用の複製に対して使い、反映は［適用］／［OK］で行う。
/// </summary>
public static class SettingsReset
{
    /// <summary>
    /// タブ 1 つ分を既定値に戻す。各機能の ON/OFF（Master・Enabled）とショートカットは変えない
    /// （ON/OFF は設定ではなく状態で、ショートカットは他のアプリと競合し得るため専用の操作で戻す）。
    /// </summary>
    public static void ResetSection(AppSettings s, SettingsSection section)
    {
        switch (section)
        {
            case SettingsSection.General:
                // 表示言語は戻さない（見た目の初期化で再起動が要らないように。D-39）。［すべての設定を初期化］では戻す。
                s.General = new GeneralSettings { MasterEnabled = s.General.MasterEnabled, Language = s.General.Language };
                break;
            case SettingsSection.CursorHighlight:
                s.CursorHighlight = new CursorHighlightSettings { Enabled = s.CursorHighlight.Enabled };
                break;
            case SettingsSection.ClickEffect:
                s.ClickEffect = new ClickEffectSettings { Enabled = s.ClickEffect.Enabled };
                break;
            case SettingsSection.Laser:
                s.Laser = new LaserSettings { Enabled = s.Laser.Enabled };
                break;
            case SettingsSection.Magnifier:
                s.Magnifier = new MagnifierSettings();
                break;
            case SettingsSection.KeyDisplay:
                s.KeyDisplay = new KeyDisplaySettings();
                break;
            case SettingsSection.Pen:
                // 書き込み先は残す（docs/archive/design-1.7.0.md D14 の4）。［すべての設定を初期化］では未指定に戻す。
                var p = s.Pen;
                s.Pen = new PenSettings
                {
                    TargetDevicePath = p.TargetDevicePath,
                    TargetDeviceName = p.TargetDeviceName,
                    TargetLabel = p.TargetLabel,
                    TargetReselect = p.TargetReselect,
                };
                break;
            case SettingsSection.Memo:
                // 記憶した窓の位置・大きさと文字サイズは残す（操作パネルの位置と同じ。docs/design-1.12.0.md M20 の 3・4）。
                s.Memo = KeepMemoState(new MemoSettings(), s.Memo);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(section));
        }
    }

    /// <summary>
    /// タブ 1 つ分を <paramref name="original"/>（設定画面を開いたときの値）に戻す（SPEC §10.2 の［開いたときの値に戻す］）。
    /// 既定値に戻す操作と違い、そのタブに表示している ON/OFF とショートカットも戻す。
    /// General は機能の ON/OFF とすべてのショートカットを表示しているため、それらも含む。
    /// Magnifier の ON・Key Display の現在モードは設定に含まれないため、呼び出し側で戻す。
    /// </summary>
    public static void RevertSection(AppSettings s, AppSettings original, SettingsSection section)
    {
        var o = original.Clone();
        switch (section)
        {
            case SettingsSection.General:
                s.General = o.General;
                s.CursorHighlight.Enabled = o.CursorHighlight.Enabled;
                s.ClickEffect.Enabled = o.ClickEffect.Enabled;
                s.Laser.Enabled = o.Laser.Enabled;
                break;
            case SettingsSection.CursorHighlight:
                s.CursorHighlight = o.CursorHighlight;
                break;
            case SettingsSection.ClickEffect:
                s.ClickEffect = o.ClickEffect;
                break;
            case SettingsSection.Laser:
                s.Laser = o.Laser;
                break;
            case SettingsSection.Magnifier:
                s.Magnifier = o.Magnifier;
                break;
            case SettingsSection.KeyDisplay:
                s.KeyDisplay = o.KeyDisplay;
                break;
            case SettingsSection.Pen:
                s.Pen = o.Pen;
                break;
            case SettingsSection.Memo:
                s.Memo = KeepMemoState(o.Memo, s.Memo);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(section));
        }
        foreach (var action in HotkeysOf(section)) s.Hotkeys.Set(action, o.Hotkeys.Get(action));
    }

    /// <summary>そのタブに表示しているショートカット。</summary>
    public static IReadOnlyList<HotkeyAction> HotkeysOf(SettingsSection section) => section switch
    {
        SettingsSection.General => HotkeyActionNames.All,
        SettingsSection.CursorHighlight => [HotkeyAction.ToggleCursorHighlight],
        SettingsSection.ClickEffect => [HotkeyAction.ToggleClickEffect],
        SettingsSection.Laser => [HotkeyAction.LaserHold, HotkeyAction.ToggleLaser],
        SettingsSection.Magnifier => [HotkeyAction.ToggleMagnifier],
        SettingsSection.KeyDisplay => [HotkeyAction.ToggleKeyDisplay],
        SettingsSection.Pen => [HotkeyAction.TogglePen, HotkeyAction.ClearPen],
        SettingsSection.Memo => [HotkeyAction.ToggleMemo],
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    /// <summary>ショートカットをすべて既定値に戻す。</summary>
    public static void ResetHotkeys(AppSettings s) => s.Hotkeys = new HotkeySettings();

    /// <summary>
    /// すべての設定（ON/OFF・ショートカットを含む）を既定値に戻す。操作パネルの位置・サイズと、
    /// メモの窓の位置・大きさ・記憶した文字サイズ（アプリが記憶する状態。M20 の 3・4）は残す。
    /// </summary>
    public static void ResetAll(AppSettings s)
    {
        var d = new AppSettings();
        s.SchemaVersion = d.SchemaVersion;
        s.General = d.General;
        s.Hotkeys = d.Hotkeys;
        s.CursorHighlight = d.CursorHighlight;
        s.ClickEffect = d.ClickEffect;
        s.Laser = d.Laser;
        s.Magnifier = d.Magnifier;
        s.KeyDisplay = d.KeyDisplay;
        s.Pen = d.Pen;
        s.Memo = KeepMemoState(d.Memo, s.Memo);
    }

    /// <summary><paramref name="target"/> に <paramref name="state"/> の記憶した状態（窓の矩形・文字サイズ）を写して返す（M20）。</summary>
    public static MemoSettings KeepMemoState(MemoSettings target, MemoSettings state)
    {
        target.FontSize = state.FontSize;
        target.Window = state.Window?.Clone();
        return target;
    }
}
