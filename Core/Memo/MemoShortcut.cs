namespace PresenterTools.Core.Memo;

/// <summary>メモの表示／非表示のショートカットの結果。</summary>
public enum MemoShortcutResult
{
    /// <summary>隠す（ピンは ON のまま）。</summary>
    Hide,
    /// <summary>ピンを ON にし、通常の大きさで手前に出す。</summary>
    BringUp,
}

/// <summary>メモの表示／非表示のショートカットの判定（V1.13.0。docs/design-1.13.0.md M2）。</summary>
public static class MemoShortcut
{
    /// <summary>
    /// 見えていてピンが ON なら隠し、それ以外は手前に出す。「見えている」は表示が ON で最小化していないこと。
    /// 他の最前面の窓に覆われているか、仮想デスクトップが違うかは調べない（J2）。
    /// </summary>
    public static MemoShortcutResult Decide(bool visible, bool pinned, bool minimized) =>
        visible && pinned && !minimized ? MemoShortcutResult.Hide : MemoShortcutResult.BringUp;
}
