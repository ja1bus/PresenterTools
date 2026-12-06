using PresenterTools.Core.Models;
using PresenterTools.Core.Settings;

namespace PresenterTools.Tests;

/// <summary>
/// Magnifier の倍率・大きさ（V1.9.0。docs/archive/design-1.9.0.md M2・M3、試験表 T-01。設計レビュー D1〜D4）。
/// </summary>
public sealed class MagnifierStepsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "PresenterToolsTests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    public MagnifierStepsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ---- 倍率（M2） ----

    [Theory]
    [InlineData(250)]
    [InlineData(350)]
    public void Zoom_NewSteps_SurviveSaveAndLoad(int zoom)
    {
        var store = new SettingsStore(FilePath);
        var s = new AppSettings();
        s.Magnifier.ZoomPercent = zoom;
        store.Save(s);
        Assert.Equal(zoom, store.Load().Settings.Magnifier.ZoomPercent);
    }

    [Theory]
    [InlineData(225)]
    [InlineData(0)]
    [InlineData(500)]
    public void Zoom_OutsideList_IsCorrectedTo300(int zoom)
    {
        var s = new AppSettings();
        s.Magnifier.ZoomPercent = zoom;
        Assert.Contains("magnifier.zoomPercent", SettingsNormalizer.Normalize(s));
        Assert.Equal(300, s.Magnifier.ZoomPercent);
    }

    [Theory]
    [InlineData(200, 1, 250)]
    [InlineData(250, 1, 300)]
    [InlineData(300, 1, 350)]
    [InlineData(350, 1, 400)]
    [InlineData(400, -1, 350)]
    [InlineData(350, -1, 300)]
    [InlineData(300, -1, 250)]
    [InlineData(250, -1, 200)]
    public void StepZoom_MovesOneStep(int current, int direction, int expected) =>
        Assert.Equal(expected, MagnifierSteps.StepZoom(current, direction));

    [Theory]
    [InlineData(200, -1)]
    [InlineData(400, 1)]
    [InlineData(225, 1)]
    [InlineData(300, 0)]
    public void StepZoom_EdgeOrUnknown_IsNull(int current, int direction) =>
        Assert.Null(MagnifierSteps.StepZoom(current, direction));

    // ---- 縦横比と大きさ（M3） ----

    [Fact]
    public void StepsFor_EachRatio_HasExpectedRange()
    {
        var wide = MagnifierSteps.StepsFor(1.6);
        Assert.Equal(15, wide.Count);
        Assert.Equal(new MagnifierSize(240, 150), wide[0]);
        Assert.Equal(new MagnifierSize(540, 338), wide[7]); // 337.5 を四捨五入
        Assert.Equal(new MagnifierSize(1200, 750), wide[^1]);

        var twoOne = MagnifierSteps.StepsFor(2.0);
        Assert.Equal(15, twoOne.Count);
        Assert.Equal(new MagnifierSize(240, 120), twoOne[0]);
        Assert.Equal(new MagnifierSize(1200, 600), twoOne[^1]);

        var fourThree = MagnifierSteps.StepsFor(4.0 / 3.0);
        Assert.Equal(13, fourThree.Count);
        Assert.Equal(new MagnifierSize(240, 180), fourThree[0]);
        Assert.Equal(new MagnifierSize(960, 720), fourThree[^1]);
    }

    [Theory]
    [InlineData(480, 300, "16:10")]
    [InlineData(480, 240, "2:1")]
    [InlineData(480, 360, "4:3")]
    [InlineData(540, 338, "16:10")] // 理論高 337.5 との差がちょうど 0.5（D1）
    [InlineData(800, 450, null)]
    [InlineData(487.3, 301.2, null)]
    [InlineData(540, 338.6, null)] // 差 0.5 超
    [InlineData(200, 800, null)]
    public void MatchRatio_FindsRatioOrOther(double w, double h, string? expected) =>
        Assert.Equal(expected, MagnifierSteps.MatchRatio(w, h)?.Key);

    [Fact]
    public void EveryGeneratedStep_IsMatchedBackToItsRatio()
    {
        foreach (var ratio in MagnifierSteps.Ratios)
            foreach (var step in MagnifierSteps.StepsFor(ratio.Value))
                Assert.Same(ratio, MagnifierSteps.MatchRatio(step.Width, step.Height));
    }

    [Fact]
    public void StepSize_RoundTripsThroughRoundedStep()
    {
        // 480×300 → 540×338 → （保存・再起動後に判定し直して）600×375（D1）。
        var a = MagnifierSteps.StepSize(480, 300, 1);
        Assert.Equal(new MagnifierSize(540, 338), a);
        var b = MagnifierSteps.StepSize(a!.Value.Width, a.Value.Height, 1);
        Assert.Equal(new MagnifierSize(600, 375), b);
        Assert.Equal(new MagnifierSize(540, 338), MagnifierSteps.StepSize(600, 375, -1));
        Assert.Equal(new MagnifierSize(480, 300), MagnifierSteps.StepSize(540, 338, -1));
    }

    [Theory]
    [InlineData(500, 312.5, 1, 540, 338)] // 段の間（16:10 に当たる）
    [InlineData(500, 312.5, -1, 480, 300)]
    [InlineData(200, 125, 1, 240, 150)] // 最小段より小さい幅から
    [InlineData(480, 240, 1, 540, 270)] // 2:1
    [InlineData(480, 360, 1, 540, 405)] // 4:3
    public void StepSize_MovesToNextStep(double w, double h, int dir, double ew, double eh) =>
        Assert.Equal(new MagnifierSize(ew, eh), MagnifierSteps.StepSize(w, h, dir));

    [Theory]
    [InlineData(1200, 750, 1)]
    [InlineData(240, 150, -1)]
    [InlineData(1200, 600, 1)]
    [InlineData(240, 120, -1)]
    [InlineData(960, 720, 1)]
    [InlineData(240, 180, -1)]
    [InlineData(200, 800, 1)] // 段が 1 つも無い（D2）
    [InlineData(200, 800, -1)]
    public void StepSize_AtEdgeOrNoSteps_IsNull(double w, double h, int dir) =>
        Assert.Null(MagnifierSteps.StepSize(w, h, dir));

    [Fact]
    public void StepSize_OtherRatio_SkipsStepsOutsideHeightRange()
    {
        // 800×450（比 1.777…）: 1200 の高さ 675 は範囲内、240 の高さ 135 も範囲内。
        Assert.Equal(new MagnifierSize(860, 484), MagnifierSteps.StepSize(800, 450, 1));
        // 300×600（比 0.5）: 高さが 800 以下になる段は 240（480）・270（540）・300（600）・340（680）・380（760）だけ。
        Assert.Equal(new MagnifierSize(340, 680), MagnifierSteps.StepSize(300, 600, 1));
        Assert.Equal(new MagnifierSize(380, 760), MagnifierSteps.StepSize(340, 680, 1));
        Assert.Null(MagnifierSteps.StepSize(380, 760, 1));
    }

    [Fact]
    public void StepSize_SingleStepRatio_DependsOnCurrentWidth()
    {
        // 比 0.3: 240 の高さ 800 だけが範囲に入る（段が 1 つ）。
        var steps = MagnifierSteps.StepsFor(0.3);
        Assert.Single(steps);
        Assert.Equal(new MagnifierSize(240, 800), steps[0]);
        Assert.Equal(new MagnifierSize(240, 800), MagnifierSteps.StepSize(234, 780, 1));
        Assert.Null(MagnifierSteps.StepSize(234, 780, -1));
        Assert.Null(MagnifierSteps.StepSize(240, 800, 1));
        Assert.Null(MagnifierSteps.StepSize(240, 800, -1));
    }

    [Fact]
    public void NearestIndex_PrefersSmallerOnTie()
    {
        var steps = MagnifierSteps.StepsFor(1.6);
        Assert.Equal(6, MagnifierSteps.NearestIndex(steps, 480));
        Assert.Equal(6, MagnifierSteps.NearestIndex(steps, 510)); // 480 と 540 の中間
        Assert.Equal(0, MagnifierSteps.NearestIndex(steps, 200));
        Assert.Equal(-1, MagnifierSteps.NearestIndex([], 480));
    }

    // ---- 寸法の組での適用（D3） ----

    private static AppSettings Opened()
    {
        var s = new AppSettings();
        s.Magnifier.Width = 480;
        s.Magnifier.Height = 300;
        return s;
    }

    [Fact]
    public void Build_SizeEditedInSettings_WinsOverPanelAsPair()
    {
        var session = new SettingsEditSession(Opened(), false, KeyDisplayMode.Off);
        session.Settings.Magnifier.Height = 240; // 2:1（480×240）を選んだ
        var current = Opened();
        current.Magnifier.Width = 540; // パネルで ＋
        current.Magnifier.Height = 338;

        var built = session.Build(current, false, KeyDisplayMode.Off).Settings.Magnifier;
        Assert.Equal(480, built.Width);
        Assert.Equal(240, built.Height);
    }

    [Fact]
    public void Build_SizeNotEdited_KeepsPanelSizeAndZoom()
    {
        var session = new SettingsEditSession(Opened(), false, KeyDisplayMode.Off);
        session.Settings.Laser.Width = 12; // 別の項目だけを変えた
        var current = Opened();
        current.Magnifier.Width = 540;
        current.Magnifier.Height = 338;
        current.Magnifier.ZoomPercent = 350;

        var built = session.Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.Equal(540, built.Magnifier.Width);
        Assert.Equal(338, built.Magnifier.Height);
        Assert.Equal(350, built.Magnifier.ZoomPercent);
        Assert.Equal(12, built.Laser.Width);
        Assert.True(session.HasChanges(current, false, KeyDisplayMode.Off));

        var untouched = new SettingsEditSession(Opened(), false, KeyDisplayMode.Off);
        Assert.False(untouched.HasChanges(current, false, KeyDisplayMode.Off));
    }

    [Fact]
    public void Build_SizeEditedButZoomFromPanel_KeepsPanelZoom()
    {
        var session = new SettingsEditSession(Opened(), false, KeyDisplayMode.Off);
        session.Settings.Magnifier.Width = 540;
        session.Settings.Magnifier.Height = 338;
        var current = Opened();
        current.Magnifier.ZoomPercent = 250;

        var built = session.Build(current, false, KeyDisplayMode.Off).Settings.Magnifier;
        Assert.Equal(540, built.Width);
        Assert.Equal(338, built.Height);
        Assert.Equal(250, built.ZoomPercent);
    }

    /// <summary>コードレビュー R1: 設定画面とパネルで同じ寸法になった後、パネルだけ進めたら未適用の変更に戻る。</summary>
    [Fact]
    public void HasChanges_PanelMovesAwayFromEditedSize_BecomesTrueAgain()
    {
        var session = new SettingsEditSession(Opened(), false, KeyDisplayMode.Off); // 480×300 で開いた
        var current = Opened();
        current.Magnifier.Width = 540; // パネルで ＋
        current.Magnifier.Height = 338;
        session.Settings.Magnifier.Width = 540; // 設定画面でも 1 段右へ
        session.Settings.Magnifier.Height = 338;
        Assert.False(session.HasChanges(current, false, KeyDisplayMode.Off));

        current.Magnifier.Width = 600; // パネルだけもう 1 段
        current.Magnifier.Height = 375;
        Assert.True(session.HasChanges(current, false, KeyDisplayMode.Off));
        var built = session.Build(current, false, KeyDisplayMode.Off).Settings.Magnifier;
        Assert.Equal(540, built.Width);
        Assert.Equal(338, built.Height);

        current.Magnifier.Width = 540; // パネルを編集中の寸法に戻す
        current.Magnifier.Height = 338;
        Assert.False(session.HasChanges(current, false, KeyDisplayMode.Off));
    }
}
