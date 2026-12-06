namespace PresenterTools.Core.Settings;

/// <summary>拡大窓の縦横比の候補（docs/archive/design-1.9.0.md M3）。<see cref="Value"/> は幅 ÷ 高さ。</summary>
public sealed record MagnifierRatio(string Key, double Value);

/// <summary>拡大窓の寸法（DIP）。</summary>
public readonly record struct MagnifierSize(double Width, double Height);

/// <summary>
/// Magnifier の倍率・大きさの段階（docs/archive/design-1.9.0.md M2・M3）。WPF に依存しない。
/// 保存するのは倍率・幅・高さだけで、縦横比はそのつど幅・高さから判定する。
/// </summary>
public static class MagnifierSteps
{
    public static readonly MagnifierRatio Wide16x10 = new("16:10", 1.6);
    public static readonly MagnifierRatio Wide2x1 = new("2:1", 2.0);
    public static readonly MagnifierRatio Standard4x3 = new("4:3", 4.0 / 3.0);

    /// <summary>設定画面の一覧の順。既定の 480×300 は 16:10。</summary>
    public static readonly IReadOnlyList<MagnifierRatio> Ratios = [Wide16x10, Wide2x1, Standard4x3];

    /// <summary>大きさの段階の幅（約 12% ずつ、既定の 480 を含む 15 段）。</summary>
    public static readonly IReadOnlyList<int> WidthSteps = [240, 270, 300, 340, 380, 430, 480, 540, 600, 680, 760, 860, 960, 1080, 1200];

    /// <summary>判定の許容差。丸めで作った段（540×338、理論高 337.5）を同じ比として読み戻すため 0.5 ちょうどを含める（設計レビュー D1）。</summary>
    private const double MatchTolerance = 0.5 + 1e-6;

    /// <summary>倍率の隣の段。端・一覧にない値は null。</summary>
    public static int? StepZoom(int current, int direction)
    {
        var list = SettingsNormalizer.ZoomPercents;
        var i = IndexOf(list, current);
        if (i < 0 || direction == 0) return null;
        var next = i + Math.Sign(direction);
        return next >= 0 && next < list.Count ? list[next] : null;
    }

    /// <summary>幅と比から高さを決める（四捨五入）。</summary>
    public static double HeightFor(double width, double ratio) =>
        Math.Round(width / ratio, MidpointRounding.AwayFromZero);

    /// <summary>その比で使える段（高さが 120〜800 に入る幅だけ）。比によっては空になる（例 200×800 の比 0.25。D2）。</summary>
    public static IReadOnlyList<MagnifierSize> StepsFor(double ratio)
    {
        var list = new List<MagnifierSize>();
        if (!(ratio > 0) || double.IsInfinity(ratio)) return list;
        foreach (var w in WidthSteps)
        {
            var h = HeightFor(w, ratio);
            if (h >= SettingsNormalizer.MinMagnifierHeight && h <= SettingsNormalizer.MaxMagnifierHeight) list.Add(new(w, h));
        }
        return list;
    }

    /// <summary>幅・高さが当たる縦横比。どれにも当たらなければ null（「その他」）。</summary>
    public static MagnifierRatio? MatchRatio(double width, double height)
    {
        foreach (var r in Ratios)
            if (Math.Abs(width / r.Value - height) <= MatchTolerance) return r;
        return null;
    }

    /// <summary>判定した比の値（その他なら幅 ÷ 高さ）。</summary>
    public static double RatioOf(double width, double height) => MatchRatio(width, height)?.Value ?? width / height;

    /// <summary>
    /// 大きさを 1 段動かした寸法。縦横比を保つ。端・段が無いときは null。
    /// 段の上にない幅からも次の段へ移る（今の幅より 0.5 以上大きい／小さい最初の段）。
    /// </summary>
    public static MagnifierSize? StepSize(double width, double height, int direction)
    {
        if (direction == 0 || !(height > 0)) return null;
        var steps = StepsFor(RatioOf(width, height));
        if (direction > 0)
        {
            foreach (var s in steps)
                if (s.Width >= width + 0.5) return s;
        }
        else
        {
            for (var i = steps.Count - 1; i >= 0; i--)
                if (steps[i].Width <= width - 0.5) return steps[i];
        }
        return null;
    }

    /// <summary>今の幅に最も近い段の番号（同じ距離なら小さい方）。段が無ければ -1。</summary>
    public static int NearestIndex(IReadOnlyList<MagnifierSize> steps, double width)
    {
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < steps.Count; i++)
        {
            var d = Math.Abs(steps[i].Width - width);
            if (d < bestDistance - 1e-9)
            {
                best = i;
                bestDistance = d;
            }
        }
        return best;
    }

    private static int IndexOf(IReadOnlyList<int> list, int value)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i] == value) return i;
        return -1;
    }
}
