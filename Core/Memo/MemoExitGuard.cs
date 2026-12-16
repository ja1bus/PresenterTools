namespace PresenterTools.Core.Memo;

/// <summary>終了の要求への答え（docs/design-1.12.0.md M10）。</summary>
public enum MemoExitStep
{
    /// <summary>別の確認を表示中なので、この要求は無視する（2 つ目の確認を出さない。D26）。</summary>
    Ignore,
    /// <summary>メモに本文が無いので、確認せずに終了してよい。</summary>
    Proceed,
    /// <summary>本文があるので確認を出す（確認中の旗を立てた）。</summary>
    Confirm,
}

/// <summary>言語の変更による再起動の要求への答え（M10）。</summary>
public enum MemoRestartStep
{
    /// <summary>別の確認を表示中なので、再起動を確認しない（言語は次の起動で反映）。</summary>
    Ignore,
    /// <summary>既存の再起動の確認を出す（確認中の旗を立てた）。</summary>
    Confirm,
    /// <summary>既存の再起動の確認に「メモの本文も消えます」の 1 文を足し、既定のボタンを［いいえ］にする（J18。旗を立てた）。</summary>
    ConfirmWithMemoNote,
}

/// <summary>
/// アプリの終了・言語の変更による再起動の前の、メモの本文の確認の判定（docs/design-1.12.0.md M10、M19 D26）。
/// 確認中の旗は終了と再起動で共通。旗は［いいえ］・再起動の開始の失敗・確認の例外で <see cref="Release"/> を呼んで下ろす。
/// 承認して終了へ進む経路では下ろさない（そのまま終了するため）。UI スレッドだけで使う。
/// </summary>
public sealed class MemoExitGuard
{
    /// <summary>終了・再起動の確認を表示中（または承認して終了へ進んでいる）。</summary>
    public bool IsConfirming { get; private set; }

    /// <summary>「本文がある」= 長さが 1 以上（空白・改行だけも含む。J13）。</summary>
    public static bool HasText(int memoLength) => memoLength > 0;

    /// <summary>操作パネル・トレイの［終了］。</summary>
    public MemoExitStep RequestExit(int memoLength)
    {
        if (IsConfirming) return MemoExitStep.Ignore;
        if (!HasText(memoLength)) return MemoExitStep.Proceed;
        IsConfirming = true;
        return MemoExitStep.Confirm;
    }

    /// <summary>設定画面の言語の変更による再起動。<see cref="MemoRestartStep.Ignore"/> 以外では旗を立てる。</summary>
    public MemoRestartStep RequestRestart(int memoLength)
    {
        if (IsConfirming) return MemoRestartStep.Ignore;
        IsConfirming = true;
        return HasText(memoLength) ? MemoRestartStep.ConfirmWithMemoNote : MemoRestartStep.Confirm;
    }

    /// <summary>
    /// 再起動の確認で［はい］を選んだ後、新しいプロセスを起動する前に呼ぶ。確認の文でメモの本文が消えることを
    /// 知らせていない（確認の時点では空だった）のに、今は本文がある（確認の間に入力した）ときだけ、終了の確認を追加で出す。
    /// </summary>
    public static bool NeedsExitConfirmAfterRestart(bool notified, int memoLength) => !notified && HasText(memoLength);

    /// <summary>確認中の旗を下ろす（［いいえ］・再起動の開始の失敗・確認の例外の後。finally で呼ぶ）。</summary>
    public void Release() => IsConfirming = false;
}
