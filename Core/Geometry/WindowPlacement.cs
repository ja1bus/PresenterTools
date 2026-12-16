namespace PresenterTools.Core.Geometry;

/// <summary>
/// 操作パネルの位置検証（SPEC §13）。切断したモニター上など、見えない位置に取り残さない。
/// </summary>
public static class WindowPlacement
{
    public const int MinVisibleWidth = 120;
    public const int MinVisibleHeight = 40;
    public const int TitleBarHeight = 32;
    public const int DefaultMargin = 24;

    /// <summary>
    /// ウィンドウが十分見えているか。いずれかのモニターの作業領域と
    /// 幅 120 × 高さ 40 以上重なり、かつタイトルバー（上端 32 px）の一部が作業領域内にあること。
    /// </summary>
    public static bool IsSufficientlyVisible(RectInt window, IReadOnlyList<MonitorArea> monitors)
    {
        var titleBar = window with { Height = Math.Min(TitleBarHeight, window.Height) };
        foreach (var m in monitors)
        {
            var overlap = window.Intersect(m.WorkArea);
            if (overlap.Width >= MinVisibleWidth && overlap.Height >= MinVisibleHeight && titleBar.IntersectsWith(m.WorkArea))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 見える位置を返す。十分見えていれば、最も重なるモニターの作業領域内に収める（大きければ縮める）。
    /// 見えていなければプライマリ（無ければ先頭）の作業領域の右下へ移す。
    /// </summary>
    public static RectInt EnsureVisible(RectInt window, IReadOnlyList<MonitorArea> monitors)
    {
        if (monitors.Count == 0) return window;

        if (IsSufficientlyVisible(window, monitors))
        {
            var host = monitors.OrderByDescending(m => window.Intersect(m.WorkArea).Area).First();
            return FitSize(window, host.WorkArea);
        }

        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        if (primary == default) primary = monitors[0];
        return DefaultPosition(new SizeInt(window.Width, window.Height), primary.WorkArea);
    }

    /// <summary>作業領域の右下（余白付き）。</summary>
    public static RectInt DefaultPosition(SizeInt size, RectInt workArea, int margin = DefaultMargin)
    {
        var w = Math.Min(size.Width, workArea.Width);
        var h = Math.Min(size.Height, workArea.Height);
        var left = Math.Max(workArea.Left, workArea.Right - w - margin);
        var top = Math.Max(workArea.Top, workArea.Bottom - h - margin);
        return new RectInt(left, top, w, h);
    }

    /// <summary>作業領域に収まるよう縮め、はみ出した分は内側へずらす（タスクバーの下にボタンが隠れないようにする）。</summary>
    private static RectInt FitSize(RectInt window, RectInt workArea, SizeInt minSize = default)
    {
        var w = Math.Max(minSize.Width, Math.Min(window.Width, workArea.Width));
        var h = Math.Max(minSize.Height, Math.Min(window.Height, workArea.Height));
        return (window with { Width = w, Height = h }).ClampInto(workArea);
    }

    // ---- メモの窓（V1.12.0。docs/design-1.12.0.md M4・M12、M19 D21） ----

    /// <summary>メモの窓の最小の大きさ（DIP。J4）。</summary>
    public const double MemoMinWidthDip = 240;
    /// <summary>最小の高さ（DIP）。タイトルバーを無くした後（M20 の 5）、右端の列の 5 つのボタン（M21 で［↺］を追加）が欠けない高さ。</summary>
    public const double MemoMinHeightDip = 128;
    /// <summary>メモの窓の初期の大きさ（DIP。J3）と画面の端との余白。</summary>
    public const double MemoInitialWidthDip = 1000;
    public const double MemoInitialHeightDip = 200;
    public const double MemoMarginDip = 8;

    /// <summary>拡大率 <paramref name="scale"/> の画面でのメモの最小の大きさ（物理ピクセル）。</summary>
    public static SizeInt MemoMinSize(double scale) =>
        new(Px(MemoMinWidthDip, scale), Px(MemoMinHeightDip, scale));

    /// <summary>
    /// メモの窓の初期の位置と大きさ（物理ピクセル）。作業領域 <paramref name="workArea"/> の右上（上・右に余白）に置く（M20 の 2）。
    /// <paramref name="size"/> を渡すとその大きさ（作業領域に収まる範囲、ただし最小の大きさ以上）を保ち、
    /// 渡さなければ 1000×200 DIP（作業領域から余白を引いた大きさを超えない）。余白込みで収まらなければ余白を縮め（最小 0）、
    /// 最小の大きさそのものが作業領域に収まらない向きは作業領域の左端・上端に合わせる。
    /// </summary>
    public static RectInt MemoInitial(RectInt workArea, double scale, SizeInt? size = null)
    {
        if (!double.IsFinite(scale) || scale <= 0) scale = 1.0;
        var min = MemoMinSize(scale);
        var margin = Px(MemoMarginDip, scale);
        var (w, left) = MemoAxis(workArea.Left, workArea.Width, size?.Width ?? Px(MemoInitialWidthDip, scale), min.Width, margin, alignEnd: true, fitWanted: size is null);
        var (h, top) = MemoAxis(workArea.Top, workArea.Height, size?.Height ?? Px(MemoInitialHeightDip, scale), min.Height, margin, alignEnd: false, fitWanted: size is null);
        return new RectInt(left, top, w, h);
    }

    /// <summary>
    /// 1 方向の大きさと位置。<paramref name="fitWanted"/> が true（初期の大きさ）なら余白を引いた長さを上限にし、
    /// false（今の大きさを保つ）なら作業領域の長さを上限にする。
    /// </summary>
    private static (int Length, int Start) MemoAxis(int areaStart, int areaLength, int wanted, int min, int margin, bool alignEnd, bool fitWanted)
    {
        var limit = fitWanted ? areaLength - 2 * margin : areaLength;
        var length = Math.Max(min, Math.Min(wanted, limit));
        if (length > areaLength) length = Math.Max(min, areaLength); // 余白を縮める（最小 0）
        if (length > areaLength) return (length, areaStart); // 最小の大きさが収まらない: 左端・上端に合わせる
        var gap = Math.Min(margin, areaLength - length);
        var start = alignEnd ? areaStart + areaLength - length - gap : areaStart + gap;
        return (length, start);
    }

    /// <summary>
    /// 見える位置へ戻す（M12）。判定は <see cref="IsSufficientlyVisible"/>（操作パネルと同じ）。見えていれば最も重なる作業領域に
    /// 収め（大きければ最小の大きさまで縮める）、見えていなければ <paramref name="fallback"/> を返す。
    /// 最小の大きさを渡さなければ、見えている窓の結果は <see cref="EnsureVisible"/> と同じ。
    /// </summary>
    public static RectInt EnsureVisibleOr(RectInt window, IReadOnlyList<MonitorArea> monitors, RectInt fallback, SizeInt minSize = default)
    {
        if (monitors.Count == 0) return window;
        if (!IsSufficientlyVisible(window, monitors)) return fallback;
        var host = monitors.OrderByDescending(m => window.Intersect(m.WorkArea).Area).First();
        return FitSize(window, host.WorkArea, minSize);
    }

    /// <summary>
    /// 保存したメモの窓の矩形から、起動後の最初の表示の矩形（物理ピクセル）を決める（M20 の 3）。位置は物理ピクセル、大きさは DIP で、
    /// <paramref name="savedScale"/>（保存した位置の画面の拡大率。その画面が無ければ対象の画面の拡大率）で物理にする。
    /// 判定は操作パネルと同じ <see cref="IsSufficientlyVisible"/>。見えていれば最も重なる作業領域に収め、見えなければ対象の画面の
    /// 初期の位置（右上）に、保存した大きさを対象の画面の拡大率で物理にして作業領域に収めて置く。
    /// </summary>
    public static RectInt MemoFromSaved(int left, int top, double widthDip, double heightDip, double savedScale,
        IReadOnlyList<MonitorArea> monitors, RectInt targetWorkArea, double targetScale, out bool visible)
    {
        if (!double.IsFinite(savedScale) || savedScale <= 0) savedScale = 1.0;
        if (!double.IsFinite(targetScale) || targetScale <= 0) targetScale = 1.0;
        var saved = new RectInt(left, top, Px(widthDip, savedScale), Px(heightDip, savedScale));
        var fallback = MemoInitial(targetWorkArea, targetScale, new SizeInt(Px(widthDip, targetScale), Px(heightDip, targetScale)));
        visible = monitors.Count > 0 && IsSufficientlyVisible(saved, monitors);
        return monitors.Count == 0 ? fallback : EnsureVisibleOr(saved, monitors, fallback, MemoMinSize(savedScale));
    }

    /// <summary>
    /// 保存したメモの窓（位置は物理ピクセル、大きさは DIP）の保存時の拡大率を推定する（M20 の 3、工程 F の R2）。
    /// 保存時は「窓の中心がある画面の拡大率」で割っているため、各画面の拡大率で物理の大きさに戻したときの中心が、
    /// その画面自身の中にある（矛盾しない）画面の拡大率を選ぶ。矛盾しない画面が複数ある（保存値だけでは決まらない）ときは、
    /// 対象の画面の拡大率 <paramref name="targetScale"/> と同じものを優先し（従来の推定と同じ結果）、無ければ一覧の先頭。
    /// どの画面とも矛盾する（構成が変わった）ときは従来どおり、対象の画面の拡大率で求めた中心がある画面の拡大率（無ければ
    /// <paramref name="targetScale"/>）。保存値 <c>memo.window.scale</c> が無いときに使う（<see cref="MemoRestoreScale"/>）。
    /// </summary>
    public static double MemoSavedScale(int left, int top, double widthDip, double heightDip,
        IReadOnlyList<(RectInt Bounds, double Scale)> monitors, double targetScale)
    {
        if (!double.IsFinite(targetScale) || targetScale <= 0) targetScale = 1.0;
        PointInt Center(double scale) => new(left + Px(widthDip, scale) / 2, top + Px(heightDip, scale) / 2);

        double? firstConsistent = null;
        foreach (var (bounds, scale) in monitors)
        {
            if (!double.IsFinite(scale) || scale <= 0 || !bounds.Contains(Center(scale))) continue;
            if (Math.Abs(scale - targetScale) < 1e-9) return scale;
            firstConsistent ??= scale;
        }
        if (firstConsistent is { } found) return found;

        var guess = Center(targetScale);
        foreach (var (bounds, scale) in monitors)
        {
            if (bounds.Contains(guess) && double.IsFinite(scale) && scale > 0) return scale;
        }
        return targetScale;
    }

    /// <summary>保存できる拡大率の範囲（R2 の <c>memo.window.scale</c>。範囲外は保存値が無いものとして扱う）。</summary>
    public const double MinMemoSavedScale = 0.5, MaxMemoSavedScale = 5.0;

    public static bool IsValidMemoSavedScale(double scale) =>
        double.IsFinite(scale) && scale >= MinMemoSavedScale && scale <= MaxMemoSavedScale;

    /// <summary>
    /// 復元に使う保存時の拡大率（R2）。保存値 <paramref name="stored"/> が有効ならそれ、無い・範囲外なら
    /// <see cref="MemoSavedScale"/> の推定（旧設定・確認版の設定と同じ結果）。
    /// </summary>
    public static double MemoRestoreScale(double? stored, int left, int top, double widthDip, double heightDip,
        IReadOnlyList<(RectInt Bounds, double Scale)> monitors, double targetScale) =>
        stored is { } s && IsValidMemoSavedScale(s) ? s : MemoSavedScale(left, top, widthDip, heightDip, monitors, targetScale);

    private static int Px(double dip, double scale) => (int)Math.Round(dip * scale, MidpointRounding.AwayFromZero);
}
