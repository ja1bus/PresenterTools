namespace PresenterTools.Core.Memo;

/// <summary>メモの本文の空白の種類（印の形を決める。docs/design-1.12.0.md M8）。</summary>
public enum MemoWhitespaceKind
{
    /// <summary>印を付けない文字。</summary>
    None,
    /// <summary>半角スペース U+0020（点）。</summary>
    Space,
    /// <summary>タブ U+0009（右向きの矢印）。</summary>
    Tab,
    /// <summary>全角スペース U+3000（四角の輪郭）。</summary>
    IdeographicSpace,
    /// <summary>ノーブレークスペース U+00A0（小さな輪。J11）。</summary>
    NoBreakSpace,
}

/// <summary>
/// メモの本文の判定（docs/design-1.12.0.md M4・M7・M8）。UI・Win32 に依存しない。
/// 本文そのものは保存・記録しない（M10）。ここでは本文を受け取って判定するだけで、どこにも書かない。
/// </summary>
public static class MemoText
{
    /// <summary>貼り付けの上限（UTF-16 のコード単位。J9）。</summary>
    public const int MaxLength = 100_000;

    /// <summary>本文の文字サイズの段（DIP。J3）。</summary>
    public static readonly IReadOnlyList<double> FontSizes = [12, 14, 16, 18, 20, 22, 24, 28, 32, 36, 40, 48];

    /// <summary>文字サイズの初期値（DIP。J3）。</summary>
    public const double DefaultFontSize = 22;

    /// <summary>既定値（22）か。［↺］はこのとき押せない（M21）。</summary>
    public static bool IsDefaultFontSize(double size) => size == DefaultFontSize;

    /// <summary>
    /// 空白の種類。サロゲートペアの片方（U+D800〜U+DFFF）は空白に当たらないため None になる。
    /// </summary>
    public static MemoWhitespaceKind Classify(char c) => c switch
    {
        ' ' => MemoWhitespaceKind.Space,
        '\t' => MemoWhitespaceKind.Tab,
        '　' => MemoWhitespaceKind.IdeographicSpace,
        ' ' => MemoWhitespaceKind.NoBreakSpace,
        _ => MemoWhitespaceKind.None,
    };

    /// <summary>
    /// 表示行の先頭 <paramref name="lineStart"/> が、窓の幅による自動の折り返しで始まった行（継続行）か（M8・J5）。
    /// 本文の先頭の行と、改行（\n・\r）の直後の行は継続行ではない。範囲外は継続行ではないとする。
    /// </summary>
    public static bool IsContinuationLine(string text, int lineStart)
    {
        if (lineStart <= 0 || lineStart > text.Length) return false;
        var previous = text[lineStart - 1];
        return previous != '\n' && previous != '\r';
    }

    /// <summary>
    /// 貼り付けた後の長さが上限以下か（M7・J9）。選択している部分は置き換えられるので差し引く。
    /// 長さは UTF-16 のコード単位（CRLF は 2、サロゲートペアは 2）。
    /// </summary>
    public static bool CanPaste(int currentLength, int selectionLength, int pasteLength)
    {
        if (currentLength < 0 || selectionLength < 0 || pasteLength < 0 || selectionLength > currentLength) return false;
        return (long)currentLength - selectionLength + pasteLength <= MaxLength;
    }

    /// <summary>
    /// 文字サイズを 1 段変える（M4）。<paramref name="direction"/> が正なら大きく、負なら小さく。
    /// 端の段ではそれ以上変えられないので null。段に無い値は最も近い段（同じ距離なら小さい方）を基準にする。
    /// </summary>
    public static double? StepFontSize(double current, int direction)
    {
        if (direction == 0 || !double.IsFinite(current)) return null;
        var index = NearestFontIndex(current);
        var next = index + Math.Sign(direction);
        return next < 0 || next >= FontSizes.Count ? null : FontSizes[next];
    }

    /// <summary>
    /// 保存した文字サイズを段にそろえる（M20 の 4）。null・非有限・段の範囲（12〜48）の外は null（未保存 = 22 として扱う）、
    /// 範囲内で段に無い値は最も近い段。
    /// </summary>
    public static double? NormalizeSavedFontSize(double? saved)
    {
        if (saved is not { } v || !double.IsFinite(v) || v < FontSizes[0] || v > FontSizes[^1]) return null;
        return FontSizes[NearestFontIndex(v)];
    }

    /// <summary>起動後の最初の表示で使う文字サイズ（M20 の 4）。記憶しない設定なら 22、記憶する設定なら保存値（未保存は 22）。</summary>
    public static double InitialFontSize(bool remember, double? saved) =>
        remember ? NormalizeSavedFontSize(saved) ?? DefaultFontSize : DefaultFontSize;

    /// <summary>最も近い段の番号（同じ距離なら小さい方）。</summary>
    public static int NearestFontIndex(double size)
    {
        var best = 0;
        for (var i = 1; i < FontSizes.Count; i++)
            if (Math.Abs(FontSizes[i] - size) < Math.Abs(FontSizes[best] - size)) best = i;
        return best;
    }
}
