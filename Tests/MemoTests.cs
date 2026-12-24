using System.Text.Json.Nodes;
using PresenterTools.Core.Geometry;
using PresenterTools.Core.Memo;
using PresenterTools.Core.Models;
using PresenterTools.Core.Settings;
using PresenterTools.Core.State;

namespace PresenterTools.Tests;

/// <summary>
/// メモの窓（V1.12.0。docs/verification.md 20261215-scratchpad T-01 (a)〜(g)）。
/// (h) の日英の文言のキー・差し込み引数の一致は既存の <see cref="LocalizationTests"/> が確かめる。
/// メモの本文はテストでも試験用の文字だけを使い、ファイルには設定（本文を含まない）だけを書く。
/// </summary>
public sealed class MemoTests
{
    // ---- (a) 設定 ----

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PresenterToolsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>JSON の文字列をそのまま設定ファイルとして読み込む。</summary>
    private static SettingsLoadResult LoadJson(string json)
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, json);
            return new SettingsStore(path).Load();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>既定の設定を保存したファイルを書き換えて読み込む。</summary>
    private static SettingsLoadResult LoadWith(Action<JsonObject> change)
    {
        var root = JsonNode.Parse(SaveToJson(new AppSettings()))!.AsObject();
        change(root);
        return LoadJson(root.ToJsonString());
    }

    private static string SaveToJson(AppSettings settings)
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            new SettingsStore(path).Save(settings);
            return File.ReadAllText(path);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>1.11.0 が保存する形式の設定ファイル（memo が無い。ペンのショートカットの割り当てあり）。</summary>
    private const string Version1110Json = """
        {
          "schemaVersion": 1,
          "general": { "masterEnabled": true, "alwaysOnTop": false, "hideOwnShortcutsInKeyDisplay": true, "showShortcutsInPanel": true, "language": "ja" },
          "hotkeys": { "toggleMaster": "", "showControlPanel": "", "toggleCursorHighlight": "", "toggleClickEffect": "", "toggleLaser": "",
                       "laserHold": "", "toggleMagnifier": "", "toggleKeyDisplay": "", "togglePen": "Ctrl+Alt+Shift+F10", "clearPen": "Ctrl+Alt+Shift+F11" },
          "cursorHighlight": { "enabled": true, "style": "Ring", "color": "#FFD400", "opacity": 0.8, "fillOpacity": 0.35, "diameter": 64, "thickness": 5 },
          "clickEffect": { "enabled": true, "leftColor": "#2F80FF", "rightColor": "#FF8C00", "size": 80, "durationMs": 400, "showButtonLabel": false, "showWhileHeld": false },
          "laser": { "enabled": true, "color": "#FF2020", "width": 8, "trailSeconds": 0.8, "showClicksWhileDrawing": false, "triggerMode": "Hold", "mouseButton": "None" },
          "magnifier": { "zoomPercent": 300, "width": 480, "height": 300, "mouseButton": "None" },
          "keyDisplay": { "fontSize": 40, "position": "BottomCenter", "textColor": "#FFFFFF", "backgroundColor": "#000000", "backgroundOpacity": 0.8,
                          "chordSeconds": 2, "textSeconds": 5, "enterHoldSeconds": 1.5, "hidePasswordInput": true },
          "pen": { "targetDevicePath": "", "targetDeviceName": "", "targetLabel": "", "targetReselect": false, "color": "#FF2020", "highlighterColor": "#FFD400",
                   "thinWidth": 2, "mediumWidth": 4, "thickWidth": 8, "startWidth": "Medium" },
          "controlPanel": { "left": 100, "top": 200, "width": 300, "height": 520 }
        }
        """;

    [Fact]
    public void Memo_settings_default_to_showing_both_marks()
    {
        var s = new AppSettings();
        Assert.NotNull(s.Memo);
        Assert.True(s.Memo.ShowWhitespace);
        Assert.True(s.Memo.ShowWrapMarks);
    }

    [Fact]
    public void Memo_settings_round_trip_as_the_memo_section()
    {
        var s = new AppSettings();
        s.Memo.ShowWhitespace = false;
        var json = SaveToJson(s);
        var memo = JsonNode.Parse(json)!["memo"]!.AsObject();
        Assert.False((bool)memo["showWhitespace"]!);
        Assert.True((bool)memo["showWrapMarks"]!);
        // 本文などの項目は無い（M20 で記憶の設定・文字サイズ・窓の矩形が加わった。未保存は null）。
        Assert.Equal(["fontSize", "rememberFontSize", "showWhitespace", "showWrapMarks", "window"], memo.Select(p => p.Key).Order().ToArray());

        var loaded = LoadJson(json);
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.False(loaded.Settings.Memo.ShowWhitespace);
        Assert.True(loaded.Settings.Memo.ShowWrapMarks);
    }

    [Fact]
    public void Version_1_11_0_file_without_memo_loads_defaults_without_corrections()
    {
        var result = LoadJson(Version1110Json);
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Empty(result.Corrections);
        Assert.True(result.Settings.Memo.ShowWhitespace);
        Assert.True(result.Settings.Memo.ShowWrapMarks);
        // 既存の値・割り当てはそのまま。
        Assert.Equal("Ctrl+Alt+Shift+F10", result.Settings.Hotkeys.TogglePen);
        Assert.Equal("Ctrl+Alt+Shift+F11", result.Settings.Hotkeys.ClearPen);
        Assert.Equal("ja", result.Settings.General.Language);
        Assert.False(result.Settings.General.AlwaysOnTop);
        Assert.Equal(100, result.Settings.ControlPanel.Left);
    }

    [Theory]
    [InlineData("showWhitespace", false, true)]
    [InlineData("showWrapMarks", true, false)]
    public void Only_one_memo_value_leaves_the_other_at_default(string key, bool whitespace, bool wrap)
    {
        var result = LoadWith(root => root["memo"] = new JsonObject { [key] = false });
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Empty(result.Corrections);
        Assert.Equal(whitespace, result.Settings.Memo.ShowWhitespace);
        Assert.Equal(wrap, result.Settings.Memo.ShowWrapMarks);
    }

    [Fact]
    public void Null_memo_is_corrected_to_defaults_and_reported()
    {
        var result = LoadWith(root => root["memo"] = null);
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Contains("memo", result.Corrections);
        Assert.True(result.Settings.Memo.ShowWhitespace);
        Assert.True(result.Settings.Memo.ShowWrapMarks);
    }

    [Theory]
    [InlineData("\"x\"")]
    [InlineData("1")]
    [InlineData("{\"on\":true}")]
    public void Non_boolean_memo_value_makes_the_file_corrupted(string value)
    {
        var result = LoadWith(root => root["memo"]!["showWhitespace"] = JsonNode.Parse(value));
        Assert.Equal(SettingsLoadStatus.Corrupted, result.Status);
        Assert.True(result.Settings.Memo.ShowWhitespace); // 既定で起動する
    }

    [Fact]
    public void Unknown_memo_property_is_ignored()
    {
        var result = LoadWith(root =>
        {
            root["memo"]!["future"] = "x";
            root["memo"]!["showWrapMarks"] = false;
        });
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Empty(result.Corrections);
        Assert.False(result.Settings.Memo.ShowWrapMarks);
    }

    // ---- (b) エクスポート・インポート ----

    private static JsonObject Export(AppSettings settings, Action<JsonObject>? change = null)
    {
        var root = JsonNode.Parse(SettingsTransfer.Serialize(settings, "1.12.0", DateTimeOffset.Now))!.AsObject();
        change?.Invoke(root);
        return root;
    }

    private static SettingsEditSession ImportInto(AppSettings current, JsonObject export, bool includeHotkeys = false, bool includeMouseButtons = false)
    {
        var parsed = SettingsTransfer.Parse(export.ToJsonString());
        Assert.Equal(SettingsImportError.None, parsed.Error);
        var edit = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        edit.Import(parsed.Settings!, includeHotkeys, includeMouseButtons);
        return edit;
    }

    [Fact]
    public void Export_has_settings_memo_and_nothing_like_memo_text()
    {
        var source = new AppSettings();
        source.Memo.ShowWrapMarks = false;
        var export = Export(source);
        var memo = export["settings"]!["memo"]!.AsObject();
        // 窓の矩形・記憶した文字サイズは書き出さない（M20）。
        Assert.Equal(["rememberFontSize", "showWhitespace", "showWrapMarks"], memo.Select(p => p.Key).Order().ToArray());
        Assert.False((bool)memo["showWrapMarks"]!);
        // 本文に当たる項目はどこにも無い（メモの節は 3 つの真偽値だけ）。
        Assert.DoesNotContain(AllKeys(export), k => k.Equals("text", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("memo", StringComparison.OrdinalIgnoreCase) && k != "memo");
    }

    private static IEnumerable<string> AllKeys(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => AllKeys(p.Value).Prepend(p.Key)),
        JsonArray a => a.SelectMany(AllKeys),
        _ => [],
    };

    [Fact]
    public void Old_export_without_memo_imports_defaults_and_counts_as_a_change()
    {
        var current = new AppSettings();
        current.Memo.ShowWhitespace = false;
        current.Memo.ShowWrapMarks = false;
        var old = Export(new AppSettings(), root => root["settings"]!.AsObject().Remove("memo"));

        var edit = ImportInto(current, old);
        var built = edit.Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.True(built.Memo.ShowWhitespace); // J12: 既定
        Assert.True(built.Memo.ShowWrapMarks);
        Assert.True(edit.HasChanges(current, false, KeyDisplayMode.Off));
    }

    [Fact]
    public void New_export_imports_its_memo_values_even_when_equal_to_current()
    {
        var source = new AppSettings();
        source.Memo.ShowWhitespace = false;
        var current = new AppSettings();
        current.Memo.ShowWhitespace = true;

        var edit = ImportInto(current, Export(source));
        Assert.False(edit.Build(current, false, KeyDisplayMode.Off).Settings.Memo.ShowWhitespace);
        Assert.True(edit.HasChanges(current, false, KeyDisplayMode.Off));

        // 確定済みの値と同じでも読み込んだ値として扱う（他の節と同じ）。
        var same = ImportInto(source, Export(source));
        Assert.False(same.Build(source, false, KeyDisplayMode.Off).Settings.Memo.ShowWhitespace);
    }

    [Theory]
    [InlineData("\"x\"")]
    [InlineData("0")]
    public void Export_with_non_boolean_memo_value_is_rejected(string value)
    {
        var export = Export(new AppSettings(), root => root["settings"]!["memo"]!["showWrapMarks"] = JsonNode.Parse(value));
        var parsed = SettingsTransfer.Parse(export.ToJsonString());
        Assert.Equal(SettingsImportError.InvalidSettings, parsed.Error);
        Assert.Null(parsed.Settings);
    }

    [Fact]
    public void Import_keeps_language_on_off_and_unselected_shortcuts_and_mouse_buttons()
    {
        var current = new AppSettings();
        current.General.Language = "ja";
        current.CursorHighlight.Enabled = false;
        current.Hotkeys.TogglePen = "Ctrl+Alt+F7";
        current.Laser.MouseButton = MouseTriggerButton.XButton1;

        var source = new AppSettings();
        source.General.Language = "en";
        source.CursorHighlight.Enabled = true;
        source.Hotkeys.TogglePen = "Ctrl+Alt+Shift+F10";
        source.Laser.MouseButton = MouseTriggerButton.XButton2;
        source.Memo.ShowWhitespace = false;

        var built = ImportInto(current, Export(source)).Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.False(built.Memo.ShowWhitespace);
        Assert.Equal("ja", built.General.Language);
        Assert.False(built.CursorHighlight.Enabled);
        Assert.Equal("Ctrl+Alt+F7", built.Hotkeys.TogglePen);
        Assert.Equal(MouseTriggerButton.XButton1, built.Laser.MouseButton);

        var withHotkeys = ImportInto(current, Export(source), includeHotkeys: true, includeMouseButtons: true)
            .Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.Equal("Ctrl+Alt+Shift+F10", withHotkeys.Hotkeys.TogglePen);
        Assert.Equal(MouseTriggerButton.XButton2, withHotkeys.Laser.MouseButton);
    }

    // ---- (c) 初期化・復元 ----

    private static AppSettings With(bool whitespace, bool wrap)
    {
        var s = new AppSettings();
        s.Memo.ShowWhitespace = whitespace;
        s.Memo.ShowWrapMarks = wrap;
        return s;
    }

    private static (bool, bool) MemoOf(AppSettings s) => (s.Memo.ShowWhitespace, s.Memo.ShowWrapMarks);

    [Fact]
    public void Reset_memo_tab_returns_to_defaults()
    {
        var current = With(false, false);
        var edit = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        edit.ResetSection(SettingsSection.Memo);
        Assert.Equal((true, true), MemoOf(edit.Build(current, false, KeyDisplayMode.Off).Settings));
    }

    [Fact]
    public void Revert_memo_tab_returns_to_the_values_when_opened_not_applied_or_edited()
    {
        var opened = With(true, true);
        var edit = new SettingsEditSession(opened, false, KeyDisplayMode.Off);
        // 適用済み = (オフ, オン)
        edit.Settings.Memo.ShowWhitespace = false;
        var applied = edit.Build(opened, false, KeyDisplayMode.Off);
        edit.Accept(applied);
        Assert.Equal((false, true), MemoOf(applied.Settings));
        // 編集中 = (オフ, オフ)
        edit.Settings.Memo.ShowWrapMarks = false;
        Assert.Equal((false, false), MemoOf(edit.Build(applied.Settings, false, KeyDisplayMode.Off).Settings));

        edit.RevertSection(SettingsSection.Memo);
        Assert.Equal((true, true), MemoOf(edit.Build(applied.Settings, false, KeyDisplayMode.Off).Settings));

        // 続けて編集中を (オフ, オフ) にしてから、このタブを既定値に戻す。
        edit.Settings.Memo.ShowWhitespace = false;
        edit.Settings.Memo.ShowWrapMarks = false;
        edit.ResetSection(SettingsSection.Memo);
        Assert.Equal((true, true), MemoOf(edit.Build(applied.Settings, false, KeyDisplayMode.Off).Settings));
    }

    [Fact]
    public void Reset_all_returns_memo_to_defaults()
    {
        var current = With(false, false);
        var edit = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        edit.ResetAll();
        Assert.Equal((true, true), MemoOf(edit.Build(current, false, KeyDisplayMode.Off).Settings));

        var direct = With(false, false);
        SettingsReset.ResetAll(direct);
        Assert.Equal((true, true), MemoOf(direct));
    }

    [Fact]
    public void Memo_tab_has_its_shortcut_and_existing_section_values_do_not_change()
    {
        Assert.Equal([HotkeyAction.ToggleMemo], SettingsReset.HotkeysOf(SettingsSection.Memo)); // V1.13.0
        var expected = new[]
        {
            SettingsSection.General, SettingsSection.CursorHighlight, SettingsSection.ClickEffect, SettingsSection.Laser,
            SettingsSection.Magnifier, SettingsSection.KeyDisplay, SettingsSection.Pen,
        };
        for (var i = 0; i < expected.Length; i++) Assert.Equal(i, (int)expected[i]);
        Assert.Equal(7, (int)SettingsSection.Memo);
        Assert.Equal(SettingsSection.Memo, Enum.GetValues<SettingsSection>()[^1]);
    }

    [Fact]
    public void Other_tabs_reset_and_revert_do_not_touch_memo()
    {
        foreach (var section in Enum.GetValues<SettingsSection>().Where(s => s != SettingsSection.Memo))
        {
            var current = With(false, false);
            var reset = new SettingsEditSession(current, false, KeyDisplayMode.Off);
            reset.ResetSection(section);
            Assert.Equal((false, false), MemoOf(reset.Build(current, false, KeyDisplayMode.Off).Settings));

            var revert = new SettingsEditSession(current, false, KeyDisplayMode.Off);
            revert.RevertSection(section);
            Assert.Equal((false, false), MemoOf(revert.Build(current, false, KeyDisplayMode.Off).Settings));
        }
    }

    // ---- M20 の 3・4: 位置・大きさと文字サイズの記憶 ----

    private static AppSettings WithMemoState(double? fontSize = 32, bool remember = true)
    {
        var s = new AppSettings();
        s.Memo.RememberFontSize = remember;
        s.Memo.FontSize = fontSize;
        s.Memo.Window = new MemoWindowSettings { Left = -1500, Top = 120, Width = 900.5, Height = 180, Scale = 1.5 };
        return s;
    }

    private static void AssertMemoState(AppSettings s, double? fontSize, int left, int top, double width, double height, double? scale = 1.5)
    {
        Assert.Equal(fontSize, s.Memo.FontSize);
        Assert.NotNull(s.Memo.Window);
        Assert.Equal((left, top, width, height, scale),
            (s.Memo.Window!.Left, s.Memo.Window.Top, s.Memo.Window.Width, s.Memo.Window.Height, s.Memo.Window.Scale));
    }

    [Fact]
    public void Memo_window_and_font_size_round_trip_in_settings_json()
    {
        var s = WithMemoState(remember: false);
        var json = SaveToJson(s);
        var memo = JsonNode.Parse(json)!["memo"]!.AsObject();
        Assert.Equal(32, (double)memo["fontSize"]!);
        Assert.False((bool)memo["rememberFontSize"]!);
        Assert.Equal(-1500, (int)memo["window"]!["left"]!);
        Assert.Equal(1.5, (double)memo["window"]!["scale"]!);

        var loaded = LoadJson(json);
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.Empty(loaded.Corrections);
        Assert.False(loaded.Settings.Memo.RememberFontSize);
        AssertMemoState(loaded.Settings, 32, -1500, 120, 900.5, 180);
    }

    [Fact]
    public void Old_settings_without_memo_state_load_as_not_saved()
    {
        foreach (var result in new[] { LoadJson(Version1110Json), LoadWith(root => root["memo"] = new JsonObject { ["showWhitespace"] = true, ["showWrapMarks"] = true }) })
        {
            Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
            Assert.Empty(result.Corrections);
            Assert.True(result.Settings.Memo.RememberFontSize);
            Assert.Null(result.Settings.Memo.FontSize);
            Assert.Null(result.Settings.Memo.Window);
        }
    }

    [Theory]
    [InlineData("25", 24d, true)]      // 段に無い値は最も近い段
    [InlineData("23", 22d, true)]      // 中間は小さい方
    [InlineData("48", 48d, false)]
    [InlineData("12", 12d, false)]
    [InlineData("60", null, true)]     // 範囲の外は未保存（22）
    [InlineData("0", null, true)]
    [InlineData("-3", null, true)]
    [InlineData("null", null, false)]
    public void Saved_font_size_is_snapped_to_a_step_or_dropped(string value, double? expected, bool corrected)
    {
        var result = LoadWith(root => root["memo"]!["fontSize"] = JsonNode.Parse(value));
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Equal(expected, result.Settings.Memo.FontSize);
        Assert.Equal(corrected, result.Corrections.Contains("memo.fontSize"));
    }

    [Theory]
    [InlineData(0, 0, 0, 200)]
    [InlineData(0, 0, 800, -1)]
    [InlineData(0, 0, 20001, 200)]
    [InlineData(2_000_000, 0, 800, 200)]
    [InlineData(0, -2_000_000, 800, 200)]
    public void Invalid_saved_window_is_dropped_and_reported(int left, int top, double width, double height)
    {
        var result = LoadWith(root => root["memo"]!["window"] = new JsonObject { ["left"] = left, ["top"] = top, ["width"] = width, ["height"] = height });
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Null(result.Settings.Memo.Window);
        Assert.Contains("memo.window", result.Corrections);
    }

    [Fact]
    public void Saved_window_without_scale_loads_as_before_and_is_written_without_it()
    {
        // 旧設定・確認版の設定（scale なし）は補正なしで読み、推定に任せる。scale が無い窓は scale を書き出さない（R2）。
        var result = LoadWith(root => root["memo"]!["window"] = new JsonObject { ["left"] = 10, ["top"] = 20, ["width"] = 800, ["height"] = 160 });
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Empty(result.Corrections);
        AssertMemoState(result.Settings, null, 10, 20, 800, 160, null);
        var window = JsonNode.Parse(SaveToJson(result.Settings))!["memo"]!["window"]!.AsObject();
        Assert.Equal(["height", "left", "top", "width"], window.Select(p => p.Key).Order().ToArray());
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.49)]
    [InlineData(5.01)]
    [InlineData(-1.5)]
    public void Invalid_saved_scale_is_dropped_but_the_window_is_kept(double scale)
    {
        var result = LoadWith(root => root["memo"]!["window"] = new JsonObject { ["left"] = 10, ["top"] = 20, ["width"] = 800, ["height"] = 160, ["scale"] = scale });
        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.Contains("memo.window.scale", result.Corrections);
        Assert.DoesNotContain("memo.window", result.Corrections);
        AssertMemoState(result.Settings, null, 10, 20, 800, 160, null);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.75)]
    [InlineData(5.0)]
    public void Valid_saved_scale_is_kept(double scale)
    {
        var result = LoadWith(root => root["memo"]!["window"] = new JsonObject { ["left"] = 10, ["top"] = 20, ["width"] = 800, ["height"] = 160, ["scale"] = scale });
        Assert.Empty(result.Corrections);
        AssertMemoState(result.Settings, null, 10, 20, 800, 160, scale);
    }

    [Fact]
    public void Initial_font_size_follows_remember_setting()
    {
        Assert.Equal(32, MemoText.InitialFontSize(true, 32));
        Assert.Equal(22, MemoText.InitialFontSize(false, 32)); // OFF は 22（保存値は消さない）
        Assert.Equal(22, MemoText.InitialFontSize(true, null));
        Assert.Equal(24, MemoText.InitialFontSize(true, 25));
        Assert.Equal(22, MemoText.InitialFontSize(true, 100));
        Assert.Equal(22, MemoText.InitialFontSize(true, double.NaN));
        Assert.Null(MemoText.NormalizeSavedFontSize(double.PositiveInfinity));
    }

    [Fact]
    public void Remember_off_keeps_the_saved_font_size_through_apply()
    {
        var current = WithMemoState();
        var edit = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        edit.Settings.Memo.RememberFontSize = false;
        var built = edit.Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.False(built.Memo.RememberFontSize);
        Assert.Equal(32, built.Memo.FontSize);
    }

    [Fact]
    public void Export_omits_memo_window_and_font_size_but_has_remember_setting()
    {
        var export = Export(WithMemoState(remember: false));
        var memo = export["settings"]!["memo"]!.AsObject();
        Assert.Null(memo["window"]);
        Assert.Null(memo["fontSize"]);
        Assert.False((bool)memo["rememberFontSize"]!);
        Assert.False(export["settings"]!.AsObject().ContainsKey("controlPanel"));
    }

    [Fact]
    public void Import_does_not_change_memo_window_or_font_size()
    {
        var current = WithMemoState(fontSize: 18);
        // 手で書き足したエクスポートの窓・文字サイズも使わない。記憶の設定は読み込む。
        var export = Export(new AppSettings(), root =>
        {
            root["settings"]!["memo"]!["window"] = new JsonObject { ["left"] = 5, ["top"] = 6, ["width"] = 700, ["height"] = 300, ["scale"] = 2.0 };
            root["settings"]!["memo"]!["fontSize"] = 40;
            root["settings"]!["memo"]!["rememberFontSize"] = false;
        });
        var edit = ImportInto(current, export);
        var built = edit.Build(current, false, KeyDisplayMode.Off).Settings;
        AssertMemoState(built, 18, -1500, 120, 900.5, 180);
        Assert.False(built.Memo.RememberFontSize);
    }

    [Fact]
    public void Resets_and_reverts_keep_memo_window_and_font_size()
    {
        var current = WithMemoState(remember: false);
        current.Memo.ShowWhitespace = false;

        var all = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        all.ResetAll();
        var builtAll = all.Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.True(builtAll.Memo.ShowWhitespace);
        Assert.True(builtAll.Memo.RememberFontSize); // 記憶の設定は既定（ON）へ戻る
        AssertMemoState(builtAll, 32, -1500, 120, 900.5, 180);

        var direct = WithMemoState(remember: false);
        SettingsReset.ResetAll(direct);
        Assert.True(direct.Memo.RememberFontSize);
        AssertMemoState(direct, 32, -1500, 120, 900.5, 180);

        var tab = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        tab.ResetSection(SettingsSection.Memo);
        AssertMemoState(tab.Build(current, false, KeyDisplayMode.Off).Settings, 32, -1500, 120, 900.5, 180);

        var revert = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        revert.Settings.Memo.RememberFontSize = true;
        revert.RevertSection(SettingsSection.Memo);
        var builtRevert = revert.Build(current, false, KeyDisplayMode.Off).Settings;
        Assert.False(builtRevert.Memo.RememberFontSize);
        AssertMemoState(builtRevert, 32, -1500, 120, 900.5, 180);
    }

    [Fact]
    public void Memo_state_saved_while_settings_are_open_is_kept_and_is_not_a_change()
    {
        var opened = WithMemoState();
        var edit = new SettingsEditSession(opened, false, KeyDisplayMode.Off);
        // 設定画面を開いている間にメモを動かし、文字サイズを変えた（AppHost が確定済みの設定に保存する）。
        var current = WithMemoState(fontSize: 40);
        current.Memo.Window = new MemoWindowSettings { Left = 10, Top = 20, Width = 500, Height = 150 };
        Assert.False(edit.HasChanges(current, false, KeyDisplayMode.Off));
        var built = edit.Build(current, false, KeyDisplayMode.Off).Settings;
        AssertMemoState(built, 40, 10, 20, 500, 150, null);
        // 記憶の設定は設定画面の値として扱う。
        edit.Settings.Memo.RememberFontSize = false;
        Assert.True(edit.HasChanges(current, false, KeyDisplayMode.Off));
    }

    // ---- (d) 状態 ----

    [Fact]
    public void Memo_state_starts_off_and_is_independent_of_saved_settings()
    {
        var s = With(false, false);
        s.General.MasterEnabled = false;
        var state = PresenterState.FromSettings(s);
        Assert.False(state.MemoVisible);
        Assert.False(state.MemoPinned);
    }

    [Fact]
    public void Memo_changes_are_notified_as_memo_kind_without_saving()
    {
        var state = PresenterState.FromSettings(new AppSettings());
        var events = new List<StateChangedEventArgs>();
        state.Changed += (_, e) => events.Add(e);

        state.SetMemo(true);
        state.SetMemo(true); // 同じ値は通知しない
        state.SetMemoPinned(true);
        state.SetMemoPinned(false);
        state.SetMemo(false);

        Assert.Equal(4, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(StateChangeKind.Memo, e.Kind);
            Assert.False(e.PersistSettings);
        });
    }

    [Fact]
    public void Existing_operations_are_notified_as_general_kind()
    {
        var state = PresenterState.FromSettings(new AppSettings());
        var kinds = new List<(StateChangeKind Kind, bool Persist)>();
        state.Changed += (_, e) => kinds.Add((e.Kind, e.PersistSettings));
        state.SetCursorHighlight(!state.CursorHighlightEnabled);
        state.SetMagnifier(true);
        state.ToggleKeyDisplay();
        state.SetMaster(false);
        Assert.Equal(
            [(StateChangeKind.General, true), (StateChangeKind.General, false), (StateChangeKind.General, false), (StateChangeKind.General, true)],
            kinds);
        Assert.Equal(StateChangeKind.General, new StateChangedEventArgs(true).Kind);
    }

    [Fact]
    public void Memo_state_is_not_written_to_settings_and_not_changed_by_master()
    {
        var settings = new AppSettings();
        var before = SaveToJson(settings);
        var state = PresenterState.FromSettings(settings);
        state.SetMemo(true);
        state.SetMemoPinned(true);
        state.WriteTo(settings);
        Assert.Equal(before, SaveToJson(settings));

        state.SetMaster(false);
        Assert.True(state.MemoVisible);
        Assert.True(state.MemoPinned);
        state.SetMaster(true);
        Assert.True(state.MemoVisible);
    }

    // ---- (e) MemoText ----

    [Theory]
    [InlineData(' ', MemoWhitespaceKind.Space)]
    [InlineData('\t', MemoWhitespaceKind.Tab)]
    [InlineData('　', MemoWhitespaceKind.IdeographicSpace)]
    [InlineData(' ', MemoWhitespaceKind.NoBreakSpace)]
    [InlineData('a', MemoWhitespaceKind.None)]
    [InlineData('\r', MemoWhitespaceKind.None)]
    [InlineData('\n', MemoWhitespaceKind.None)]
    [InlineData(' ', MemoWhitespaceKind.None)] // 他の空白は対象外
    public void Classify_marks_only_the_four_whitespace_kinds(char c, MemoWhitespaceKind expected)
    {
        Assert.Equal(expected, MemoText.Classify(c));
    }

    [Fact]
    public void Surrogate_halves_are_not_whitespace()
    {
        const string text = "😀 x"; // 試験用の文字 G
        Assert.True(char.IsSurrogatePair(text[0], text[1]));
        Assert.Equal(MemoWhitespaceKind.None, MemoText.Classify(text[0]));
        Assert.Equal(MemoWhitespaceKind.None, MemoText.Classify(text[1]));
        Assert.Equal(MemoWhitespaceKind.Space, MemoText.Classify(text[2]));
    }

    [Theory]
    [InlineData("abcdef", 0, false)]     // 先頭
    [InlineData("ab\ncd", 3, false)]     // LF の直後
    [InlineData("ab\rcd", 3, false)]     // CR の直後
    [InlineData("ab\r\ncd", 4, false)]   // CRLF の直後
    [InlineData("ab\r\n\r\ncd", 6, false)] // 空行の後
    [InlineData("abcdef", 3, true)]      // それ以外（自動の折り返し）
    [InlineData("ab cd", 3, true)]       // 空白の後の折り返し
    [InlineData("ab", 5, false)]         // 範囲外
    [InlineData("ab\n", 3, false)]       // 末尾の改行の後の行
    public void Continuation_line_is_only_a_line_not_after_a_line_break(string text, int lineStart, bool expected)
    {
        Assert.Equal(expected, MemoText.IsContinuationLine(text, lineStart));
    }

    [Fact]
    public void Paste_limit_counts_utf16_units_and_replaced_selection()
    {
        const int max = MemoText.MaxLength;
        Assert.Equal(100_000, max);
        Assert.True(MemoText.CanPaste(max - 10, 0, 10));      // ちょうど
        Assert.False(MemoText.CanPaste(max - 10, 0, 11));     // ＋1
        Assert.True(MemoText.CanPaste(max - 5, 5, 10));       // 選択の置き換えで収まる
        Assert.True(MemoText.CanPaste(0, 0, 0));              // 空
        Assert.True(MemoText.CanPaste(max, max, max));        // 全体の置き換え
        Assert.False(MemoText.CanPaste(max - 1, 0, "😀 x".Length)); // 絵文字は 2 単位: 4
        Assert.Equal(4, "😀 x".Length);
        Assert.Equal(3, "a\r\nb".Length - 1);                 // CRLF は 2 単位
        Assert.True(MemoText.CanPaste(max - 4, 0, "a\r\nb".Length));
        Assert.False(MemoText.CanPaste(max - 3, 0, "a\r\nb".Length));
        Assert.False(MemoText.CanPaste(10, 11, 0));           // 不正な選択
        Assert.False(MemoText.CanPaste(-1, 0, 0));
    }

    [Fact]
    public void Font_steps_go_one_step_and_stop_at_the_ends()
    {
        Assert.Equal([12d, 14, 16, 18, 20, 22, 24, 28, 32, 36, 40, 48], MemoText.FontSizes);
        Assert.Equal(22, MemoText.DefaultFontSize);
        Assert.Equal(24, MemoText.StepFontSize(22, 1));
        Assert.Equal(20, MemoText.StepFontSize(22, -1));
        Assert.Null(MemoText.StepFontSize(48, 1));
        Assert.Null(MemoText.StepFontSize(12, -1));
        Assert.Equal(40, MemoText.StepFontSize(48, -1));
        Assert.Equal(14, MemoText.StepFontSize(12, 1));
        // 段に無い値は最も近い段から（同じ距離なら小さい方）。
        Assert.Equal(28, MemoText.StepFontSize(25, 1));  // 最も近いのは 24
        Assert.Equal(24, MemoText.StepFontSize(23, 1));  // 22 と 24 の中間は 22
        Assert.Equal(40, MemoText.StepFontSize(60, -1)); // 範囲の外は端の段から
        Assert.Null(MemoText.StepFontSize(60, 1));
        Assert.Null(MemoText.StepFontSize(22, 0));
        Assert.Null(MemoText.StepFontSize(double.NaN, 1));
    }

    [Theory]
    [InlineData(22, true)]
    [InlineData(24, false)]
    [InlineData(12, false)]
    [InlineData(48, false)]
    public void Reset_button_is_off_only_at_the_default_font_size(double size, bool isDefault)
    {
        // M21: ［↺］は既定値（22）で押せず、それ以外で押せて 22 に戻す。
        Assert.Equal(isDefault, MemoText.IsDefaultFontSize(size));
        Assert.Equal(22, MemoText.DefaultFontSize);
        Assert.Equal(128, WindowPlacement.MemoMinHeightDip);
    }

    // ---- (f) 配置 ----

    [Theory]
    [InlineData(1.0, 0, 0, 1920, 1040, 912, 8, 1000, 200)]
    [InlineData(1.5, 0, 0, 2560, 1400, 1048, 12, 1500, 300)]
    [InlineData(2.0, 0, 0, 3840, 2080, 1824, 16, 2000, 400)]
    [InlineData(1.0, -1920, -300, 1920, 1040, -1008, -292, 1000, 200)] // 負の座標の画面
    [InlineData(1.0, 0, 0, 800, 600, 8, 8, 784, 200)]                 // 1000 DIP より狭い
    [InlineData(1.5, 100, 0, 1200, 900, 112, 12, 1176, 300)]
    [InlineData(1.0, 0, 0, 250, 1000, 2, 8, 240, 200)]                // 余白込みで収まらない: 右の余白を縮める
    [InlineData(1.0, 10, 20, 200, 100, 10, 20, 240, 128)]             // 最小の大きさより狭い: 左上に合わせる（M21 で最小の高さ 128）
    [InlineData(1.0, 2560, 113, 1920, 1020, 3472, 121, 1000, 200)]    // 右の画面（M20 の 2）
    public void Memo_initial_is_top_right_of_the_work_area(double scale, int wl, int wt, int ww, int wh, int l, int t, int w, int h)
    {
        Assert.Equal(new RectInt(l, t, w, h), WindowPlacement.MemoInitial(new RectInt(wl, wt, ww, wh), scale));
    }

    [Fact]
    public void Memo_initial_keeps_a_given_size_within_the_work_area()
    {
        var work = new RectInt(0, 0, 1920, 1040);
        Assert.Equal(new RectInt(1312, 8, 600, 150), WindowPlacement.MemoInitial(work, 1.0, new SizeInt(600, 150)));
        // 作業領域より大きい窓は作業領域いっぱいまで縮める（最小の大きさ未満にはしない）。
        Assert.Equal(new RectInt(0, 0, 1920, 1040), WindowPlacement.MemoInitial(work, 1.0, new SizeInt(3000, 2000)));
        Assert.Equal(new RectInt(1672, 8, 240, 128), WindowPlacement.MemoInitial(work, 1.0, new SizeInt(100, 50)));
        Assert.Equal(new SizeInt(360, 192), WindowPlacement.MemoMinSize(1.5));
    }

    // ---- M20 の 3: 保存した位置・大きさからの最初の表示 ----

    /// <summary>2560×1440（100%）の主画面と、右に 1920×1080（125%）の画面（工程 D の 2 画面の試験と同じ配置）。</summary>
    private static readonly IReadOnlyList<MonitorArea> TwoScreens =
    [
        new MonitorArea(new RectInt(0, 0, 2560, 1440), new RectInt(0, 0, 2560, 1392), true),
        new MonitorArea(new RectInt(2560, 113, 2400, 1350), new RectInt(2560, 113, 2400, 1302), false),
    ];

    [Fact]
    public void Saved_rect_that_is_visible_is_used_as_is()
    {
        var work = new RectInt(0, 0, 2560, 1392);
        var r = WindowPlacement.MemoFromSaved(300, 400, 800, 150, 1.0, TwoScreens, work, 1.0, out var visible);
        Assert.True(visible);
        Assert.Equal(new RectInt(300, 400, 800, 150), r);
        // 2 画面目（125%）に保存した窓は、その画面の拡大率で物理にする。
        var second = WindowPlacement.MemoFromSaved(3000, 300, 800, 160, 1.25, TwoScreens, work, 1.0, out visible);
        Assert.True(visible);
        Assert.Equal(new RectInt(3000, 300, 1000, 200), second);
    }

    [Fact]
    public void Saved_rect_partly_outside_is_fitted_into_the_most_overlapping_work_area()
    {
        var work = new RectInt(0, 0, 2560, 1392);
        // 主画面の下端からはみ出す（200×60 以上は重なる）: 位置を作業領域の中へ。
        var r = WindowPlacement.MemoFromSaved(1000, 1300, 800, 200, 1.0, TwoScreens, work, 1.0, out var visible);
        Assert.True(visible);
        Assert.Equal(new RectInt(1000, 1192, 800, 200), r);
    }

    [Fact]
    public void Saved_rect_on_a_missing_screen_goes_to_the_top_right_with_the_saved_size()
    {
        IReadOnlyList<MonitorArea> onlyPrimary = [TwoScreens[0]];
        var work = onlyPrimary[0].WorkArea;
        // 2 画面目で閉じて、2 画面目が無い状態で起動した（保存の拡大率が分からないので対象の画面の拡大率で物理にする）。
        var r = WindowPlacement.MemoFromSaved(3000, 300, 800, 160, 1.0, onlyPrimary, work, 1.0, out var visible);
        Assert.False(visible);
        Assert.Equal(new RectInt(2560 - 800 - 8, 8, 800, 160), r);
        // 大きさは作業領域に収める。
        var big = WindowPlacement.MemoFromSaved(-5000, -5000, 4000, 3000, 1.0, onlyPrimary, work, 1.5, out visible);
        Assert.False(visible);
        Assert.Equal(new RectInt(0, 0, 2560, 1392), big);
        // 画面の一覧が取れないときも初期の位置。
        var none = WindowPlacement.MemoFromSaved(300, 400, 800, 150, 1.0, [], work, 1.0, out visible);
        Assert.False(visible);
        Assert.Equal(new RectInt(1752, 8, 800, 150), none);
    }

    [Fact]
    public void Saved_rect_with_a_top_strip_outside_every_work_area_is_not_visible()
    {
        // 上の 32 px が作業領域に入らない（タイトルの代わりの判定。操作パネルと同じ）。
        var work = new RectInt(0, 0, 2560, 1392);
        var r = WindowPlacement.MemoFromSaved(500, -100, 800, 200, 1.0, TwoScreens, work, 1.0, out var visible);
        Assert.False(visible);
        Assert.Equal(new RectInt(2560 - 800 - 8, 8, 800, 200), r);
    }

    // ---- 工程 F の R2: 保存時の拡大率の推定（保存形式は変えない） ----

    /// <summary>レビューの例: 左 2560×1440（100%）、右は x=2560 から（150%）。</summary>
    private static readonly IReadOnlyList<(RectInt Bounds, double Scale)> LeftNormalRightLarge =
    [
        (new RectInt(0, 0, 2560, 1440), 1.0),
        (new RectInt(2560, 0, 3840, 2160), 1.5),
    ];

    private static readonly IReadOnlyList<(RectInt Bounds, double Scale)> TwoScreensWithScale =
    [
        (TwoScreens[0].Bounds, 1.0),
        (TwoScreens[1].Bounds, 1.25),
    ];

    [Fact]
    public void Saved_scale_is_the_screen_whose_own_scale_puts_the_center_on_it()
    {
        // 右の 125% の画面だけにある窓（1000×200 px を 800×160 DIP で保存）: 操作パネルが左（100%）でも 125% を選ぶ。
        Assert.Equal(1.25, WindowPlacement.MemoSavedScale(3000, 300, 800, 160, TwoScreensWithScale, 1.0));
        // 左だけにある窓は 100%（パネルが右でも）。
        Assert.Equal(1.0, WindowPlacement.MemoSavedScale(300, 400, 800, 150, TwoScreensWithScale, 1.25));
        // 境界をまたぐ窓: 左端 2300、800×160 DIP。100% なら中心 2700（右の画面の中で矛盾）、125% なら中心 2800（矛盾しない）→ 125%。
        Assert.Equal(1.25, WindowPlacement.MemoSavedScale(2300, 300, 800, 160, TwoScreensWithScale, 1.0));
    }

    [Fact]
    public void Saved_scale_differs_from_the_old_guess_only_with_a_third_screen()
    {
        // 従来の推定（対象の画面の拡大率で中心を求め、その中心がある画面の拡大率）が誤る例。操作パネルは 3 台目（200%）。
        // 左（100%）の (1800,300) 1000×200 px の窓は中心 2300 で 1000×200 DIP と保存される。従来は 200% で中心 2800 → 右（150%）を選び 1500 px にした。
        IReadOnlyList<(RectInt Bounds, double Scale)> three =
        [
            (new RectInt(0, 0, 2560, 1440), 1.0),
            (new RectInt(2560, 0, 3840, 2160), 1.5),
            (new RectInt(0, 2160, 3840, 2160), 2.0),
        ];
        Assert.Equal(1.0, WindowPlacement.MemoSavedScale(1800, 300, 1000, 200, three, 2.0));
    }

    [Theory]
    // レビューの R2 の例: (1960,300) 1000×200 DIP は、左 100% の 1000×200 px（中心 2460）と右 150% の 1500×300 px（中心 2710）の
    // どちらでも保存値が同じ。保存値だけでは決まらないため、対象の画面（操作パネル）の拡大率と同じ方を選ぶ（従来と同じ。保留の項目）。
    [InlineData(1.0, 1.0)]
    [InlineData(1.5, 1.5)]
    public void Ambiguous_saved_scale_prefers_the_target_screen(double target, double expected)
    {
        Assert.Equal(expected, WindowPlacement.MemoSavedScale(1960, 300, 1000, 200, LeftNormalRightLarge, target));
    }

    [Fact]
    public void Ambiguous_saved_scale_without_the_target_scale_takes_the_first_consistent_screen()
    {
        // 対象の画面の拡大率（2.0）がどちらとも違う: 一覧の先頭の矛盾しない画面（100%）。
        Assert.Equal(1.0, WindowPlacement.MemoSavedScale(1960, 300, 1000, 200, LeftNormalRightLarge, 2.0));
    }

    [Fact]
    public void Saved_scale_falls_back_when_no_screen_is_consistent()
    {
        // 保存した画面が無い（構成が変わった）: 対象の拡大率で求めた中心がある画面も無ければ、対象の拡大率。
        IReadOnlyList<(RectInt Bounds, double Scale)> onlyPrimary = [TwoScreensWithScale[0]];
        Assert.Equal(1.0, WindowPlacement.MemoSavedScale(3000, 300, 800, 160, onlyPrimary, 1.0));
        Assert.Equal(1.5, WindowPlacement.MemoSavedScale(-5000, -5000, 800, 160, onlyPrimary, 1.5));
        Assert.Equal(1.0, WindowPlacement.MemoSavedScale(300, 400, 800, 150, [], 1.0));
        Assert.Equal(1.0, WindowPlacement.MemoSavedScale(300, 400, 800, 150, [], double.NaN));
    }

    [Fact]
    public void Saved_scale_roundtrip_from_capture_to_restore()
    {
        // 保存（中心の画面の拡大率で割る）から復元の選択まで: 右の 125% の画面で 1250×250 px の窓 → 1000×200 DIP → 1250×250 px。
        var (left, top, w, h) = (3100, 300, 1250, 250);
        var captureScale = TwoScreensWithScale.First(m => m.Bounds.Contains(new PointInt(left + w / 2, top + h / 2))).Scale;
        var (wDip, hDip) = (Math.Round(w / captureScale, 2), Math.Round(h / captureScale, 2));
        var scale = WindowPlacement.MemoSavedScale(left, top, wDip, hDip, TwoScreensWithScale, 1.0);
        var r = WindowPlacement.MemoFromSaved(left, top, wDip, hDip, scale, TwoScreens, TwoScreens[0].WorkArea, 1.0, out var visible);
        Assert.True(visible);
        Assert.Equal(new RectInt(left, top, w, h), r);
    }

    // ---- R2 の保存項目 memo.window.scale ----

    /// <summary>レビューの例の作業領域（<see cref="LeftNormalRightLarge"/> と同じ範囲）。</summary>
    private static readonly IReadOnlyList<MonitorArea> LeftNormalRightLargeAreas =
    [
        new MonitorArea(new RectInt(0, 0, 2560, 1440), new RectInt(0, 0, 2560, 1400), true),
        new MonitorArea(new RectInt(2560, 0, 3840, 2160), new RectInt(2560, 0, 3840, 2100), false),
    ];

    [Theory]
    // レビューの R2 の例: 右 150% の画面に中心がある 1500×300 px の窓（(1960,300)、1000×200 DIP）。操作パネルが左（100%）でも右（150%）でも
    // 1500×300 px に戻し、重なりの大きい右の作業領域に収める（M12。境界をまたぐ窓は 1 つの画面に収める）。
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void Stored_scale_restores_the_ambiguous_window_exactly(double target)
    {
        var scale = WindowPlacement.MemoRestoreScale(1.5, 1960, 300, 1000, 200, LeftNormalRightLarge, target);
        Assert.Equal(1.5, scale);
        var work = target == 1.0 ? LeftNormalRightLargeAreas[0].WorkArea : LeftNormalRightLargeAreas[1].WorkArea;
        var r = WindowPlacement.MemoFromSaved(1960, 300, 1000, 200, scale, LeftNormalRightLargeAreas, work, target, out var visible);
        Assert.True(visible);
        Assert.Equal(new RectInt(2560, 300, 1500, 300), r);
        // 同じ位置・大きさで左（100%）に中心があった窓は 1000×200 px に戻り、左に収まる（保存値が無いと区別できなかった組）。
        var left = WindowPlacement.MemoFromSaved(1960, 300, 1000, 200,
            WindowPlacement.MemoRestoreScale(1.0, 1960, 300, 1000, 200, LeftNormalRightLarge, target), LeftNormalRightLargeAreas, work, target, out _);
        Assert.Equal(new RectInt(1560, 300, 1000, 200), left);
    }

    [Fact]
    public void Stored_scale_with_the_scales_reversed()
    {
        // 左 150%・右 100%（境界 x=3840）で、右に中心がある 1000×200 px の窓を (3400,300) に保存（1000×200 DIP、scale 1.0）。
        // 対象の画面の拡大率によらず 1000×200 px で、重なりの大きい右に収める。
        IReadOnlyList<(RectInt Bounds, double Scale)> reversed = [(new RectInt(0, 0, 3840, 2160), 1.5), (new RectInt(3840, 0, 2560, 1440), 1.0)];
        IReadOnlyList<MonitorArea> areas = [new MonitorArea(reversed[0].Bounds, reversed[0].Bounds, true), new MonitorArea(reversed[1].Bounds, reversed[1].Bounds, false)];
        foreach (var target in new[] { 1.5, 1.0 })
        {
            var scale = WindowPlacement.MemoRestoreScale(1.0, 3400, 300, 1000, 200, reversed, target);
            var r = WindowPlacement.MemoFromSaved(3400, 300, 1000, 200, scale, areas, areas[0].WorkArea, target, out var visible);
            Assert.True(visible);
            Assert.Equal(new RectInt(3840, 300, 1000, 200), r);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.2)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Missing_or_invalid_stored_scale_falls_back_to_the_estimate(double? stored)
    {
        Assert.Equal(WindowPlacement.MemoSavedScale(1960, 300, 1000, 200, LeftNormalRightLarge, 1.0),
            WindowPlacement.MemoRestoreScale(stored, 1960, 300, 1000, 200, LeftNormalRightLarge, 1.0));
        Assert.Equal(1.25, WindowPlacement.MemoRestoreScale(stored, 3000, 300, 800, 160, TwoScreensWithScale, 1.0));
    }

    [Fact]
    public void Stored_scale_window_on_a_removed_screen_returns_to_the_top_right_of_the_target()
    {
        // 右の 150% の画面で保存した窓。その画面を外すと見えないので、対象の画面（左・100%）の右上に、対象の拡大率で 1000×200 px。
        IReadOnlyList<MonitorArea> onlyLeft = [LeftNormalRightLargeAreas[0]];
        IReadOnlyList<(RectInt Bounds, double Scale)> onlyLeftScale = [LeftNormalRightLarge[0]];
        var work = onlyLeft[0].WorkArea;
        var scale = WindowPlacement.MemoRestoreScale(1.5, 3000, 300, 1000, 200, onlyLeftScale, 1.0);
        var r = WindowPlacement.MemoFromSaved(3000, 300, 1000, 200, scale, onlyLeft, work, 1.0, out var visible);
        Assert.False(visible);
        Assert.Equal(WindowPlacement.MemoInitial(work, 1.0, new SizeInt(1000, 200)), r);
    }

    // ---- 工程 F の R1: IME の組成中の旗 ----

    [Fact]
    public void Composition_stays_on_through_repeated_updates_until_commit()
    {
        // 工程 F の実測（Microsoft IME）: 開始 0 → 更新 1・2・3 → 確定。IMM の照会は組成中も 0 を返すが、旗には使わない。
        var c = new MemoComposition();
        Assert.False(c.IsComposing);
        c.Started();
        Assert.True(c.IsComposing);
        foreach (var length in new[] { 1, 2, 3, 3, 2 }) // 変換（Space）で長さが減っても組成中
        {
            c.Updated(length);
            Assert.True(c.IsComposing);
        }
        c.Completed(); // Enter の確定（PreviewTextInput）
        Assert.False(c.IsComposing);
    }

    [Fact]
    public void Composition_ends_on_an_empty_update_cancel_or_focus_loss()
    {
        var c = new MemoComposition();
        // Esc の取り消し・Backspace で全部消した: 長さ 0 の更新で下り、続く空の確定でも下りたまま。
        c.Started();
        c.Updated(2);
        c.Updated(0);
        Assert.False(c.IsComposing);
        c.Completed();
        Assert.False(c.IsComposing);
        // 長さ 0 の更新の後に文字が戻る更新が来たら立て直す（旗の取りこぼしを残さない）。
        c.Updated(1);
        Assert.True(c.IsComposing);
        // 本文のフォーカスの喪失（右クリック・他の窓のクリック）で下りる。
        c.LostFocus();
        Assert.False(c.IsComposing);
        // 開始の直後の空の確定（取り消し）でも下りる。
        c.Started();
        c.Completed();
        Assert.False(c.IsComposing);
    }

    private static readonly IReadOnlyList<MonitorArea> OneScreen =
        [new MonitorArea(new RectInt(0, 0, 1920, 1080), new RectInt(0, 0, 1920, 1040), true)];

    [Fact]
    public void Ensure_visible_or_fits_a_window_overlapping_200_by_60()
    {
        var window = new RectInt(1720, 980, 500, 200); // 作業領域と 200×60 重なる
        var fallback = new RectInt(460, 8, 500, 200);
        var result = WindowPlacement.EnsureVisibleOr(window, OneScreen, fallback);
        Assert.Equal(new RectInt(1420, 840, 500, 200), result);
    }

    [Fact]
    public void Ensure_visible_or_uses_the_fallback_for_a_window_overlapping_100_by_30()
    {
        var window = new RectInt(1820, 1010, 500, 200); // 作業領域と 100×30 だけ重なる
        var fallback = new RectInt(460, 8, 500, 200);
        Assert.Equal(fallback, WindowPlacement.EnsureVisibleOr(window, OneScreen, fallback));
        Assert.Equal(fallback, WindowPlacement.EnsureVisibleOr(new RectInt(10_000, 0, 500, 200), OneScreen, fallback));
    }

    [Theory]
    [InlineData(100, 100, 600, 300)]
    [InlineData(-100, 50, 600, 300)]
    [InlineData(1500, 900, 600, 300)]
    public void Ensure_visible_or_matches_ensure_visible_for_visible_windows(int l, int t, int w, int h)
    {
        var window = new RectInt(l, t, w, h);
        Assert.Equal(WindowPlacement.EnsureVisible(window, OneScreen),
            WindowPlacement.EnsureVisibleOr(window, OneScreen, new RectInt(0, 0, 1, 1)));
    }

    [Fact]
    public void Ensure_visible_or_does_not_shrink_below_the_minimum_size()
    {
        IReadOnlyList<MonitorArea> small = [new MonitorArea(new RectInt(0, 0, 200, 100), new RectInt(0, 0, 200, 100), true)];
        var result = WindowPlacement.EnsureVisibleOr(new RectInt(0, 0, 600, 300), small, new RectInt(0, 0, 1, 1), new SizeInt(240, 112));
        Assert.Equal(new RectInt(0, 0, 240, 112), result);
        // 既存の EnsureVisible（操作パネル）の結果は変わらない。
        Assert.Equal(new RectInt(0, 0, 200, 100), WindowPlacement.EnsureVisible(new RectInt(0, 0, 600, 300), small));
    }

    // ---- (g) MemoExitGuard ----

    [Fact]
    public void Exit_without_text_does_not_confirm()
    {
        var guard = new MemoExitGuard();
        Assert.Equal(MemoExitStep.Proceed, guard.RequestExit(0));
        Assert.False(guard.IsConfirming);
    }

    [Fact]
    public void Exit_with_only_whitespace_confirms()
    {
        var guard = new MemoExitGuard();
        Assert.True(MemoExitGuard.HasText(" ".Length));
        Assert.True(MemoExitGuard.HasText("\r\n".Length));
        Assert.Equal(MemoExitStep.Confirm, guard.RequestExit(" ".Length));
        Assert.True(guard.IsConfirming);
    }

    [Fact]
    public void Requests_while_confirming_an_exit_are_ignored_until_released()
    {
        var guard = new MemoExitGuard();
        Assert.Equal(MemoExitStep.Confirm, guard.RequestExit(5));
        Assert.Equal(MemoExitStep.Ignore, guard.RequestExit(5));       // 2 つ目の終了
        Assert.Equal(MemoExitStep.Ignore, guard.RequestExit(0));       // 本文が消えても確認中は無視
        Assert.Equal(MemoRestartStep.Ignore, guard.RequestRestart(5)); // 終了の確認の表示中の再起動
        guard.Release();                                               // ［いいえ］
        Assert.False(guard.IsConfirming);
        Assert.Equal(MemoExitStep.Confirm, guard.RequestExit(5));
    }

    [Fact]
    public void Exit_while_confirming_a_restart_is_ignored()
    {
        var guard = new MemoExitGuard();
        Assert.Equal(MemoRestartStep.Confirm, guard.RequestRestart(0));
        Assert.True(guard.IsConfirming);
        Assert.Equal(MemoExitStep.Ignore, guard.RequestExit(3));
        Assert.Equal(MemoRestartStep.Ignore, guard.RequestRestart(3));
        guard.Release(); // ［いいえ］・再起動の開始の失敗・例外
        Assert.Equal(MemoExitStep.Proceed, guard.RequestExit(0));
    }

    [Fact]
    public void Restart_with_text_adds_the_memo_note()
    {
        var guard = new MemoExitGuard();
        Assert.Equal(MemoRestartStep.ConfirmWithMemoNote, guard.RequestRestart(1));
        Assert.True(guard.IsConfirming);
    }

    [Theory]
    [InlineData(false, 0, false)] // 知らせておらず、今も空
    [InlineData(false, 1, true)]  // 知らせていないのに本文がある（確認の間に入力した）
    [InlineData(true, 1, false)]  // 知らせた
    [InlineData(true, 0, false)]
    public void Restart_rechecks_only_when_text_appeared_without_notice(bool notified, int length, bool expected)
    {
        Assert.Equal(expected, MemoExitGuard.NeedsExitConfirmAfterRestart(notified, length));
    }
}
