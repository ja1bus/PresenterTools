namespace PresenterTools.Core.ScreenPen;

/// <summary>ペンの全消去のショートカットを押したときの判定結果（V1.11.0。docs/archive/design-1.11.0.md C4）。</summary>
public enum PenClearDecision
{
    /// <summary>Master OFF。線は隠れたまま残す。</summary>
    MasterOff,
    /// <summary>設定画面（最小化・子ダイアログを含む）が開いている。線は残す。</summary>
    SettingsOpen,
    /// <summary>消す線が無い。</summary>
    NoLines,
    /// <summary>描線をすべて消す。</summary>
    Cleared,
}

/// <summary>ペンの全消去のショートカットで消すかの判定（C4）。ペンの ON/OFF は条件に入れない。</summary>
public static class PenClearRule
{
    public static PenClearDecision Decide(bool masterEnabled, bool settingsOpen, bool hasLines)
    {
        if (!masterEnabled) return PenClearDecision.MasterOff;
        if (settingsOpen) return PenClearDecision.SettingsOpen;
        if (!hasLines) return PenClearDecision.NoLines;
        return PenClearDecision.Cleared;
    }

    /// <summary>試験用の記録（`pen-clear-key`）の値。</summary>
    public static string TraceName(PenClearDecision decision) => decision switch
    {
        PenClearDecision.MasterOff => "master-off",
        PenClearDecision.SettingsOpen => "settings-open",
        PenClearDecision.NoLines => "no-lines",
        _ => "cleared",
    };
}
