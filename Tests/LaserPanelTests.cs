using PresenterTools.Core.Effects;
using PresenterTools.Core.Models;
using PresenterTools.Core.Settings;
using PresenterTools.Core.State;
using Xunit;

namespace PresenterTools.Tests;

/// <summary>操作パネルからの Laser の描画・残像時間 0 秒。</summary>
public sealed class LaserPanelTests
{
    [Fact]
    public void PanelDrawTurnsLaserOnAndReturnsToReady()
    {
        var settings = new AppSettings();
        settings.Laser.Enabled = false;
        var s = PresenterState.FromSettings(settings);
        s.ToggleLaserFromPanel();
        Assert.Equal(LaserStatus.Active, s.LaserStatus);
        s.ToggleLaserFromPanel();
        Assert.Equal(LaserStatus.Ready, s.LaserStatus);
    }

    [Fact]
    public void PanelAndKeyboardCanEndEachOther()
    {
        var s = PresenterState.FromSettings(new AppSettings());
        s.ToggleLaserFromPanel();
        s.ToggleLaserDrawing(LaserTrigger.Keyboard);
        Assert.False(s.IsLaserActive);
        s.ToggleLaserDrawing(LaserTrigger.Keyboard);
        s.ToggleLaserFromPanel();
        Assert.False(s.IsLaserActive);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void PanelDrawDoesNothingWhenMasterOffOrPenOn(bool master, bool pen)
    {
        var settings = new AppSettings();
        settings.General.MasterEnabled = master;
        settings.Laser.Enabled = false;
        var s = PresenterState.FromSettings(settings);
        if (pen) s.SetPen(true);
        s.ToggleLaserFromPanel();
        Assert.False(s.LaserEnabled);
        Assert.False(s.IsLaserActive);
    }

    [Fact]
    public void ReleasingHoldKeyKeepsPanelDrawing()
    {
        var s = PresenterState.FromSettings(new AppSettings());
        s.ToggleLaserFromPanel();
        s.BeginLaser(LaserTrigger.Keyboard);
        s.EndLaser(LaserTrigger.Keyboard);
        Assert.True(s.IsLaserActive);
        s.ToggleLaserFromPanel();
        Assert.False(s.IsLaserActive);
    }

    [Fact]
    public void ZeroTrailKeepsOnlyHead()
    {
        var trail = new LaserTrail { LifetimeSeconds = 0 };
        trail.BeginStroke(0, 0, 1);
        trail.Add(100, 0, 1.01);
        trail.Prune(1.01);
        Assert.True(trail.IsEmpty);
        Assert.Equal(100, trail.Head!.Value.X);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.25, 0.25)]
    [InlineData(3.0, 3.0)]
    [InlineData(-1, 0)]
    [InlineData(3.1, 3.0)]
    [InlineData(double.PositiveInfinity, 0.8)]
    public void TrailSecondsStartsAtZero(double value, double expected)
    {
        var s = new AppSettings();
        s.Laser.TrailSeconds = value;
        var fixes = SettingsNormalizer.Normalize(s);
        Assert.Equal(expected, s.Laser.TrailSeconds);
        Assert.Equal(value != expected, fixes.Contains("laser.trailSeconds"));
    }

    [Theory]
    [InlineData(LaserTrigger.Keyboard)]
    [InlineData(LaserTrigger.Mouse)]
    public void EndingOneTriggerKeepsPanelDrawingUntilAllEnd(LaserTrigger other)
    {
        var s = PresenterState.FromSettings(new AppSettings());
        s.ToggleLaserFromPanel();
        s.BeginLaser(other);
        s.EndLaser(other); // 離した、またはマウスボタンの割り当てを変えた
        Assert.Equal(LaserTrigger.Panel, s.LaserTriggers);
        s.BeginLaser(other);
        s.EndAllLaser(); // Esc、または描画方式の変更
        Assert.Equal(LaserStatus.Ready, s.LaserStatus);
    }

    [Fact]
    public void PanelAndMouseButtonCanEndEachOther()
    {
        var s = PresenterState.FromSettings(new AppSettings());
        s.ToggleLaserFromPanel();
        s.ToggleLaserDrawing(LaserTrigger.Mouse);
        Assert.False(s.IsLaserActive);
        s.ToggleLaserDrawing(LaserTrigger.Mouse);
        s.ToggleLaserFromPanel();
        Assert.False(s.IsLaserActive);
    }

    [Fact]
    public void PenLaserOffAndMasterOffEndPanelDrawing()
    {
        Action<PresenterState>[] stops = [s => s.SetPen(true), s => s.SetLaser(false), s => s.SetMaster(false)];
        Action<PresenterState>[] restores = [s => s.SetPen(false), s => s.SetLaser(true), s => s.SetMaster(true)];
        for (var i = 0; i < stops.Length; i++)
        {
            var s = PresenterState.FromSettings(new AppSettings());
            s.ToggleLaserFromPanel();
            Assert.True(s.IsLaserActive);
            stops[i](s);
            Assert.False(s.IsLaserActive);
            restores[i](s);
            Assert.Equal(LaserStatus.Ready, s.LaserStatus);
        }
    }

    [Fact]
    public void OldSettingsLoadWithoutCorrection()
    {
        WithSettingsFile("""{ "schemaVersion": 1, "laser": { "trailSeconds": 0.25 } }""", store =>
        {
            var r = store.Load();
            Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
            Assert.Empty(r.Corrections);
            Assert.Equal(0.25, r.Settings.Laser.TrailSeconds);
            Assert.False(r.Settings.Laser.ShowClicksWhileDrawing);
        });
    }

    [Fact]
    public void NewValuesSurviveSaveAndLoad()
    {
        WithSettingsFile("{}", store =>
        {
            var s = new AppSettings();
            s.Laser.TrailSeconds = 0;
            s.Laser.ShowClicksWhileDrawing = true;
            store.Save(s);
            var r = store.Load();
            Assert.Empty(r.Corrections);
            Assert.Equal(0, r.Settings.Laser.TrailSeconds);
            Assert.True(r.Settings.Laser.ShowClicksWhileDrawing);
        });
    }

    [Fact]
    public void NonNumericTrailFollowsExistingRecovery()
    {
        const string body = """{ "schemaVersion": 1, "laser": { "width": 20, "trailSeconds": "abc" } }""";
        WithSettingsFile(body, store =>
        {
            var r = store.Load();
            Assert.Equal(SettingsLoadStatus.Corrupted, r.Status);
            Assert.Equal(body, File.ReadAllText(r.BackupPath!));
            Assert.Equal(0.8, r.Settings.Laser.TrailSeconds);
            Assert.Equal(new AppSettings().Laser.Width, r.Settings.Laser.Width); // 設定全体が既定になる
        });

        var import = SettingsTransfer.Parse($$"""{ "app": "PresenterTools", "formatVersion": 1, "settings": {{body}} }""");
        Assert.Equal(SettingsImportError.InvalidSettings, import.Error);
        Assert.Null(import.Settings);
    }

    [Fact]
    public void LaserTabResetAndRevertIncludeNewValues()
    {
        var opened = new AppSettings();
        opened.Laser.TrailSeconds = 0.1;
        opened.Laser.ShowClicksWhileDrawing = true;
        var edit = new SettingsEditSession(opened, false, KeyDisplayMode.Off);

        edit.ResetSection(SettingsSection.Laser);
        Assert.Equal(0.8, edit.Settings.Laser.TrailSeconds);
        Assert.False(edit.Settings.Laser.ShowClicksWhileDrawing);

        edit.RevertSection(SettingsSection.Laser);
        Assert.Equal(0.1, edit.Settings.Laser.TrailSeconds);
        Assert.True(edit.Settings.Laser.ShowClicksWhileDrawing);
    }

    private static void WithSettingsFile(string json, Action<SettingsStore> test)
    {
        var dir = Directory.CreateTempSubdirectory("pt-laser-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, json);
            test(new SettingsStore(path));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
