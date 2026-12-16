namespace PresenterTools.Core.Memo;

/// <summary>
/// メモの本文の IME の組成中の旗（docs/design-1.12.0.md M7・M19 D19、工程 F の R1）。組成中は Memo のコピー・切り取り・貼り付けと
/// メニューの操作をしない。旗は WPF の組成のイベントとフォーカスだけで決める:
/// 開始（PreviewTextInputStart）と、組成の文字が残る更新（PreviewTextInputUpdate）で立て、組成の文字が空になった更新
/// （Esc の取り消し・Backspace で全部消した）、確定（PreviewTextInput）、本文のフォーカスの喪失で下ろす。
/// IMM の照会（ImmGetCompositionString）は使わない。TSF の IME（Windows 11 の Microsoft IME）では組成中でも 0（組成なし）を返し、
/// 誤り（負の値）も返し得るため、組成の終了の根拠にならない（工程 F の実測）。UI スレッドだけで使う。
/// </summary>
public sealed class MemoComposition
{
    /// <summary>組成中か。</summary>
    public bool IsComposing { get; private set; }

    /// <summary>組成の開始（PreviewTextInputStart）。</summary>
    public void Started() => IsComposing = true;

    /// <summary>
    /// 組成の更新（PreviewTextInputUpdate）。<paramref name="compositionLength"/> は更新後の組成の文字の長さ。
    /// 文字が残れば組成中（前の旗が何であっても立て直す）、空なら組成の終了（取り消し・全部の削除）。
    /// </summary>
    public void Updated(int compositionLength) => IsComposing = compositionLength > 0;

    /// <summary>組成の確定（PreviewTextInput。確定の文字が空でも）。</summary>
    public void Completed() => IsComposing = false;

    /// <summary>本文がキーボードのフォーカスを失った（組成は IME が確定・破棄する）。</summary>
    public void LostFocus() => IsComposing = false;
}
