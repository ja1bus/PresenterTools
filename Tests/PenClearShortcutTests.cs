using System.Text.Json.Nodes;
using PresenterTools.Core.Localization;
using PresenterTools.Core.Models;
using PresenterTools.Core.ScreenPen;
using PresenterTools.Core.Settings;

namespace PresenterTools.Tests;

/// <summary>V1.11.0 ペンの全消去のショートカット（docs/verification.md 20261211-pen-clear-shortcut T-01 (a)〜(i)）。</summary>
[Collection(nameof(ProcessCultureCollection))]
public sealed class PenClearShortcutTests
{
    // ---- (a) 列挙・表示名 ----

    [Fact]
    public void Clear_pen_is_appended_without_changing_existing_ids()
    {
        Assert.Equal(9, (int)HotkeyAction.ClearPen);
        Assert.Equal(HotkeyAction.ClearPen, HotkeyActionNames.All[9]); // V1.13.0 で ToggleMemo を後に追加（11 種。V113FeatureTests）
        Assert.Equal(11, HotkeyActionNames.All.Count);
        // 既存の 9 操作の値（登録 ID は (int)action + 1）は変わらない。
        var expected = new[]
        {
            HotkeyAction.ToggleMaster, HotkeyAction.ShowControlPanel, HotkeyAction.ToggleCursorHighlight,
            HotkeyAction.ToggleClickEffect, HotkeyAction.ToggleLaser, HotkeyAction.LaserHold,
            HotkeyAction.ToggleMagnifier, HotkeyAction.ToggleKeyDisplay, HotkeyAction.TogglePen,
        };
        for (var i = 0; i < expected.Length; i++) Assert.Equal(i, (int)expected[i]);
        Assert.Equal("", new HotkeySettings().ClearPen);
    }

    [Theory]
    [InlineData("en", "Clear pen lines", "The Clear pen lines shortcut also erases lines after you end the pen.")]
    [InlineData("ja", "ペンの全消去", "ペンを終了した後の線は、「ペンの全消去」のショートカットで消せます。")]
    public void Display_name_and_pen_help_are_localized(string culture, string name, string helpTail)
    {
        using var _ = new UiCultureScope(culture);
        Assert.Equal(name, HotkeyActionNames.GetDisplayName(HotkeyAction.ClearPen));
        Assert.Equal(helpTail, Strings.SetPenGuideNoteClear);
    }

    // ---- (b) 設定ファイル ----

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PresenterToolsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>既定の設定を保存したファイルを書き換えて読み込む（実際の JSON の文字列から）。</summary>
    private static SettingsLoadResult LoadWith(Action<JsonObject> change)
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            new SettingsStore(path).Save(new AppSettings());
            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            change(root);
            File.WriteAllText(path, root.ToJsonString());
            return new SettingsStore(path).Load();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static JsonObject Hotkeys(JsonObject root) => root["hotkeys"]!.AsObject();

    [Fact]
    public void Version_1_10_0_file_has_no_clear_pen_and_keeps_existing_shortcuts()
    {
        var result = LoadWith(root =>
        {
            Hotkeys(root).Remove("clearPen");
            Hotkeys(root)["togglePen"] = "Ctrl+Alt+Shift+F10";
            Hotkeys(root)["toggleMaster"] = "Ctrl+Alt+M";
        });
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Empty(result.Corrections);
        Assert.Equal("", result.Settings.Hotkeys.ClearPen);
        Assert.Equal("Ctrl+Alt+Shift+F10", result.Settings.Hotkeys.TogglePen);
        Assert.Equal("Ctrl+Alt+M", result.Settings.Hotkeys.ToggleMaster);
    }

    [Fact]
    public void Clear_pen_round_trips_as_hotkeys_clearPen()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var s = new AppSettings();
            s.Hotkeys.ClearPen = "Ctrl+Alt+Shift+F11";
            new SettingsStore(path).Save(s);
            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal("Ctrl+Alt+Shift+F11", (string?)root["hotkeys"]!["clearPen"]);
            Assert.Equal("Ctrl+Alt+Shift+F11", new SettingsStore(path).Load().Settings.Hotkeys.ClearPen);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Duplicate_of_toggle_pen_in_a_file_clears_only_clear_pen()
    {
        var result = LoadWith(root =>
        {
            Hotkeys(root)["togglePen"] = "Ctrl+Alt+Shift+F10";
            Hotkeys(root)["clearPen"] = "Ctrl+Alt+Shift+F10";
        });
        Assert.Equal("Ctrl+Alt+Shift+F10", result.Settings.Hotkeys.TogglePen);
        Assert.Equal("", result.Settings.Hotkeys.ClearPen);
        Assert.Contains("hotkeys.ClearPen", result.Corrections);
    }

    [Fact]
    public void Unparsable_clear_pen_is_corrected_to_unassigned()
    {
        var result = LoadWith(root => Hotkeys(root)["clearPen"] = "Ctrl+Foo");
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Equal("", result.Settings.Hotkeys.ClearPen);
        Assert.Contains("hotkeys.ClearPen", result.Corrections);
    }

    [Theory]
    [InlineData("12")]
    [InlineData("{\"key\":\"F11\"}")]
    [InlineData("[\"F11\"]")]
    public void Non_string_clear_pen_makes_the_file_corrupted(string value)
    {
        var result = LoadWith(root => Hotkeys(root)["clearPen"] = JsonNode.Parse(value));
        Assert.Equal(SettingsLoadStatus.Corrupted, result.Status);
    }

    // ---- (c) エクスポート・インポート ----

    private static string Export(AppSettings settings, Action<JsonObject>? change = null)
    {
        var root = JsonNode.Parse(SettingsTransfer.Serialize(settings, "1.11.0", DateTimeOffset.Now))!.AsObject();
        change?.Invoke(root);
        return root.ToJsonString();
    }

    private static HotkeySettings Imported(string json, bool includeHotkeys, AppSettings current)
    {
        var parsed = SettingsTransfer.Parse(json);
        Assert.Equal(SettingsImportError.None, parsed.Error);
        var edit = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        edit.Import(parsed.Settings!, includeHotkeys, includeMouseButtons: false);
        return edit.Build(current, false, KeyDisplayMode.Off).Settings.Hotkeys;
    }

    [Fact]
    public void Export_writes_settings_hotkeys_clearPen_and_import_follows_the_hotkey_option()
    {
        var source = new AppSettings();
        source.Hotkeys.ClearPen = "Ctrl+Alt+Shift+F11";
        var json = Export(source);
        Assert.Equal("Ctrl+Alt+Shift+F11", (string?)JsonNode.Parse(json)!["settings"]!["hotkeys"]!["clearPen"]);

        var current = new AppSettings();
        current.Hotkeys.ClearPen = "Ctrl+Alt+F7";
        Assert.Equal("Ctrl+Alt+Shift+F11", Imported(json, includeHotkeys: true, current).ClearPen);
        Assert.Equal("Ctrl+Alt+F7", Imported(json, includeHotkeys: false, current).ClearPen);
    }

    [Fact]
    public void Old_export_without_clear_pen_imports_as_unassigned_only_with_hotkeys()
    {
        var source = new AppSettings();
        source.Hotkeys.TogglePen = "Ctrl+Alt+Shift+F10";
        var json = Export(source, root => root["settings"]!["hotkeys"]!.AsObject().Remove("clearPen"));

        var current = new AppSettings();
        current.Hotkeys.ClearPen = "Ctrl+Alt+F7";
        var with = Imported(json, includeHotkeys: true, current);
        Assert.Equal(("", "Ctrl+Alt+Shift+F10"), (with.ClearPen, with.TogglePen)); // J8
        Assert.Equal("Ctrl+Alt+F7", Imported(json, includeHotkeys: false, current).ClearPen);
    }

    [Fact]
    public void Non_string_clear_pen_in_an_export_fails_before_choosing_what_to_import()
    {
        var json = Export(new AppSettings(), root => root["settings"]!["hotkeys"]!["clearPen"] = 12);
        var parsed = SettingsTransfer.Parse(json);
        Assert.Equal(SettingsImportError.InvalidSettings, parsed.Error);
        Assert.Null(parsed.Settings); // 「ショートカットも読み込む」の指定より前に失敗する
    }

    // ---- (d) 編集・初期化・復元 ----

    [Fact]
    public void Clear_pen_is_validated_and_belongs_to_the_pen_tab()
    {
        var h = new HotkeySettings { TogglePen = "Ctrl+Alt+M", ClearPen = "Ctrl+Alt+M" };
        Assert.Contains(HotkeyBindings.Validate(h), p => p.Action == HotkeyAction.ClearPen || p.Action == HotkeyAction.TogglePen);
        Assert.Equal(SettingsSection.Pen, SettingsValidator.SectionOf(HotkeyAction.ClearPen));
        Assert.Equal([HotkeyAction.TogglePen, HotkeyAction.ClearPen], SettingsReset.HotkeysOf(SettingsSection.Pen));
        Assert.Contains(HotkeyAction.ClearPen, SettingsReset.HotkeysOf(SettingsSection.General));
    }

    [Fact]
    public void Reset_and_revert_follow_the_existing_shortcut_rules()
    {
        var baseline = new AppSettings();
        baseline.Hotkeys.ClearPen = "Ctrl+Alt+F8";

        var hotkeys = new SettingsEditSession(baseline, false, KeyDisplayMode.Off);
        hotkeys.ResetHotkeys();
        Assert.Equal("", hotkeys.Build(baseline, false, KeyDisplayMode.Off).Settings.Hotkeys.ClearPen);

        var all = new SettingsEditSession(baseline, false, KeyDisplayMode.Off);
        all.ResetAll();
        Assert.Equal("", all.Build(baseline, false, KeyDisplayMode.Off).Settings.Hotkeys.ClearPen);

        var section = new SettingsEditSession(baseline, false, KeyDisplayMode.Off);
        section.ResetSection(SettingsSection.Pen); // タブの既定値ではショートカットを戻さない
        Assert.Equal("Ctrl+Alt+F8", section.Build(baseline, false, KeyDisplayMode.Off).Settings.Hotkeys.ClearPen);

        foreach (var tab in new[] { SettingsSection.Pen, SettingsSection.General })
        {
            var revert = new SettingsEditSession(baseline, false, KeyDisplayMode.Off);
            revert.Settings.Hotkeys.ClearPen = "Ctrl+Alt+F7";
            revert.RevertSection(tab);
            Assert.Equal("Ctrl+Alt+F8", revert.Build(baseline, false, KeyDisplayMode.Off).Settings.Hotkeys.ClearPen);
        }
    }

    // ---- (e) Key Display の除外 ----

    [Fact]
    public void Clear_pen_is_in_the_bindings_that_key_display_suppresses()
    {
        var h = new HotkeySettings { ClearPen = "Ctrl+Alt+Shift+F11" };
        var bindings = HotkeyBindings.Parse(h);
        Assert.True(bindings.ContainsKey(HotkeyAction.ClearPen));
        Assert.Equal("Ctrl+Alt+Shift+F11", bindings[HotkeyAction.ClearPen].ToString());
    }

    // ---- (f) 判定 ----

    [Theory]
    [InlineData(false, true, false, PenClearDecision.MasterOff)]
    [InlineData(false, false, true, PenClearDecision.MasterOff)]
    [InlineData(true, true, false, PenClearDecision.SettingsOpen)]
    [InlineData(true, true, true, PenClearDecision.SettingsOpen)]
    [InlineData(true, false, false, PenClearDecision.NoLines)]
    [InlineData(true, false, true, PenClearDecision.Cleared)]
    public void Decide_checks_master_then_settings_then_lines(bool master, bool settingsOpen, bool hasLines, PenClearDecision expected)
    {
        Assert.Equal(expected, PenClearRule.Decide(master, settingsOpen, hasLines));
    }

    [Fact]
    public void Trace_names_match_the_design()
    {
        Assert.Equal(
            ["master-off", "settings-open", "no-lines", "cleared"],
            Enum.GetValues<PenClearDecision>().Select(PenClearRule.TraceName).ToArray());
    }

    // ---- (g) PenDrawing ----

    private static readonly ArgbColor Red = ArgbColor.FromRgb(0xFF, 0, 0);

    [Fact]
    public void Clear_during_a_stroke_drops_it_and_the_next_stroke_starts_fresh()
    {
        foreach (var committedFirst in new[] { false, true })
        {
            var d = new PenDrawing();
            if (committedFirst)
            {
                d.BeginStroke(new PenPoint(0, 0), Red, 4);
                d.AddPoint(new PenPoint(5, 5), true);
                d.EndStroke();
            }
            d.BeginStroke(new PenPoint(10, 10), Red, 4);
            d.AddPoint(new PenPoint(20, 20), true);
            d.Clear();
            Assert.True(d.IsEmpty);
            Assert.False(d.AddPoint(new PenPoint(30, 30), true));
            Assert.Null(d.EndStroke());
            Assert.True(d.IsEmpty);
            Assert.True(d.BeginStroke(new PenPoint(40, 40), Red, 4));
            Assert.NotNull(d.EndStroke());
            Assert.Single(d.Strokes);
        }
    }

    [Fact]
    public void Clear_releases_the_point_limit()
    {
        var d = new PenDrawing(maxTotalPoints: 3);
        d.BeginStroke(new PenPoint(0, 0), Red, 4);
        d.AddPoint(new PenPoint(1, 1), true);
        d.AddPoint(new PenPoint(2, 2), true);
        d.EndStroke();
        Assert.True(d.IsAtLimit);
        d.Clear();
        Assert.False(d.IsAtLimit);
        Assert.Equal(0, d.TotalPoints);
    }

    // ---- (h) PenSession ----

    private static readonly DisplayDescriptor A = PenTargetResolverTests.Key("ka", @"\\.\DISPLAY1");

    [Fact]
    public void Clearing_releases_an_owner_with_only_lines_or_pending_but_not_with_a_surface()
    {
        var closed = new PenSession();
        closed.Start(A, out _);
        Assert.False(closed.SurfaceClosed(hasLines: true));
        Assert.True(closed.ReleaseIfIdle(hasLines: false));
        Assert.Null(closed.Owner);

        var pending = new PenSession();
        pending.Start(A, out _);
        pending.SurfaceClosed(hasLines: true);
        Assert.Equal(PenDisplayOutcome.Pending, pending.OnDisplays(DisplaySnapshot.Incomplete));
        var generation = pending.Owner!.Generation;
        Assert.True(pending.ReleaseIfIdle(hasLines: false));
        Assert.False(pending.IsPending);
        Assert.False(pending.ShouldRetry(generation)); // 再確認が動いても線を戻さない
        Assert.Equal(PenDisplayOutcome.None, pending.OnDisplays(PenTargetResolverTests.Snap(A)));

        var shown = new PenSession();
        shown.Start(A, out _);
        Assert.False(shown.ReleaseIfIdle(hasLines: false)); // ペン中は入力面があるので保つ
        Assert.NotNull(shown.Owner);
    }

    // ---- (i) 試験用の保存先（Debug） ----

#if DEBUG
    [Fact]
    public void Test_data_dir_overrides_the_default_directory_in_debug()
    {
        const string name = "PRESENTERTOOLS_TEST_DATA_DIR";
        var previous = Environment.GetEnvironmentVariable(name);
        var dir = Path.Combine(Path.GetTempPath(), "PresenterToolsTests", "data-dir");
        try
        {
            Environment.SetEnvironmentVariable(name, dir);
            Assert.Equal(dir, SettingsStore.DefaultDirectory);
            Assert.Equal(Path.Combine(dir, "settings.json"), SettingsStore.DefaultFilePath);
            Environment.SetEnvironmentVariable(name, "");
            var normal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PresenterTools");
            Assert.Equal(normal, SettingsStore.DefaultDirectory);
        }
        finally { Environment.SetEnvironmentVariable(name, previous); }
    }
#endif
}
