namespace PresenterTools.Core.ScreenPen;

/// <summary>1 画の種類（V1.13.0）。左ボタンを押した時点の修飾キーで決め、離すまで変えない。</summary>
public enum PenShape
{
    Freehand,
    Line,
    Rectangle,
}

/// <summary>直線・四角の種類と点（docs/design-1.13.0.md P1・P2）。</summary>
public static class PenShapes
{
    /// <summary>Ctrl があれば四角（Shift と同時でも。J11）、Shift だけなら直線、どちらも無ければ手書き。</summary>
    public static PenShape FromModifiers(bool shift, bool ctrl) =>
        ctrl ? PenShape.Rectangle : shift ? PenShape.Line : PenShape.Freehand;

    /// <summary>始点から終点までの図形の点。1 DIP 未満なら 1 点（点）、直線は 2 点、四角は一周して始点へ戻る 5 点。</summary>
    public static PenPoint[] Points(PenShape shape, PenPoint start, PenPoint end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        if (shape == PenShape.Freehand || dx * dx + dy * dy < PenDrawing.MinDistance * PenDrawing.MinDistance) return [start];
        return shape == PenShape.Line
            ? [start, end]
            : [start, new(end.X, start.Y), end, new(start.X, end.Y), start];
    }

    /// <summary>書き込み先の外へ出た終点を端に収める（J13）。</summary>
    public static PenPoint Clamp(PenPoint p, double width, double height) =>
        new(Math.Clamp(p.X, 0, Math.Max(0, width)), Math.Clamp(p.Y, 0, Math.Max(0, height)));
}
