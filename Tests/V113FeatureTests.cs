using System.Text.Json.Nodes;
using PresenterTools.Core.Input;
using PresenterTools.Core.KeyDisplay;
using PresenterTools.Core.Localization;
using PresenterTools.Core.Memo;
using PresenterTools.Core.Models;
using PresenterTools.Core.ScreenPen;
using PresenterTools.Core.Settings;
using PresenterTools.Core.State;

namespace PresenterTools.Tests;

/// <summary>V1.13.0 の3機能（docs/verification.md 20261224-memo-key-pen-shapes T-01〜T-04）。</summary>
[Collection(nameof(ProcessCultureCollection))]
public sealed class V113FeatureTests
{
    // ==== T-01 メモのショートカットの判定と状態 ====

    [Theory]
    [InlineData(true, true, false, MemoShortcutResult.Hide)]
    [InlineData(true, true, true, MemoShortcutResult.BringUp)]
    [InlineData(true, false, false, MemoShortcutResult.BringUp)]
    [InlineData(true, false, true, MemoShortcutResult.BringUp)]
    [InlineData(false, true, false, MemoShortcutResult.BringUp)]
    [InlineData(false, true, true, MemoShortcutResult.BringUp)]
    [InlineData(false, false, false, MemoShortcutResult.BringUp)]
    [InlineData(false, false, true, MemoShortcutResult.BringUp)]
    public void Memo_shortcut_hides_only_a_visible_pinned_memo(bool visible, bool pinned, bool minimized, MemoShortcutResult expected) =>
        Assert.Equal(expected, MemoShortcut.Decide(visible, pinned, minimized));

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void Show_memo_pinned_notifies_once_after_both_values_change(bool visible, bool pinned, bool master)
    {
        var s = new PresenterState();
        Assert.False(s.MemoVisible);
        Assert.False(s.MemoPinned);
        s.SetMaster(master);
        s.SetMemo(visible);
        s.SetMemoPinned(pinned);
        var seen = new List<(StateChangeKind, bool, bool, bool)>();
        s.Changed += (_, e) => seen.Add((e.Kind, e.PersistSettings, s.MemoVisible, s.MemoPinned));

        var changed = s.ShowMemoPinned();

        Assert.Equal(!(visible && pinned), changed);
        if (changed) Assert.Equal([(StateChangeKind.Memo, false, true, true)], seen); // 途中の状態は通知しない・保存しない
        else Assert.Empty(seen);
        Assert.True(s.MemoVisible && s.MemoPinned);
        Assert.Equal(master, s.MasterEnabled);
    }

    // ==== T-02 Key Display ====

    private static readonly TimeSpan T0 = TimeSpan.FromSeconds(100);
    private const KeyModifiers None = KeyModifiers.None;
    private const KeyModifiers Ctrl = KeyModifiers.Control;
    private const KeyModifiers Shift = KeyModifiers.Shift;
    private const KeyModifiers Alt = KeyModifiers.Alt;
    private static TimeSpan At(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    private static KeyDisplayModel Model(params Shortcut[] suppressed)
    {
        var m = new KeyDisplayModel(new KeyDisplayOptions { SuppressedShortcuts = suppressed.ToHashSet() });
        m.SetMode(KeyDisplayMode.FullText);
        return m;
    }

    private static void Press(KeyDisplayModel m, int vk, KeyModifiers mods, TimeSpan now)
    {
        var text = vk == VirtualKeys.Tab ? "\t" : null;
        m.Process(new KeyInput(vk, true, mods, text, vk is >= 'A' and <= 'Z' ? char.ToLowerInvariant((char)vk) : null), now);
        m.Process(new KeyInput(vk, false, None), now);
    }

    private static void Type(KeyDisplayModel m, string text, TimeSpan now)
    {
        foreach (var c in text)
        {
            var vk = char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : c == ' ' ? VirtualKeys.Space : 0xBD;
            m.Process(new KeyInput(vk, true, None, c.ToString()), now);
            m.Process(new KeyInput(vk, false, None), now);
        }
    }

    public static TheoryData<int, KeyModifiers, string> LineEndKeys => new()
    {
        { 'C', Ctrl, "Ctrl + C" }, { 'U', Ctrl, "Ctrl + U" }, { VirtualKeys.Up, None, "↑" }, { VirtualKeys.Down, None, "↓" },
    };

    [Theory, MemberData(nameof(LineEndKeys))]
    public void Line_end_key_keeps_the_text_and_the_next_character_starts_a_new_line(int vk, KeyModifiers mods, string label)
    {
        var m = Model();
        Type(m, "abc", T0);
        Press(m, vk, mods, T0);
        Assert.Equal(("abc", false, label), (m.DisplayText, m.IsCommitted, m.ChordLabel));
        Press(m, vk, mods, T0); // 区切りの連続
        Assert.Equal(("abc", 2), (m.DisplayText, m.ChordCount));
        Type(m, "ls", T0);
        Assert.Equal("ls", m.DisplayText);
        Press(m, VirtualKeys.Return, None, T0);
        Assert.Equal("ls ↵", m.DisplayText);
    }

    [Theory, MemberData(nameof(LineEndKeys))]
    public void Enter_after_a_line_end_is_shown_alone(int vk, KeyModifiers mods, string label)
    {
        var m = Model();
        Type(m, "abc", T0);
        Press(m, vk, mods, T0);
        Assert.Equal(label, m.ChordLabel);
        Press(m, VirtualKeys.Return, None, T0);
        Assert.Equal(("", false, "Enter", 1), (m.DisplayText, m.IsCommitted, m.ChordLabel, m.ChordCount));
    }

    [Fact]
    public void Tab_leaves_one_mark_and_the_key_name_with_its_count()
    {
        var m = Model();
        Type(m, "sys", T0);
        Press(m, VirtualKeys.Tab, None, T0);
        Assert.Equal(("sys⇥", "Tab", 1), (m.DisplayText, m.ChordLabel, m.ChordCount));
        Press(m, VirtualKeys.Tab, None, T0);
        Assert.Equal(("sys⇥", 2), (m.DisplayText, m.ChordCount));
        Type(m, "restart", T0);
        Press(m, VirtualKeys.Return, None, T0);
        Assert.Equal(("sys⇥restart ↵", "sys⇥restart", true), (m.DisplayText, m.DisplayBody, m.IsCommitted));
    }

    [Fact]
    public void Tab_without_an_input_line_shows_only_the_key_name()
    {
        var empty = Model();
        Press(empty, VirtualKeys.Tab, None, T0);
        Assert.Equal(("", "Tab"), (empty.DisplayText, empty.ChordLabel));

        var committed = Model();
        Type(committed, "ls", T0);
        Press(committed, VirtualKeys.Return, None, T0);
        Press(committed, VirtualKeys.Tab, None, T0);
        Assert.Equal(("ls ↵", "Tab"), (committed.DisplayText, committed.ChordLabel));

        var ended = Model();
        Type(ended, "ls", T0);
        Press(ended, 'C', Ctrl, T0);
        Press(ended, VirtualKeys.Tab, None, T0);
        Assert.Equal(("ls", "Tab"), (ended.DisplayText, ended.ChordLabel));
        Press(ended, VirtualKeys.Return, None, T0); // 間に別のキーがあっても区切りは残る
        Assert.Equal(("", "Enter"), (ended.DisplayText, ended.ChordLabel));
    }

    [Fact]
    public void Backspace_removes_the_tab_mark_or_the_ended_line()
    {
        var m = Model();
        Type(m, "sys", T0);
        Press(m, VirtualKeys.Tab, None, T0);
        Press(m, VirtualKeys.Back, None, T0);
        Assert.Equal("sys", m.DisplayText);
        Press(m, 'U', Ctrl, T0);
        Press(m, VirtualKeys.Back, Ctrl, T0); // Ctrl+Backspace はキー名だけ
        Assert.Equal(("sys", "Ctrl + Backspace"), (m.DisplayText, m.ChordLabel));
        Press(m, VirtualKeys.Back, Shift, T0); // Shift+Backspace は Backspace と同じ
        Assert.Equal("", m.DisplayText);
        Type(m, "a", T0);
        Assert.Equal("a", m.DisplayText);
    }

    [Theory]
    [InlineData('C', Ctrl | Shift)]
    [InlineData(VirtualKeys.Up, Shift)]
    [InlineData(VirtualKeys.Down, Ctrl)]
    [InlineData('C', Ctrl | Alt)]
    [InlineData(VirtualKeys.Tab, Shift)]
    [InlineData(VirtualKeys.Return, Shift)]
    [InlineData(VirtualKeys.Return, Ctrl)]
    [InlineData(VirtualKeys.Left, None)]
    public void Other_keys_neither_end_the_line_nor_leave_a_mark(int vk, KeyModifiers mods)
    {
        var m = Model();
        Type(m, "ab", T0);
        Press(m, vk, mods, T0);
        Assert.Equal("ab", m.DisplayText);
        Type(m, "c", T0);
        Assert.Equal("abc", m.DisplayText);

        Press(m, 'C', Ctrl, T0); // 区切った後のこれらのキーは、本文も区切りも変えない
        Press(m, vk, mods, T0);
        Assert.Equal("abc", m.DisplayText);
        Type(m, "d", T0);
        Assert.Equal("d", m.DisplayText);
    }

    [Fact]
    public void Line_end_after_enter_keeps_the_committed_line_and_its_deadline()
    {
        var m = Model();
        Type(m, "ls", T0);
        Press(m, VirtualKeys.Return, None, T0);
        Press(m, VirtualKeys.Up, None, At(1));
        Press(m, VirtualKeys.Tab, None, At(1));
        Assert.Equal("ls ↵", m.DisplayText);
        Assert.True(m.Tick(At(1.5)));
        Assert.Equal(("", "Tab"), (m.DisplayText, m.ChordLabel));
        Type(m, "x", At(1.6));
        Assert.Equal("x", m.DisplayText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Line_end_survives_the_key_name_timeout(bool enter)
    {
        var m = Model();
        Type(m, "abc", T0);
        Press(m, 'C', Ctrl, T0);
        Assert.True(m.Tick(At(2)));
        Assert.Equal(("abc", ""), (m.DisplayText, m.ChordLabel));
        if (enter)
        {
            Press(m, VirtualKeys.Return, None, At(3));
            Assert.Equal(("", "Enter"), (m.DisplayText, m.ChordLabel));
        }
        else
        {
            Type(m, "l", At(3));
            Assert.Equal("l", m.DisplayText);
        }
    }

    [Fact]
    public void Line_end_disappears_with_the_text()
    {
        // 本文の時間切れ・パスワード欄での消去・モードの切り替えの後は、新しい入力として続けて打てる（Enter は確定になる）。
        foreach (var clear in new Action<KeyDisplayModel>[]
        {
            m => Assert.True(m.Tick(At(5))),
            m => m.ClearDisplay(),
            m => { m.SetMode(KeyDisplayMode.Off); m.SetMode(KeyDisplayMode.FullText); },
        })
        {
            var m = Model();
            Type(m, "abc", T0);
            Press(m, 'C', Ctrl, T0);
            clear(m);
            Assert.Equal("", m.DisplayText);
            Type(m, "ls", At(6));
            Press(m, VirtualKeys.Return, None, At(6));
            Assert.Equal("ls ↵", m.DisplayText);
        }
        var same = Model();
        Type(same, "abc", T0);
        Press(same, 'C', Ctrl, T0);
        Assert.False(same.SetMode(KeyDisplayMode.FullText)); // 同じモードの再設定では変わらない
        Type(same, "x", T0);
        Assert.Equal("x", same.DisplayText);
    }

    [Fact]
    public void Suppressed_and_hidden_keys_do_not_end_the_line()
    {
        var own = new Shortcut(Ctrl, 'U');
        var m = Model(own);
        Type(m, "ab", T0);
        for (var i = 0; i < 3; i++) Assert.False(m.Process(new KeyInput('U', true, Ctrl), T0)); // 押下とリピート
        m.Process(new KeyInput('U', false, None), T0);
        Type(m, "c", T0);
        Assert.Equal(("abc", ""), (m.DisplayText, m.ChordLabel));

        Press(m, 'C', Ctrl, T0);
        Press(m, 'U', Ctrl, T0); // 除外したキーは区切りを変えない
        Type(m, "d", T0);
        Assert.Equal("d", m.DisplayText);

        // パスワード欄で隠したキー: 表示は消え、区切りは残らない。押したままの除外キーは離すまで出ない。
        m.ObserveHidden(new KeyInput('C', true, Ctrl));
        m.ObserveHidden(new KeyInput('U', true, Ctrl));
        m.ClearDisplay();
        Assert.True(m.IsEmpty);
        Assert.Null(m.NextDeadline);
        Assert.False(m.Process(new KeyInput('U', true, None, "u"), T0));
        m.Process(new KeyInput('U', false, None), T0);
        Type(m, "uv", T0);
        Press(m, VirtualKeys.Tab, None, T0);
        Press(m, VirtualKeys.Return, None, T0);
        Assert.Equal("uv⇥ ↵", m.DisplayText);
    }

    [Theory]
    [InlineData(78, 80, false)]
    [InlineData(79, 80, false)]
    [InlineData(80, 81, true)]
    public void Tab_mark_counts_toward_the_limit(int typed, int shown, bool ellipsis)
    {
        var m = Model();
        Type(m, new string('a', typed), T0);
        Press(m, VirtualKeys.Tab, None, T0);
        if (typed == 78) Type(m, "b", T0);
        Assert.Equal(shown, m.DisplayText.Length);
        Assert.Equal(ellipsis, m.DisplayText[0] == '…');
        Assert.Contains("⇥", m.DisplayText);
    }

    [Fact]
    public void Tab_mark_just_below_the_limit_shows_everything()
    {
        var m = Model();
        Type(m, new string('a', 78), T0);
        Press(m, VirtualKeys.Tab, None, T0);
        Assert.Equal(new string('a', 78) + "⇥", m.DisplayText);
    }

    [Theory]
    [InlineData((int)'C', Ctrl)]
    [InlineData((int)'U', Ctrl)]
    [InlineData(VirtualKeys.Up, None)]
    [InlineData(VirtualKeys.Down, None)]
    public void Plain_backspace_clears_the_ended_line_and_a_committed_line_is_replaced(int vk, KeyModifiers mods)
    {
        var m = Model();
        Type(m, "abc", T0);
        Press(m, vk, mods, T0);
        Press(m, VirtualKeys.Back, None, T0);
        Assert.Equal("", m.DisplayText);
        Type(m, "ls", T0);
        Press(m, VirtualKeys.Return, None, T0);
        Press(m, vk, mods, T0); // 確定後の区切りのキー
        Assert.Equal("ls ↵", m.DisplayText);
        Type(m, "x", T0);
        Assert.Equal(("x", false), (m.DisplayText, m.IsCommitted));
    }

    [Fact]
    public void Truncation_with_marks_does_not_split_a_surrogate_pair()
    {
        var m = Model();
        m.Process(new KeyInput('A', true, None, "😀"), T0);
        Type(m, new string(' ', 78), T0);
        Press(m, VirtualKeys.Tab, None, T0); // 2 + 78 + 1 = 81 単位。80 単位目はペアの後半
        Assert.Equal("…" + new string(' ', 78) + "⇥", m.DisplayBody);
    }

    // ==== T-03 直線・四角 ====

    private static readonly ArgbColor Red = ArgbColor.FromRgb(255, 0, 0);

    private static PenDrawing Begin(PenShape shape, PenPoint start, double width = 4, int max = PenDrawing.DefaultMaxTotalPoints)
    {
        var d = new PenDrawing(max);
        Assert.True(d.BeginStroke(start, Red, width, shape: shape));
        return d;
    }

    private static int Counted(PenDrawing d) => d.Strokes.Sum(s => s.Parts.Sum(p => p.Count)) + (d.Current?.Parts.Sum(p => p.Count) ?? 0);

    [Theory]
    [InlineData(false, false, PenShape.Freehand)]
    [InlineData(true, false, PenShape.Line)]
    [InlineData(false, true, PenShape.Rectangle)]
    [InlineData(true, true, PenShape.Rectangle)]
    public void Shape_follows_the_modifiers(bool shift, bool ctrl, PenShape expected) => Assert.Equal(expected, PenShapes.FromModifiers(shift, ctrl));

    [Theory]
    [InlineData(300, 260)]
    [InlineData(20, 260)]
    [InlineData(300, 30)]
    [InlineData(20, 30)]
    public void Shapes_keep_only_the_last_end_point(double x, double y)
    {
        var start = new PenPoint(100, 100);
        var end = new PenPoint(x, y);
        foreach (var shape in new[] { PenShape.Line, PenShape.Rectangle })
        {
            var d = Begin(shape, start);
            foreach (var p in new PenPoint[] { new(150, 90), new(5, 400), end }) Assert.True(d.MoveShape(p));
            Assert.False(d.MoveShape(end)); // 変わらなければ描き直さない
            PenPoint[] expected = shape == PenShape.Line ? [start, end] : [start, new(x, 100), end, new(100, y), start];
            Assert.Equal(expected, Assert.Single(d.Current!.Parts));
            Assert.Equal(expected.Length, d.TotalPoints);
            var s = d.EndStroke()!;
            Assert.Equal((Math.Min(100, x), Math.Max(100, y)), (s.MinX, s.MaxY));
            Assert.False(d.MoveShape(new PenPoint(1, 1))); // 確定した後は変わらない
        }
    }

    [Fact]
    public void Tiny_drag_is_a_dot_and_returns_to_a_shape()
    {
        var d = Begin(PenShape.Rectangle, new(10, 10));
        Assert.True(d.Current!.IsDot);
        Assert.False(d.MoveShape(new(10.5, 10.5)));
        Assert.True(d.MoveShape(new(50, 10))); // 高さ 0 の四角は線状
        Assert.Equal((5, 5), (d.Current!.PointCount, d.TotalPoints));
        Assert.True(d.MoveShape(new(10.2, 10)));
        Assert.True(d.Current!.IsDot);
        Assert.Equal(1, d.TotalPoints);
        Assert.True(d.MoveShape(new(10, 60)));
        Assert.Equal(5, d.TotalPoints);
    }

    [Fact]
    public void End_point_is_clamped_to_the_surface()
    {
        Assert.Equal(new PenPoint(0, 90), PenShapes.Clamp(new(-20, 90), 200, 100));
        Assert.Equal(new PenPoint(200, 100), PenShapes.Clamp(new(999, 101), 200, 100));
        Assert.Equal(new PenPoint(30, 40), PenShapes.Clamp(new(30, 40), 200, 100));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(20)]
    public void Rectangle_reacts_near_its_sides_only(double width)
    {
        var d = Begin(PenShape.Rectangle, new(100, 100), width);
        d.MoveShape(new(400, 300));
        d.EndStroke();
        var r = width / 2 + PenEraser.HitMargin;
        foreach (var p in new PenPoint[] { new(250, 100), new(400, 200), new(250, 300), new(100, 200), new(250, 100 + r - 0.1), new(250, 100 - r + 0.1), new(100 + r - 0.1, 200) })
            Assert.Equal(0, d.HitTest(p));
        foreach (var p in new PenPoint[] { new(250, 200), new(175, 150), new(325, 250), new(250, 100 + r + 0.1), new(250, 100 - r - 0.1), new(400 + r + 0.1, 200) })
            Assert.Equal(-1, d.HitTest(p));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(20)]
    public void Small_rectangle_reacts_inside_up_to_the_width_plus_eight(double width) // J18
    {
        foreach (var (side, hit) in new[] { (width + 7.9, 0), (width + 8.1, -1) })
        {
            var d = Begin(PenShape.Rectangle, new(100, 100), width);
            d.MoveShape(new(300, 100 + side));
            d.EndStroke();
            Assert.Equal(hit, d.HitTest(new(200, 100 + side / 2)));
        }
    }

    [Fact]
    public void Shapes_are_undone_removed_and_restored_as_one_stroke()
    {
        var d = Begin(PenShape.Freehand, new(0, 0));
        d.AddPoint(new(10, 0), inside: true);
        Assert.False(d.MoveShape(new(50, 50))); // 手書きには効かない
        d.EndStroke();
        d.BeginStroke(new(0, 50), Red, 4, shape: PenShape.Line);
        d.MoveShape(new(50, 50));
        d.EndStroke();
        d.BeginStroke(new(0, 100), Red, 20, PenTool.Highlighter, 0.4, PenShape.Rectangle);
        d.MoveShape(new(200, 300));
        d.EndStroke();
        Assert.Equal((3, 9), (d.Strokes.Count, d.TotalPoints));

        var saved = d.TakeAll();
        Assert.Equal(0, d.TotalPoints);
        d.Restore(saved);
        Assert.Equal(Counted(d), d.TotalPoints);

        Assert.True(d.Remove(d.Strokes[1]));
        Assert.Equal(7, d.TotalPoints);
        Assert.True(d.Undo());
        Assert.Equal((1, 2, PenShape.Freehand), (d.Strokes.Count, d.TotalPoints, d.Strokes[0].Shape));
    }

    [Fact]
    public void Cleared_shape_does_not_come_back()
    {
        var d = Begin(PenShape.Rectangle, new(0, 0));
        d.MoveShape(new(100, 100));
        d.Clear();
        Assert.False(d.MoveShape(new(200, 200)));
        Assert.Null(d.EndStroke());
        Assert.True(d.IsEmpty);
        Assert.Equal(0, d.TotalPoints);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Shape_started_below_the_limit_is_completed(int left) // J17
    {
        foreach (var shape in new[] { PenShape.Line, PenShape.Rectangle })
        {
            const int max = 20;
            var d = new PenDrawing(max);
            for (var i = 0; i < max - left; i++)
            {
                Assert.True(d.BeginStroke(new(i, 0), Red, 4));
                d.EndStroke();
            }
            Assert.Equal(left > 0, d.BeginStroke(new(0, 50), Red, 4, shape: shape));
            if (left == 0) continue;
            foreach (var end in new PenPoint[] { new(80, 90), new(0, 50), new(70, 60), new(90, 95) })
            {
                Assert.True(d.MoveShape(end));
                Assert.Equal(Counted(d), d.TotalPoints);
                Assert.InRange(d.TotalPoints, 0, max + 4);
            }
            Assert.Equal(shape == PenShape.Line ? 2 : 5, d.EndStroke()!.PointCount);
            Assert.Equal(d.TotalPoints >= max, d.IsAtLimit);
            Assert.True(d.Undo());
            Assert.False(d.IsAtLimit);
        }
    }

    // ==== T-04 設定・文言 ====

    [Fact]
    public void Toggle_memo_is_appended_and_new_items_default_to_off()
    {
        Assert.Equal(10, (int)HotkeyAction.ToggleMemo);
        Assert.Equal(HotkeyAction.ToggleMemo, HotkeyActionNames.All[^1]);
        Assert.Equal("", new HotkeySettings().ToggleMemo);
        Assert.False(new KeyDisplaySettings().ShowWhitespace);
        Assert.Equal(SettingsSection.Memo, SettingsValidator.SectionOf(HotkeyAction.ToggleMemo));
        Assert.Contains(HotkeyAction.ToggleMemo, SettingsReset.HotkeysOf(SettingsSection.General));
    }

    [Theory]
    [InlineData("en", "Show/hide memo", "Show spaces", "Shift+drag: Draws a line / Ctrl+drag: Draws a rectangle")]
    [InlineData("ja", "メモの表示／非表示", "空白を表示する", "Shift＋ドラッグ: 直線を描く / Ctrl＋ドラッグ: 四角を描く")]
    public void Texts_are_localized(string culture, string action, string spaces, string pen)
    {
        using var _ = new UiCultureScope(culture);
        Assert.Equal(action, HotkeyActionNames.GetDisplayName(HotkeyAction.ToggleMemo));
        Assert.Equal(spaces, Strings.SetKeyShowWhitespace);
        Assert.Equal(pen, $"{Strings.SetPenGuideShift}: {Strings.SetPenGuideShiftText} / {Strings.SetPenGuideCtrl}: {Strings.SetPenGuideCtrlText}");
        Assert.Equal("ip  -br", Strings.KeySampleText);
    }

    // T-24 (1): 1 段落の説明から分けた内容がすべてある
    [Theory]
    [InlineData("en", "highlighter|eraser|display to draw on|undo|clear", "shortcut|Pen button|Esc", "wheel|middle button|taskbar|display to draw on", "not saved", "Drag|right-click|display to draw on")]
    [InlineData("ja", "太さ|蛍光マーカー|消しゴム|書き込み先の切り替え|一画戻す|全消去", "ショートカット|Pen のボタン|Esc", "ホイール|中ボタン|タスクバー|書き込み先の画面", "保存されず", "ドラッグ|右クリック|書き込み先の画面")]
    public void Pen_guide_keeps_all_of_the_former_help(string culture, string menu, string end, string blocked, string saved, string where)
    {
        using var _ = new UiCultureScope(culture);
        Assert.All(menu.Split('|'), x => Assert.Contains(x, Strings.SetPenGuideRightClickText));
        Assert.All(end.Split('|'), x => Assert.Contains(x, Strings.SetPenGuideEndText));
        Assert.All(blocked.Split('|'), x => Assert.Contains(x, Strings.SetPenGuideNoteBlocked));
        Assert.Contains(saved, Strings.SetPenGuideNoteNotSaved);
        Assert.All(where.Split('|'), x => Assert.Contains(x, Strings.SetPenGuideWhere)); // 操作する場所（コードレビュー R3）
    }

    // コードレビュー R2: TestTrace.Write は Release で引数の評価ごと消えるので、動作に要る呼び出しを引数に置かない
    [Fact]
    public void Trace_arguments_do_not_carry_window_calls()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "PresenterTools.csproj"))) root = Path.GetDirectoryName(root)!;
        var calls = new[] { "AppHost.cs", "UI", "Overlay", "Input", "Services" }
            .SelectMany(p => p.EndsWith(".cs") ? [Path.Combine(root, p)] : Directory.GetFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"TestTrace\.Write\([^;]*;").Select(m => m.Value))
            .ToList();
        Assert.True(calls.Count > 50, calls.Count.ToString());
        Assert.DoesNotContain(calls, c => System.Text.RegularExpressions.Regex.IsMatch(c, @"\b(Set|Show|Move|Bring|Hide|Close|Return)\w*\("));
    }

    private static SettingsLoadResult LoadWith(Action<JsonObject> change, out string[] files)
    {
        var dir = Path.Combine(Path.GetTempPath(), "PresenterToolsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var s = new AppSettings();
            s.Hotkeys.TogglePen = "Ctrl+Alt+Shift+F10";
            new SettingsStore(path).Save(s);
            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            change(root);
            File.WriteAllText(path, root.ToJsonString());
            var result = new SettingsStore(path).Load();
            files = Directory.GetFiles(dir);
            return result;
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Version_1_12_0_file_loads_without_corrections()
    {
        var r = LoadWith(root =>
        {
            Assert.True(root["hotkeys"]!.AsObject().Remove("toggleMemo"));
            Assert.True(root["keyDisplay"]!.AsObject().Remove("showWhitespace"));
        }, out _);
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Empty(r.Corrections);
        Assert.Equal(("", false, "Ctrl+Alt+Shift+F10"), (r.Settings.Hotkeys.ToggleMemo, r.Settings.KeyDisplay.ShowWhitespace, r.Settings.Hotkeys.TogglePen));
        Assert.Equal(1, r.Settings.SchemaVersion);
    }

    [Theory]
    [InlineData("Ctrl+Foo")]
    [InlineData("Ctrl+Alt+Shift+F10")] // TogglePen と重複
    public void Bad_or_duplicate_shortcut_becomes_unassigned(string value)
    {
        var r = LoadWith(root => root["hotkeys"]!["toggleMemo"] = value, out _);
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Contains("hotkeys.ToggleMemo", r.Corrections);
        Assert.Equal(("", "Ctrl+Alt+Shift+F10"), (r.Settings.Hotkeys.ToggleMemo, r.Settings.Hotkeys.TogglePen));
    }

    [Theory]
    [InlineData("hotkeys", "toggleMemo", "12")]
    [InlineData("keyDisplay", "showWhitespace", "\"yes\"")]
    public void Wrong_type_is_a_broken_file_and_an_invalid_export(string group, string name, string value)
    {
        var r = LoadWith(root => root[group]![name] = JsonNode.Parse(value), out var files);
        Assert.Equal(SettingsLoadStatus.Corrupted, r.Status);
        Assert.Contains(files, f => !f.EndsWith("settings.json", StringComparison.Ordinal)); // 退避
        var parsed = SettingsTransfer.Parse(Export(new AppSettings(), root => root["settings"]![group]![name] = JsonNode.Parse(value)));
        Assert.Equal(SettingsImportError.InvalidSettings, parsed.Error);
        Assert.Null(parsed.Settings);
    }

    private static string Export(AppSettings s, Action<JsonObject>? change = null)
    {
        var root = JsonNode.Parse(SettingsTransfer.Serialize(s, "1.13.0", DateTimeOffset.UnixEpoch))!.AsObject();
        change?.Invoke(root);
        return root.ToJsonString();
    }

    private static AppSettings Imported(string json, bool includeHotkeys, AppSettings current)
    {
        var edit = new SettingsEditSession(current, false, KeyDisplayMode.Off);
        edit.Import(SettingsTransfer.Parse(json).Settings!, includeHotkeys, includeMouseButtons: false);
        return edit.Build(current, false, KeyDisplayMode.Off).Settings;
    }

    [Fact]
    public void Export_and_import_carry_the_new_items()
    {
        var source = new AppSettings();
        source.Hotkeys.ToggleMemo = "Ctrl+Alt+Shift+F9";
        source.KeyDisplay.ShowWhitespace = true;
        var current = new AppSettings();
        current.Hotkeys.ToggleMemo = "Ctrl+Alt+F7";
        foreach (var include in new[] { true, false })
        {
            var s = Imported(Export(source), include, current);
            Assert.Equal((include ? "Ctrl+Alt+Shift+F9" : "Ctrl+Alt+F7", true), (s.Hotkeys.ToggleMemo, s.KeyDisplay.ShowWhitespace));
            var old = Imported(Export(source, root =>
            {
                root["settings"]!["hotkeys"]!.AsObject().Remove("toggleMemo");
                root["settings"]!["keyDisplay"]!.AsObject().Remove("showWhitespace");
            }), include, current);
            Assert.Equal((include ? "" : "Ctrl+Alt+F7", false), (old.Hotkeys.ToggleMemo, old.KeyDisplay.ShowWhitespace));
        }
    }

    [Fact]
    public void Reset_and_revert_follow_the_existing_rules()
    {
        var baseline = new AppSettings();
        baseline.Hotkeys.ToggleMemo = "Ctrl+Alt+F8";
        baseline.KeyDisplay.ShowWhitespace = true;
        AppSettings After(Action<SettingsEditSession> act)
        {
            var e = new SettingsEditSession(baseline, false, KeyDisplayMode.Off);
            act(e);
            return e.Build(baseline, false, KeyDisplayMode.Off).Settings;
        }

        Assert.Equal("Ctrl+Alt+F8", After(e => e.ResetSection(SettingsSection.Memo)).Hotkeys.ToggleMemo);
        Assert.False(After(e => e.ResetSection(SettingsSection.KeyDisplay)).KeyDisplay.ShowWhitespace);
        Assert.Equal("", After(e => e.ResetHotkeys()).Hotkeys.ToggleMemo);
        var all = After(e => e.ResetAll());
        Assert.Equal(("", false), (all.Hotkeys.ToggleMemo, all.KeyDisplay.ShowWhitespace));
        foreach (var tab in new[] { SettingsSection.Memo, SettingsSection.General })
            Assert.Equal("Ctrl+Alt+F8", After(e => { e.Settings.Hotkeys.ToggleMemo = "Ctrl+Alt+F7"; e.RevertSection(tab); }).Hotkeys.ToggleMemo);
        Assert.True(After(e => { e.Settings.KeyDisplay.ShowWhitespace = false; e.RevertSection(SettingsSection.KeyDisplay); }).KeyDisplay.ShowWhitespace);
    }

    [Fact]
    public void New_items_survive_saving_and_count_as_changes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PresenterToolsTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            var s = new AppSettings();
            s.Hotkeys.ToggleMemo = "Ctrl+Alt+F8";
            s.KeyDisplay.ShowWhitespace = true;
            store.Save(s);
            var loaded = store.Load();
            Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
            Assert.Empty(loaded.Corrections);
            Assert.Equal(("Ctrl+Alt+F8", true), (loaded.Settings.Hotkeys.ToggleMemo, loaded.Settings.KeyDisplay.ShowWhitespace));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }

        var current = new AppSettings();
        foreach (var change in new Action<AppSettings>[] { x => x.Hotkeys.ToggleMemo = "Ctrl+Alt+F8", x => x.KeyDisplay.ShowWhitespace = true })
        {
            var e = new SettingsEditSession(current, false, KeyDisplayMode.Off);
            Assert.False(e.HasChanges(current, false, KeyDisplayMode.Off));
            change(e.Settings);
            Assert.True(e.HasChanges(current, false, KeyDisplayMode.Off));
        }
    }
}
