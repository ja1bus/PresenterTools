using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PresenterTools.Core.Memo;

namespace PresenterTools.UI.Controls;

/// <summary>
/// メモの本文に重ねる空白の印と継続行の印（docs/design-1.12.0.md M8、M19 D18）。
/// 本文・選択・Undo・IME の組成文字列には触れず、<see cref="TextBox.GetRectFromCharacterIndex(int, bool)"/> で
/// 文字の位置を取って描くだけ。クリックは本文へ通す（<see cref="UIElement.IsHitTestVisible"/> = false）。
/// 描くのは表示中の行だけ。常時動くタイマーは使わない（描き直しは呼び出し側が契機ごとに予約する）。
/// 位置の取得・IME の組成中・拡大率の変更の後の見え方は、工程 D の GUI 試験（T-07・T-11・T-12）で確認する。
/// </summary>
public sealed class WhitespaceAdorner : Adorner
{
    /// <summary>印の色（白の不透明度 35%。文字そのものは透過しない）。</summary>
    private static readonly Brush MarkBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)));

    /// <summary>継続行の印の余白の幅（DIP。本文の左の Padding と同じ）。</summary>
    public const double WrapGutter = 14;

    private readonly TextBox _box;
    private Pen _thin = Frozen(new Pen(MarkBrush, 1));

    public WhitespaceAdorner(TextBox box) : base(box)
    {
        _box = box;
        IsHitTestVisible = false;
    }

    public bool ShowWhitespace { get; set; } = true;
    public bool ShowWrapMarks { get; set; } = true;

    /// <summary>レイアウトが成立しておらず、その回は描かなかったときに呼ぶ（呼び出し側が次の LayoutUpdated で 1 回だけ描き直す）。</summary>
    public Action? LayoutNotReady { get; set; }

    /// <summary>描き終えたときに呼ぶ（試験の記録の memo-marks 用）。</summary>
    public Action? Drawn { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_box.IsVisible || (!ShowWhitespace && !ShowWrapMarks)) return;
        var text = _box.Text;
        if (text.Length == 0) return;

        var first = _box.GetFirstVisibleLineIndex();
        var last = _box.GetLastVisibleLineIndex();
        if (first < 0 || last < first)
        {
            LayoutNotReady?.Invoke();
            return;
        }
        // レイアウト全体の成立の確認: 表示中の最初の行の先頭の文字の位置が取れること（D18）。
        var firstStart = _box.GetCharacterIndexFromLineIndex(first);
        var origin = firstStart >= 0 && firstStart < text.Length ? _box.GetRectFromCharacterIndex(firstStart) : Rect.Empty;
        if (origin.IsEmpty)
        {
            LayoutNotReady?.Invoke();
            return;
        }

        var view = ContentViewport();
        // 本文の左端は固定の表示領域から求める。先頭の文字の座標は、右から左へ並ぶ文字では論理上の前端（右側）になるため使わない（R5）。
        var textLeft = view.Left;
        // 空白の印の領域（本文の表示部分）と、継続行の印の領域（左の余白。縦だけ表示領域で切り取る）。
        var textArea = new Rect(textLeft, view.Top, Math.Max(0, view.Right - textLeft), view.Height);
        var gutter = new Rect(Math.Max(0, textLeft - WrapGutter), view.Top, Math.Min(WrapGutter, textLeft), view.Height);

        var fontSize = _box.FontSize;
        _thin = Frozen(new Pen(MarkBrush, Math.Max(1, fontSize / 18)));

        for (var line = first; line <= last; line++)
        {
            var start = _box.GetCharacterIndexFromLineIndex(line);
            if (start < 0 || start >= text.Length) continue;
            var length = _box.GetLineLength(line);
            var lineRect = _box.GetRectFromCharacterIndex(start);

            if (ShowWrapMarks && !lineRect.IsEmpty && MemoText.IsContinuationLine(text, start) && gutter.Width > 0)
            {
                dc.PushClip(new RectangleGeometry(gutter));
                DrawWrapMark(dc, gutter.Left, lineRect, fontSize);
                dc.Pop();
            }

            if (!ShowWhitespace) continue;
            Rect? overflowRow = null;
            dc.PushClip(new RectangleGeometry(textArea));
            var end = Math.Min(text.Length, start + Math.Max(0, length));
            for (var i = start; i < end; i++)
            {
                var kind = MemoText.Classify(text[i]);
                if (kind == MemoWhitespaceKind.None) continue;
                var r0 = _box.GetRectFromCharacterIndex(i, false);
                var r1 = _box.GetRectFromCharacterIndex(i, true);
                // 前端・後端は論理上の位置で、右から左へ並ぶ文字では後端が左になる。同じ表示行なら小さい X を左端、差を幅にする（R5）。
                var left = r0.IsEmpty || r1.IsEmpty ? r0.X : Math.Min(r0.X, r1.X);
                var width = r0.IsEmpty || r1.IsEmpty ? 0 : Math.Abs(r1.X - r0.X);
                // 前端・後端が別の表示行、幅 1 DIP 未満、表示領域の右端の外の空白は 1 文字ずつ描けない（J16）。
                if (r0.IsEmpty || r1.IsEmpty || Math.Abs(r0.Top - r1.Top) > 0.5 || width < 1 || left >= textArea.Right)
                {
                    overflowRow ??= !r0.IsEmpty ? r0 : lineRect;
                    continue;
                }
                var cell = new Rect(left, r0.Top, width, Math.Max(1, r0.Height));
                // 右端をまたぐ空白で、印の中心が表示部分の外に出るものは、印が切り取られて見えないため » で示す
                // （拡大率 125% の画面で見つけた。工程 D の 2 画面の試験）。
                // 右から左へ並ぶ文字列の折り返しでは、行末の空白が表示部分の左端の外に出る。これも描けない空白として » で示す（R5）。
                if (cell.Left + cell.Width / 2 >= textArea.Right - 0.5 || cell.Left + cell.Width / 2 <= textArea.Left + 0.5)
                {
                    overflowRow ??= r0;
                    continue;
                }
                if (!cell.IntersectsWith(textArea)) continue;
                DrawWhitespace(dc, kind, cell, fontSize);
            }
            dc.Pop();
            if (overflowRow is { IsEmpty: false } row) DrawOverflowMark(dc, textArea, row, fontSize);
        }
        Drawn?.Invoke();
    }

    /// <summary>本文の表示部分（PART_ContentHost の表示領域）を TextBox の座標で返す。取れなければ TextBox 全体。</summary>
    private Rect ContentViewport()
    {
        var all = new Rect(0, 0, _box.ActualWidth, _box.ActualHeight);
        if (_box.Template?.FindName("PART_ContentHost", _box) is not ScrollViewer host || !host.IsVisible) return all;
        try
        {
            // 表示部分は ScrollViewer の中の PART_ScrollContentPresenter（本文の Padding はこの外側にある）。
            // ScrollViewer の原点から ViewportWidth を取ると、左の Padding の分だけ右端が実際より左になり、
            // 行末の空白の点が切り取られ、» が行末の文字に重なる（工程 D の T-07 で見つけた不具合）。
            if (host.Template?.FindName("PART_ScrollContentPresenter", host) is FrameworkElement presenter
                && presenter.IsVisible && presenter.ActualWidth > 0 && presenter.ActualHeight > 0)
            {
                var shown = presenter.TransformToAncestor(_box).TransformBounds(new Rect(0, 0, presenter.ActualWidth, presenter.ActualHeight));
                shown.Intersect(all);
                if (!shown.IsEmpty) return shown;
            }
            var width = host.ViewportWidth > 0 ? host.ViewportWidth : host.ActualWidth;
            var height = host.ViewportHeight > 0 ? host.ViewportHeight : host.ActualHeight;
            var rect = host.TransformToAncestor(_box).TransformBounds(new Rect(0, 0, width, height));
            rect.Intersect(all);
            return rect.IsEmpty ? all : rect;
        }
        catch (InvalidOperationException)
        {
            return all; // まだ同じツリーに無い
        }
    }

    private void DrawWhitespace(DrawingContext dc, MemoWhitespaceKind kind, Rect cell, double fontSize)
    {
        var cx = cell.Left + cell.Width / 2;
        var cy = cell.Top + cell.Height / 2;
        switch (kind)
        {
            case MemoWhitespaceKind.Space:
            {
                var d = Math.Max(2, fontSize * 0.12);
                dc.DrawEllipse(MarkBrush, null, new Point(cx, cy), d / 2, d / 2);
                break;
            }
            case MemoWhitespaceKind.Tab:
            {
                // 幅いっぱいの細い右向きの矢印。幅が 6 DIP 未満なら前端に長さ 6 DIP。
                var length = cell.Width < 6 ? 6 : cell.Width - 2;
                var x0 = cell.Left + 1;
                var x1 = x0 + length;
                var head = Math.Min(length / 2, Math.Max(3, fontSize * 0.2));
                dc.DrawLine(_thin, new Point(x0, cy), new Point(x1, cy));
                dc.DrawLine(_thin, new Point(x1, cy), new Point(x1 - head, cy - head * 0.6));
                dc.DrawLine(_thin, new Point(x1, cy), new Point(x1 - head, cy + head * 0.6));
                break;
            }
            case MemoWhitespaceKind.IdeographicSpace:
            {
                // 文字の枠の 20% 内側に細い四角の輪郭。
                var size = Math.Min(cell.Width, cell.Height);
                var inset = size * 0.2;
                var box = new Rect(cx - size / 2 + inset, cy - size / 2 + inset, Math.Max(1, size - inset * 2), Math.Max(1, size - inset * 2));
                dc.DrawRectangle(null, _thin, box);
                break;
            }
            case MemoWhitespaceKind.NoBreakSpace:
            {
                var r = Math.Max(2, Math.Min(cell.Width, cell.Height) * 0.2);
                dc.DrawEllipse(null, _thin, new Point(cx, cy), r, r);
                break;
            }
        }
    }

    /// <summary>折り返しの端で 1 文字ずつ描けない空白がある行の、表示領域の右端に » を 1 つ描く（J16）。</summary>
    private void DrawOverflowMark(DrawingContext dc, Rect textArea, Rect row, double fontSize)
    {
        var size = Math.Max(8, fontSize * 0.6);
        var formatted = Glyph("»", size);
        var x = textArea.Right - formatted.WidthIncludingTrailingWhitespace - 1;
        var y = row.Top + (row.Height - formatted.Height) / 2;
        if (y + formatted.Height < textArea.Top || y > textArea.Bottom) return;
        dc.PushClip(new RectangleGeometry(textArea));
        dc.DrawText(formatted, new Point(Math.Max(textArea.Left, x), y));
        dc.Pop();
    }

    /// <summary>継続行の左の余白に小さな ↪ を描く（J5）。</summary>
    private void DrawWrapMark(DrawingContext dc, double gutterLeft, Rect lineRect, double fontSize)
    {
        var size = Math.Min(WrapGutter, Math.Max(8, fontSize * 0.55));
        var formatted = Glyph("↪", size);
        var y = lineRect.Top + (lineRect.Height - formatted.Height) / 2;
        dc.DrawText(formatted, new Point(gutterLeft + (WrapGutter - formatted.Width) / 2, y));
    }

    private FormattedText Glyph(string glyph, double size) =>
        new(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Symbol"), size, MarkBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
