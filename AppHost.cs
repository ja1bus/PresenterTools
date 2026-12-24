using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PresenterTools.Core.Geometry;
using PresenterTools.Core.Input;
using PresenterTools.Core.KeyDisplay;
using PresenterTools.Core.Localization;
using PresenterTools.Core.Memo;
using PresenterTools.Core.Models;
using PresenterTools.Core.ScreenPen;
using PresenterTools.Core.Settings;
using PresenterTools.Core.State;
using PresenterTools.Input;
using PresenterTools.Overlay;
using PresenterTools.Services;
using PresenterTools.UI;
using static PresenterTools.Interop.NativeMethods;

namespace PresenterTools;

public sealed record SettingsApplyResult(IReadOnlyList<HotkeyRegistration> HotkeyFailures, SettingsSaveResult SaveResult);

/// <summary>
/// 構成ルート（SPEC §18）。各サービスを生成し、入力・状態変化を表示部へ配る。UI スレッドで使う。
/// </summary>
public sealed class AppHost : IDisposable, IPenHost
{
    private readonly Dispatcher _dispatcher;
    private readonly SettingsStore _store = new(SettingsStore.DefaultFilePath);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly KeyDisplayModel _keyModel = new();
    private readonly DispatcherTimer _keyTimer;
    // パスワード欄での自動非表示（V1.6.0。詳細設計 §2）。時刻は Stopwatch.GetTimestamp の値。
    private static readonly long SettleDelay = Stopwatch.Frequency * 120 / 1000;
    private static readonly long QueryTimeout = Stopwatch.Frequency * 300 / 1000;
    private static readonly long PasswordPoll = Stopwatch.Frequency * 150 / 1000;
    private readonly PasswordInputGate _gate = new(SettleDelay, QueryTimeout, PasswordPoll);
    private readonly DispatcherTimer _gateTimer;
    private FocusWatchWorker? _focusWorker;
    private bool _gateTimeoutLogged;
    private MonitorService? _monitors;
    private OverlayManager? _overlays;
    private MagnifierController? _magnifier;
    /// <summary>設定画面のプレビュー中の拡大窓の設定（V1.9.0。docs/archive/design-1.9.0.md M5）。保存しない。</summary>
    private MagnifierSettings? _magnifierPreview;
    private LowLevelInputHook? _hook;
    private GlobalHotkeyService? _hotkeys;
    private TrayService? _tray;
    private ControlPanelWindow? _panel;
    private SettingsWindow? _settingsWindow;
    private AppSettings _settings = new();
    private PresenterState _state = new();
    private string? _loadNotice;
    private string? _saveError;
    private string? _hookError;
    private IntPtr _lastExternalForeground;
    private int _laserHoldKey;
    private bool _laserWasActive;
    private bool _batch;
    // 画面ペン（V1.7.0。docs/archive/design-1.7.0.md）。
    private PenController? _pen;
    private string? _penEndReason;
    private string? _penGuide;
    private string? _penNotice;
    // 切り替えの失敗の案内（SwitchPenTarget の中だけ。直後の再確認の破棄の案内を 2 行目に続ける。コードレビュー R2）。
    private string? _penSwitchFailNotice;
    // 右クリックのメニューで切り替えた書き込み先（V1.8.1。SPEC §36.7）。アプリの終了まで次の開始でも使う。保存しない。
    // 設定の書き込み先を変えて適用したら捨てる。
    private DisplayDescriptor? _penSwitchedTarget;
    private bool _masterWasEnabled;
    /// <summary>起動時の Windows の表示言語（「Windows の表示言語に合わせる」の判定に使う）。</summary>
    private readonly CultureInfo _windowsUiCulture;
    /// <summary>この起動で使っている表示言語（終了まで変えない。SPEC §34）。</summary>
    private CultureInfo _uiCulture;
    // メモの窓（V1.12.0。docs/design-1.12.0.md M3・M10）。最初の［ON］で作る。本文は窓の中だけに持つ。
    private MemoWindow? _memo;
    private bool _memoUpdating;
    private string? _memoNotice;
    /// <summary>終了・再起動の確認（終了と再起動で共通の確認中の旗。M10、M19 D26）。</summary>
    private readonly MemoExitGuard _exitGuard = new();
    /// <summary>ショートカットで手前に出している（最小化・最大化からも戻す。操作パネルの［📌］では戻さない。V1.13.0）。</summary>
    private bool _memoBringUp;

    public AppHost(Dispatcher dispatcher, CultureInfo windowsUiCulture)
    {
        _dispatcher = dispatcher;
        _windowsUiCulture = windowsUiCulture;
        _uiCulture = UiLanguage.Resolve(UiLanguage.System, windowsUiCulture);
        _keyTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _keyTimer.Tick += OnKeyTimer;
        _gateTimer = new DispatcherTimer(DispatcherPriority.Input, dispatcher);
        _gateTimer.Tick += (_, _) =>
        {
            _gateTimer.Stop();
            PumpGate();
        };
    }

    public bool IsExiting { get; private set; }
    public PresenterState State => _state;
    public AppSettings Settings => _settings;
    public GlobalHotkeyService Hotkeys => _hotkeys ?? throw new InvalidOperationException("not started");
    public ControlPanelWindow? Panel => _panel;

    private TimeSpan Now => _clock.Elapsed;

    public void Start()
    {
        LoadSettings();
        _state = PresenterState.FromSettings(_settings);
        MemoClipboard.TraceStartup(); // Debug の試験用の差し替えの確認（M15。本文は書かない）

        _monitors = new MonitorService(_dispatcher);
        _monitors.DisplaysChanged += OnDisplaysChanged;
        _overlays = new OverlayManager(_monitors);
        _overlays.Frame += OnFrame;
        _magnifier = new MagnifierController(_monitors);
        _pen = new PenController(this);
        _pen.Initialize(_settings.Pen);
        _overlays.HoldSuppressedAt = p => _pen?.Covers(p) == true;
        _overlays.OverlayDpiChanged += OnOverlayDpiChanged;

        _hook = new LowLevelInputHook(_dispatcher);
        _hook.MouseMoved += OnMouseMoved;
        _hook.MouseButton += OnMouseButton;
        _hook.KeyEvent += OnKeyEvent;
        _hook.HookFailed += OnHookFailed;

        _hotkeys = new GlobalHotkeyService();
        _hotkeys.Pressed += OnHotkey;
        _hotkeys.RegistrationsChanged += (_, _) => RefreshUi();

        _tray = new TrayService();
        _tray.ShowPanelRequested += (_, _) => ShowPanel();
        _tray.ToggleMasterRequested += (_, _) => _state.ToggleMaster();
        _tray.KeyDisplayOffRequested += (_, _) => _state.KeyDisplayOff();
        _tray.SettingsRequested += (_, _) => ShowSettings();
        _tray.ExitRequested += (_, _) => Exit();

        _panel = new ControlPanelWindow(this);

        ApplySettingsToComponents();
        var failures = _hotkeys.Apply(HotkeyBindings.Parse(_settings.Hotkeys));

        _state.Changed += OnStateChanged;
        _masterWasEnabled = _state.MasterEnabled;
        ApplyState(save: false);
        // 高さは内容で決まるので、ショートカット表示などを反映してから位置を決める。
        _panel.RestorePlacement(_settings.ControlPanel, _monitors);
        _panel.Show();

        if (failures.Count > 0)
        {
            _tray.ShowBalloon(Strings.HotkeyFailedBalloonTitle,
                string.Join("\n", failures.Select(f => string.Format(Strings.HotkeyFailedItemFormat, HotkeyActionNames.GetDisplayName(f.Action), f.Shortcut))) +
                "\n" + Strings.HotkeyFailedBalloonHint, warning: true);
        }
    }

    // ---- 操作（操作パネル・トレイ・Settings から呼ぶ） ----

    public void ShowPanel()
    {
        if (_panel is null || _monitors is null) return;
        _panel.ShowAndActivate(_monitors.Monitors);
    }

    /// <summary>
    /// 設定画面を開く。<paramref name="section"/> を指定するとそのタブを開く（V1.5.0。操作パネルの Laser の案内から）。
    /// 開いている場合は前面に出す（編集中の内容はそのまま）。
    /// </summary>
    public void ShowSettings(SettingsSection? section = null)
    {
        // 入力面が設定画面を覆わないよう、ペンを終える（線は残す。D8）。
        if (_state.PenActive) EndPen("settings");
        if (_settingsWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            if (section is { } s) existing.SelectSection(s);
            existing.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            if (_penGuide == Strings.PenGuideSettingsOpen) _penGuide = null;
            RefreshUi(); // パネルの Pen のボタンを戻す
        };
        if (section is { } first) _settingsWindow.SelectSection(first);
        _settingsWindow.Show();
        _settingsWindow.Activate();
        RefreshUi();
    }

    /// <summary>設定画面が開いている（ペンを開始しない。D2）。</summary>
    public bool IsSettingsOpen => _settingsWindow is not null;

    /// <summary>ペンの入力面が出ている（操作パネルをその上に出す。D4）。</summary>
    public bool IsPenSurfaceShown => _pen?.IsActive == true;

    /// <summary>操作パネルの Pen の行の下に出す案内（D3）。無ければ null。</summary>
    public string? PenGuideText => _penGuide;

    /// <summary>接続中の画面（設定画面のペン タブの一覧・識別）。</summary>
    public DisplaySnapshot QueryDisplays() => _monitors?.QuerySnapshot() ?? DisplaySnapshot.Incomplete;

    // ---- 画面ペン（V1.7.0。docs/archive/design-1.7.0.md D2・D3・D7・D11） ----

    /// <summary>ショートカット・操作パネルの Pen のボタン。</summary>
    public void TogglePen(bool fromHotkey)
    {
        if (_state.PenActive) EndPen(fromHotkey ? "hotkey" : "panel");
        else TryStartPen(fromHotkey);
    }

    /// <summary>開始の判定を一か所で行う（D2）。満たさなければ状態を変えずに案内する。</summary>
    private void TryStartPen(bool fromHotkey)
    {
        if (_pen is null || _monitors is null || _overlays is null || IsExiting) return;
        if (!_state.MasterEnabled) return; // Master OFF の間は無視する
        if (_settingsWindow is not null)
        {
            ShowPenGuide("SettingsOpen", Strings.PenGuideSettingsOpen, fromHotkey, keep: false);
            return;
        }
        var snapshot = _monitors.QuerySnapshot();
        // 所有者があれば開始の時点でも比べる（契機 (4)）。保留なら開始しない。
        var decision = _pen.OnDisplaysChanged("start", snapshot, _overlays);
        if (decision == PenDisplayOutcome.Pending)
        {
            ShowPenGuide(nameof(PenTargetStatus.Unknown), Strings.PenGuideUnknown, fromHotkey);
            return;
        }
        var result = PenTargetResolver.ResolveForStart(_settings.Pen, _penSwitchedTarget, snapshot);
        if (result.Display is not { } target || !result.IsResolved || _overlays.OverlayFor(target.DeviceName, target.Bounds) is null)
        {
            var status = result.IsResolved ? PenTargetStatus.Unknown : result.Status; // 窓の作り直しが追いついていない
            var text = status switch
            {
                PenTargetStatus.NotSelected => Strings.PenGuideNotSelected,
                PenTargetStatus.NotConnected => string.Format(Strings.PenGuideNotConnectedFormat, PenDisplayLabel.Saved(_settings.Pen)),
                PenTargetStatus.Reselect => Strings.PenGuideReselect,
                _ => Strings.PenGuideUnknown,
            };
            ShowPenGuide(status.ToString(), text, fromHotkey);
            return;
        }
        try
        {
            _pen.Activate(target, _overlays);
        }
        catch (Exception ex)
        {
            // 入力面を出せなかった。ペンは OFF のまま、前の画面の線と所有者は PenController が戻した（コードレビュー R4）。
            ErrorLog.Write("Pen: could not show the input surface.", ex);
            TestTrace.Write("pen-guide", "StartFailed");
            _penNotice = Strings.StatusPenStartFailed;
            if (fromHotkey) _tray?.ShowBalloon(Strings.PenBalloonTitle, Strings.StatusPenStartFailed, warning: false);
            RefreshUi();
            return;
        }
        _penGuide = null;
        _penNotice = null;
        _state.SetPen(true);
    }

    /// <summary>案内を出す。パネルの案内は書き込み先が決まるまで残す。ショートカットからはバルーンでも出す（D3）。</summary>
    private void ShowPenGuide(string kind, string text, bool fromHotkey, bool keep = true)
    {
        TestTrace.Write("pen-guide", kind);
        _penGuide = keep ? text : _penGuide;
        if (fromHotkey) _tray?.ShowBalloon(Strings.PenBalloonTitle, text, warning: false);
        RefreshUi();
    }

    /// <summary>
    /// 構成変更の後、書き込み先の案内が出ていれば保存先を解決し直し、開始できる状態になっていれば消す（D3。R7）。
    /// 設定画面が開いている間の案内はそのまま。
    /// </summary>
    private void ClearPenGuideIfResolved(DisplaySnapshot snapshot)
    {
        if (_penGuide is null || _penGuide == Strings.PenGuideSettingsOpen || _monitors is null || _overlays is null) return;
        var result = PenTargetResolver.ResolveForStart(_settings.Pen, _penSwitchedTarget, snapshot);
        if (result.Display is not { } target || !result.IsResolved || _overlays.OverlayFor(target.DeviceName, target.Bounds) is null) return;
        if (_pen?.IsPending == true) return; // 描線の判定待ちの間は開始できない
        _penGuide = null;
        TestTrace.Write("pen-guide", "cleared");
    }

    /// <summary>ペンを終える（線は残す）。状態の変更を通し、入力面の後始末は <see cref="ApplyState"/> で行う。</summary>
    public void EndPen(string reason)
    {
        if (_pen is null) return;
        if (!_state.PenActive)
        {
            if (_pen.IsActive) _pen.Deactivate(reason);
            return;
        }
        _penEndReason = reason;
        _state.SetPen(false);
        // 一括反映中（設定の適用）は ApplyState が後で呼ばれるが、入力面はここで閉じる。
        if (_pen.IsActive) _pen.Deactivate(reason);
        _penEndReason = null;
    }

    void IPenHost.RaisePanel() => RaisePanel();

    private void RaisePanel()
    {
        if (_pen?.IsActive == true) _panel?.RaiseAbovePen();
    }

    bool IPenHost.IsOwnWindow(IntPtr hwnd) => _hook?.IsOwnWindow(hwnd) == true;

    void IPenHost.NotifyDiscarded()
    {
        // 切り替えの失敗の案内を出した直後の再確認で捨てた場合は、失敗の文を残して 2 行にする（コードレビュー R2）。
        _penNotice = _penSwitchFailNotice is { } failed && _penNotice == failed
            ? failed + "\n" + Strings.StatusPenDiscarded
            : Strings.StatusPenDiscarded;
        RefreshUi();
    }

    void IPenHost.RecheckPen(string trigger) => RecheckPen(trigger);

    DisplaySnapshot IPenHost.CurrentDisplays => _monitors?.Snapshot ?? DisplaySnapshot.Incomplete;

    /// <summary>
    /// 書き込み先の切り替え（V1.8.0。docs/archive/design-1.8.0.md P6）。選んだ時点で列挙し直して判定し、結果を案内する。
    /// 設定の書き込み先は変えない。
    /// </summary>
    void IPenHost.SwitchPenTarget(DisplayDescriptor chosen)
    {
        if (_pen is null || _monitors is null || _overlays is null || IsExiting) return;
        var snapshot = PenSwitchFault.Apply(_monitors.QuerySnapshot(), chosen, _pen.Owner);
        var label = PenDisplayLabel.MenuLabel(chosen);
        var result = _pen.ExecuteSwitch(chosen, snapshot, _overlays);
        switch (result)
        {
            case PenSwitchResult.Ok:
                _penSwitchedTarget = chosen; // 次の開始でもこの画面を使う（V1.8.1）
                TestTrace.Write("pen-switched-target", chosen.DeviceName);
                _penNotice = null;
                RefreshUi();
                UpdateRing(trace: true); // マウスを止めたままでもリングを今の所有者で判定し直す（設計レビュー D8）
                break;
            case PenSwitchResult.Failed:
            case PenSwitchResult.FailedDiscarded:
            {
                var text = string.Format(CultureInfo.CurrentCulture, Strings.PenSwitchFailedFormat, label);
                // 移動元を捨てた場合は既存の破棄の案内を 2 行目に続ける（NotifyDiscarded が先に書いた文を失わない）。
                var full = result == PenSwitchResult.FailedDiscarded ? text + "\n" + Strings.StatusPenDiscarded : text;
                _penNotice = full;
                _tray?.ShowBalloon(Strings.PenBalloonTitle, full, warning: false);
                RefreshUi();
                ClearPenGuideIfResolved(snapshot);
                _penSwitchFailNotice = full;
                break;
            }
        }
        // 切り替えの間の DPI 通知の再確認は、案内・リングを更新した後に行う（コードレビュー R2）。
        try
        {
            _pen.RunDeferredRecheck();
        }
        finally
        {
            _penSwitchFailNotice = null;
        }
    }

    /// <summary>Cursor Highlight のリングを今のカーソルの位置で出し直す（ApplyState と同じ条件）。</summary>
    private void UpdateRing(bool trace)
    {
        if (_overlays is null) return;
        var cursor = CursorPosition();
        var visible = _state.IsCursorHighlightVisible && !_state.IsLaserActive && _pen?.Covers(cursor) != true;
        _overlays.SetRingVisible(visible, cursor);
        if (trace) TestTrace.Write("pen-ring", visible ? "shown" : "hidden");
    }

    /// <summary>列挙し直して所有者と比べる（DPI 変更・保留の再試行・Master ON。D11）。窓は作り直さない。</summary>
    private void RecheckPen(string trigger)
    {
        if (_pen?.Owner is null || _monitors is null || _overlays is null || IsExiting) return;
        var snapshot = PenSwitchFault.ApplyRecheck(_monitors.QuerySnapshot(), trigger, _pen.Owner);
        _pen.OnDisplaysChanged(trigger, snapshot, _overlays);
        ClearPenGuideIfResolved(snapshot);
        RefreshUi();
    }

    private void OnOverlayDpiChanged(OverlayWindow window)
    {
        // 所有者の画面の窓だけを見る（他の画面の DPI 変更は D11 の (1) で扱う）。
        if (_pen?.Owner is not { } owner) return;
        if (!string.Equals(window.Monitor.DeviceName, owner.DeviceName, StringComparison.OrdinalIgnoreCase)) return;
        RecheckPen("dpi");
    }

    /// <summary>直前の保存に失敗している（設定画面で［適用］による再試行を許すため。V1.5.0）。</summary>
    public bool HasSaveError => _saveError is not null;

    public void SetAlwaysOnTop(bool on)
    {
        _settings.General.AlwaysOnTop = on;
        RefreshUi();
        SaveSettings();
        _settingsWindow?.OnHostSettingsChanged();
    }

    /// <summary>Click Effect を今出すか。Laser の描画中は、設定で出すことにしていなければ隠す。</summary>
    private bool ShouldShowClicks =>
        _state.IsClickEffectVisible && (!_state.IsLaserActive || _settings.Laser.ShowClicksWhileDrawing);

    public void SetMagnifierZoom(int zoomPercent)
    {
        if (!SettingsNormalizer.ZoomPercents.Contains(zoomPercent)) return;
        _settings.Magnifier.ZoomPercent = zoomPercent;
        _magnifier?.ApplySettings(_settings.Magnifier);
        RefreshUi();
        SaveSettings();
        _settingsWindow?.OnHostSettingsChanged(); // 開いている設定画面の［適用］を見直す（コードレビュー R1）
    }

    /// <summary>操作パネルの大きさの［−］［＋］（V1.9.0。docs/archive/design-1.9.0.md M4）。表示中の拡大窓は次のフレームで反映する。</summary>
    public void SetMagnifierSize(double width, double height)
    {
        _settings.Magnifier.Width = Math.Clamp(width, SettingsNormalizer.MinMagnifierWidth, SettingsNormalizer.MaxMagnifierWidth);
        _settings.Magnifier.Height = Math.Clamp(height, SettingsNormalizer.MinMagnifierHeight, SettingsNormalizer.MaxMagnifierHeight);
        _magnifier?.ApplySettings(_settings.Magnifier);
        RefreshUi();
        SaveSettings();
        _settingsWindow?.OnHostSettingsChanged(); // 開いている設定画面の［適用］を見直す（コードレビュー R1）
    }

    /// <summary>
    /// 設定画面の［プレビュー］（V1.9.0。docs/archive/design-1.9.0.md M5）。null 以外の間は Master・Magnifier が OFF でも
    /// 拡大窓を出し、渡した（編集中の）倍率・大きさで表示する。null で終え、確定済みの状態に戻す。保存しない。
    /// </summary>
    public void PreviewMagnifier(MagnifierSettings? preview)
    {
        if (IsExiting || _magnifier is null) return;
        _magnifierPreview = preview;
        _magnifier.SetPreview(preview);
        UpdateMagnifierVisibility();
    }

    private void UpdateMagnifierVisibility()
    {
        if (_magnifier is null) return;
        if (_state.IsMagnifierVisible || _magnifierPreview is not null) _magnifier.Start();
        else _magnifier.Stop();
    }

    /// <summary>
    /// Settings 画面で編集中の見た目（Cursor Highlight・Click Effect・Laser）を、保存せずに表示へ反映する（SPEC §10.2・D-31）。
    /// ON/OFF・ショートカット等は確定済みのまま。取り消すときは <see cref="RestoreAppearance"/>。
    /// </summary>
    public void PreviewAppearance(AppSettings draft)
    {
        if (!IsExiting) _overlays?.ApplySettings(SettingsPreview.Compose(_settings, draft));
    }

    /// <summary>プレビューをやめ、確定済みの見た目に戻す（終了処理中は何もしない）。</summary>
    public void RestoreAppearance()
    {
        if (!IsExiting) _overlays?.ApplySettings(_settings);
    }

    /// <summary>Settings 画面の内容を反映する。登録に失敗したショートカットを返す。</summary>
    public SettingsApplyResult ApplySettings(AppSettings newSettings, bool magnifierOn, KeyDisplayMode keyMode)
    {
        SettingsNormalizer.Normalize(newSettings);
        newSettings.ControlPanel = _settings.ControlPanel; // パネルの位置は Settings 画面では編集しない
        newSettings.Memo = SettingsReset.KeepMemoState(newSettings.Memo, _settings.Memo); // メモの位置・大きさ・文字サイズも同じ（M20）
        var triggerModeChanged = newSettings.Laser.TriggerMode != _settings.Laser.TriggerMode;
        var laserMouseChanged = newSettings.Laser.MouseButton != _settings.Laser.MouseButton;
        var penBefore = _settings.Pen;
        _settings = newSettings;
        ApplySettingsToComponents();
        // 書き込み先の組が変わったときだけ所有者と比べる（D9）。捨てたらペンも終える。
        if (_pen is not null && _monitors is not null)
        {
            var targetChanged = !penBefore.SameTargetAs(newSettings.Pen);
            _pen.ApplySettings(penBefore, newSettings.Pen, targetChanged ? _monitors.QuerySnapshot() : _monitors.Snapshot);
            if (targetChanged)
            {
                _penGuide = null; // 次の開始で改めて判定する
                _penSwitchedTarget = null; // 設定で選び直した書き込み先を優先する（V1.8.1）
            }
        }

        _batch = true;
        try
        {
            // 描画方式を変えたら描画中のものは終える（押している間／押すたびの判断が食い違わないように）。
            if (triggerModeChanged) _state.EndAllLaser();
            // マウスボタンの割当を変えたら、旧ボタンによる描画を終える（旧ボタンを離しても新しい割当と一致せず終われないため）。
            else if (laserMouseChanged) _state.EndLaser(LaserTrigger.Mouse);
            _state.SetMaster(_settings.General.MasterEnabled);
            _state.SetCursorHighlight(_settings.CursorHighlight.Enabled);
            _state.SetClickEffect(_settings.ClickEffect.Enabled);
            _state.SetLaser(_settings.Laser.Enabled);
            _state.SetMagnifier(magnifierOn);
            _state.SetKeyDisplayMode(keyMode);
        }
        finally
        {
            _batch = false;
        }

        var failures = Hotkeys.Apply(HotkeyBindings.Parse(_settings.Hotkeys));
        ApplyState(save: false);
        return new SettingsApplyResult(failures, SaveSettings());
    }

    public SettingsSaveResult SaveSettings() => SaveSettingsCore(fromMemo: false);

    /// <summary>
    /// メモの操作（OFF・［×］・移動とリサイズの終了・文字サイズ）による保存（M20 の 3・4）。保存の失敗・復旧は既存のログと状態行の文言で知らせ、
    /// 操作パネルは Memo の行と状態行だけを更新する（RefreshUi のパネルの Z 順の上げ直しを通さない。M19 D20、工程 F の R4）。
    /// </summary>
    private void SaveSettingsFromMemo() => SaveSettingsCore(fromMemo: true);

    private SettingsSaveResult SaveSettingsCore(bool fromMemo)
    {
        _state.WriteTo(_settings);
        _panel?.CapturePlacement(_settings.ControlPanel);
        if (_memo?.CapturePlacement() is { } memoPlacement) _settings.Memo.Window = memoPlacement; // M20 の 3
        var result = _store.TrySave(_settings);
        var previousError = _saveError;
        _saveError = result.Error;
        if (!result.Success) ErrorLog.Write(result.Error!);
        if (_saveError != previousError)
        {
            if (fromMemo) RefreshMemoUi();
            else RefreshUi();
        }
        return result;
    }

    /// <summary>
    /// 確定済みの設定の表示言語が今の表示と違えば、その言語。同じなら null
    /// （「Windows の表示言語に合わせる」と同じ言語の固定を切り替えた場合など。SPEC §34）。
    /// </summary>
    public CultureInfo? PendingLanguage()
    {
        var wanted = UiLanguage.Resolve(_settings.General.Language, _windowsUiCulture);
        return wanted.Name == _uiCulture.Name ? null : wanted;
    }

    /// <summary>
    /// 表示言語を変えるための再起動を、選んだ言語で確認する（AreaShot と同じ方式）。
    /// はいなら再起動を始めて true（すべての画面が閉じられる）。いいえ・失敗なら false（次回の起動で反映）。
    /// </summary>
    public bool OfferRestart(Window owner, CultureInfo wanted)
    {
        // メモの本文の確認（V1.12.0。docs/design-1.12.0.md M10、M19 D26・D27）。終了の確認の表示中は再起動を確認しない。
        var step = _exitGuard.RequestRestart(MemoLength);
        if (step == MemoRestartStep.Ignore)
        {
            TestTrace.Write("exit-confirm", "skipped busy");
            return false;
        }
        var approved = false;
        try
        {
            var noteMemo = step == MemoRestartStep.ConfirmWithMemoNote;
            var message = UiLanguage.Get(nameof(Strings.RestartPrompt), wanted);
            // 保存しない実行時の状態は再起動で OFF に戻ることを書き添える。
            if (_state.KeyDisplayMode != KeyDisplayMode.Off || _state.MagnifierEnabled || _state.IsLaserActive
                || _state.PenActive || _pen?.HasLines == true)
                message += "\n\n" + UiLanguage.Get(nameof(Strings.RestartPromptStateReset), wanted);
            // 本文があれば消えることを書き添え、既定のボタンを［いいえ］にする（J18）。
            if (noteMemo) message += "\n\n" + UiLanguage.Get(nameof(Strings.RestartPromptMemoLost), wanted);
            var answer = MessageBox.Show(owner, message, "PresenterTools", MessageBoxButton.YesNo, MessageBoxImage.Question,
                noteMemo ? MessageBoxResult.No : MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return false;
            // 新しいプロセスを起動する前に判定し直す。確認の間に本文を入力していたら、終了の確認を追加で出す。
            if (MemoExitGuard.NeedsExitConfirmAfterRestart(noteMemo, MemoLength))
            {
                TestTrace.Write("restart-memo", "recheck");
                var again = MessageBox.Show(owner, UiLanguage.Get(nameof(Strings.ExitMemoConfirm), wanted), "PresenterTools",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (again != MessageBoxResult.Yes) return false; // 再起動をやめる（言語は次の起動で反映）
            }
            approved = Restart(wanted);
            return approved;
        }
        finally
        {
            // ［いいえ］・再起動の開始の失敗・確認の例外では必ず旗を下ろす。承認して終了へ進んだ場合は下ろさない。
            if (!approved) _exitGuard.Release();
        }
    }

    /// <summary>メモの本文の長さ（本文そのものは扱わない）。</summary>
    private int MemoLength => _memo?.TextLength ?? 0;

    /// <summary>
    /// 新しいプロセスを --restart 付きで起動してから終了する。新しいプロセスは、このプロセスが
    /// ショートカット・フック・多重起動防止を解放するまで待ってから起動する（App.OnExit で解放する）。
    /// </summary>
    private bool Restart(CultureInfo wanted)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) throw new InvalidOperationException("The executable path is not available.");
            Process.Start(new ProcessStartInfo(exe, App.RestartArgument) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ErrorLog.Write("Restart failed", ex);
            MessageBox.Show(Strings.RestartFailed, "PresenterTools", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        ErrorLog.Write($"Restarting to change the display language: {_uiCulture.Name} -> {wanted.Name}");
        ExitConfirmed(); // 再起動の確認で済んでいるため、終了の確認を重ねない（M10）
        return true;
    }

    /// <summary>
    /// 操作パネル・トレイの［終了］。メモに本文があれば確認する（V1.12.0。docs/design-1.12.0.md M10、M19 D26）。
    /// 確認の表示中の 2 つ目の終了・再起動の要求は無視する。
    /// </summary>
    public void Exit()
    {
        if (IsExiting) return;
        switch (_exitGuard.RequestExit(MemoLength))
        {
            case MemoExitStep.Ignore:
                TestTrace.Write("exit-confirm", "skipped busy");
                return;
            case MemoExitStep.Proceed:
                TestTrace.Write("exit-confirm", "skipped");
                ExitConfirmed();
                return;
        }
        var approved = false;
        try
        {
            TestTrace.Write("exit-confirm", "shown");
            // 所有者は見えていて最小化していないメモ、無ければ同じ条件の操作パネル、どちらも無ければ所有者なし。
            Window? owner = _memo is { IsShownNormally: true } memo ? memo
                : _panel is { IsVisible: true, WindowState: not WindowState.Minimized } panel ? panel
                : null;
            var answer = owner is null
                ? MessageBox.Show(Strings.ExitMemoConfirm, "PresenterTools", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                : MessageBox.Show(owner, Strings.ExitMemoConfirm, "PresenterTools", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            approved = answer == MessageBoxResult.Yes;
            TestTrace.Write("exit-confirm", approved ? "yes" : "no");
        }
        finally
        {
            // ［いいえ］・確認の例外では旗を下ろす。［はい］はそのまま終了へ進む（確認の後の本文の状態にかかわらず）。
            if (!approved) _exitGuard.Release();
        }
        if (approved) ExitConfirmed();
    }

    /// <summary>確定した終了（確認の後・確認が要らない場合・言語の変更による再起動）。</summary>
    private void ExitConfirmed()
    {
        if (IsExiting) return;
        SaveSettings();
        IsExiting = true;
        Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        IsExiting = true;
        _state.Changed -= OnStateChanged;
        _keyTimer.Stop();
        StopPasswordGate();
        _focusWorker?.Dispose();   // 以後の通知は回の番号で捨てる。購読の解除は 2 秒で打ち切る
        _focusWorker = null;
        _keyModel.Clear();
        _settingsWindow?.Close();
        // メモの窓は確定した終了で閉じて破棄する（本文はプロセスとともに消える。M10）。
        if (_memo is { } memo)
        {
            _memo = null;
            try { memo.CloseForGood(); }
            catch (InvalidOperationException) { } // 閉じる途中など
        }
        if (_pen?.IsActive == true) _pen.Deactivate("exit");
        _pen?.Dispose();           // 描線はプロセスとともに消える
        _pen = null;
        _hook?.Dispose();          // フック解除（SPEC §22）
        _hotkeys?.Dispose();       // ホットキー解除
        _magnifier?.Dispose();
        _overlays?.Dispose();
        _tray?.Dispose();
        _monitors?.Dispose();
        _panel?.Close();
        _hook = null;
        _hotkeys = null;
        _magnifier = null;
        _overlays = null;
        _tray = null;
        _monitors = null;
        _panel = null;
    }

    // ---- 状態の反映 ----

    private void LoadSettings()
    {
        var result = _store.Load();
        _settings = result.Settings;
        // 表示言語は、通知文・トレイ・画面を作る前に決める（以降の画面・メッセージはこの言語で出る。SPEC §34）。
        _uiCulture = UiLanguage.Resolve(_settings.General.Language, _windowsUiCulture);
        UiLanguage.Apply(_uiCulture);
        _loadNotice = result.Status switch
        {
            SettingsLoadStatus.Corrupted => result.BackupPath is null
                ? Strings.LoadCorrupted
                : string.Format(Strings.LoadCorruptedBackupFormat, Path.GetFileName(result.BackupPath)),
            SettingsLoadStatus.ReadFailed => Strings.LoadReadFailed,
            SettingsLoadStatus.Loaded when result.Corrections.Count > 0 => Strings.LoadCorrected,
            _ => null,
        };
        if (result.Status is SettingsLoadStatus.Corrupted or SettingsLoadStatus.ReadFailed)
            ErrorLog.Write($"Settings load: {_store.FilePath} {result.Status} {result.Error}");
        else if (result.Corrections.Count > 0)
            ErrorLog.Write("Settings corrected: " + string.Join(", ", result.Corrections));
    }

    private void ApplySettingsToComponents()
    {
        _overlays?.ApplySettings(_settings);
        _magnifier?.ApplySettings(_settings.Magnifier);
        var suppressed = _settings.General.HideOwnShortcutsInKeyDisplay
            ? HotkeyBindings.Parse(_settings.Hotkeys).Values
            : Enumerable.Empty<Shortcut>();
        _keyModel.Options = KeyDisplayOptions.FromSettings(_settings.KeyDisplay, suppressed);
        if (!_keyModel.IsEmpty) RefreshKeyDisplay(); // 表示中の内容を新しい設定で描き直す（期限は変えない。V1.13.0）
        _memo?.ApplySettings(_settings.Memo);
    }

    private void OnStateChanged(object? sender, StateChangedEventArgs e)
    {
        // メモの表示・ピンは ApplyState を通さない（Laser 中の ClearClicks などの既存の反映を走らせない。M3、M19 D20）。
        if (e.Kind == StateChangeKind.Memo)
        {
            UpdateMemo();
            return;
        }
        if (!_batch) ApplyState(save: e.PersistSettings);
    }

    // ---- メモの窓（V1.12.0。docs/design-1.12.0.md M3・M6・M12・M13） ----

    /// <summary>
    /// 状態と窓の実際の状態（可視・最前面）を比べ、違うときだけ窓を操作する（他の機能の操作で置き直さない）。
    /// 窓は最初の［ON］で作る。作成・再表示の失敗では状態を 1 回だけ OFF に戻し、操作パネルの状態行で知らせる。
    /// 最小化中は ON のまま（窓は可視なので操作しない。J7）。ショートカット（<see cref="_memoBringUp"/>）では通常の大きさに戻す。
    /// </summary>
    private void UpdateMemo()
    {
        if (_memoUpdating || IsExiting)
        {
            RefreshMemoUi();
            return;
        }
        _memoUpdating = true;
        var hidden = false;
        try
        {
            if (_state.MemoVisible)
            {
                if (_memo is null) CreateMemo();
                else if (!_memo.IsVisible) ReshowMemo(_memo);
                else if (_memoBringUp) ReshowMemo(_memo);
                else if (_memo.IsPinned != _state.MemoPinned) _memo.ApplyPin(_state.MemoPinned);
            }
            else if (_memo is { IsVisible: true } shown)
            {
                shown.HideMemo();
                hidden = true;
            }
            // 非表示の間のピンは次の表示で使う（ShowInactive に渡す）。
        }
        finally
        {
            _memoUpdating = false;
        }
        // OFF（［×］・Alt+F4 を含む）で位置・大きさを保存する（M20 の 3）。保存結果は下の RefreshMemoUi で状態行に出る（R4）。
        if (hidden) SaveSettingsFromMemo();
        RefreshMemoUi();
    }

    /// <summary>
    /// メモの表示／非表示のショートカット（V1.13.0。docs/design-1.13.0.md M3）。前面のアプリと入力先は変えない。
    /// 終了・再起動の確認中と、メモが持ち主の警告の表示中は、その持ち主の窓を隠さないよう何もしない（J3・J16）。
    /// </summary>
    private void ToggleMemoByShortcut()
    {
        if (IsExiting || _memoUpdating || _exitGuard.IsConfirming || _memo?.IsShowingMessage == true)
        {
            TestTrace.Write("memo-key", "ignored");
            return;
        }
        if (MemoShortcut.Decide(_state.MemoVisible, _state.MemoPinned, _memo?.IsMinimized == true) == MemoShortcutResult.Hide)
        {
            TestTrace.Write("memo-key", "hide");
            _state.SetMemo(false);
            return;
        }
        TestTrace.Write("memo-key", "show");
        _memoBringUp = true;
        try
        {
            if (!_state.ShowMemoPinned()) UpdateMemo(); // 両方 ON で最小化だけのときは通知が来ない
        }
        finally
        {
            _memoBringUp = false;
        }
    }

    /// <summary>メモの窓の移動・大きさの変更が終わった（WM_EXITSIZEMOVE。M20 の 3）。位置・大きさを保存する。</summary>
    internal void OnMemoPlacementChanged()
    {
        if (!IsExiting) SaveSettingsFromMemo();
    }

    /// <summary>メモの文字サイズを［＋］［−］で変えた（M20 の 4）。［文字サイズを記憶する］が ON のときだけ保存する。</summary>
    internal void OnMemoFontChanged(double size)
    {
        if (IsExiting || !_settings.Memo.RememberFontSize) return;
        _settings.Memo.FontSize = size;
        SaveSettingsFromMemo();
    }

    private void CreateMemo()
    {
        MemoWindow? created = null;
        try
        {
            MemoFault.ThrowIfCreate(); // Debug の試験用（create）
            created = new MemoWindow(this, _settings.Memo);
            created.ShowInactive(_state.MemoPinned);
            _memo = created;
            _memoNotice = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 作りかけの窓を閉じて破棄する（Close の例外は捨てる）。ログには例外の型とメッセージだけ（本文は無い）。
            if (created is not null)
            {
                try { created.CloseForGood(); }
                catch (Exception) { }
            }
            ErrorLog.Write($"Memo: could not create the window. {ex.GetType().Name}: {ex.Message}");
            TestTrace.Write("memo-fail", "create");
            _memoNotice = Strings.StatusMemoShowFailed;
            _state.SetMemo(false); // 反映中の旗で再入しない
        }
    }

    private void ReshowMemo(MemoWindow memo)
    {
        try
        {
            if (memo.IsVisible) memo.BringUpInactive();
            else memo.ShowInactive(_state.MemoPinned);
            _memoNotice = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 窓と本文は捨てずに残す。表示の途中（Show() の後）の例外なら隠してから OFF にする（M19 D20）。次の［ON］で再び試す。
            try { memo.HideMemo(); }
            catch (Exception) { }
            ErrorLog.Write($"Memo: could not show the window. {ex.GetType().Name}: {ex.Message}");
            TestTrace.Write("memo-fail", "show");
            _memoNotice = Strings.StatusMemoShowFailed;
            _state.SetMemo(false);
        }
    }

    /// <summary>操作パネルの Memo の行と状態行だけを更新する（Z 順に触れない。M19 D20）。</summary>
    private void RefreshMemoUi() => _panel?.RefreshMemo(_state.MemoVisible, _state.MemoPinned, BuildStatus());

    /// <summary>メモの配置に使うモニターの一覧（M12）。</summary>
    internal MonitorService? MonitorsForMemo => _monitors;

    /// <summary>メモの初期の位置の対象の画面。操作パネルが見えていればそのモニター、無ければプライマリ（M12）。</summary>
    internal MonitorInfo? MemoTargetMonitor()
    {
        if (_monitors is null) return null;
        if (_panel is { IsVisible: true, WindowState: not WindowState.Minimized } panel && panel.Handle != IntPtr.Zero)
            return _monitors.FromWindow(panel.Handle);
        return _monitors.Primary;
    }

    /// <summary>
    /// Memo の上に置く窓か（M6 の 2、M19 D17）。PresenterTools のクリック透過の窓（オーバーレイ・リング・押下中の印・拡大窓・
    /// 画面の識別）とペンの入力面（いずれも <see cref="PinnedBoundsWindow"/>）、ペンのメニューの Popup、ペン中の操作パネル。
    /// </summary>
    internal bool IsAboveMemoWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.RootVisual is PinnedBoundsWindow) return true;
        if (_pen is { } pen && pen.MenuHandles.Contains(hwnd)) return true;
        return _pen?.IsActive == true && _panel is { } p && p.Handle == hwnd;
    }

    private void ApplyState(bool save)
    {
        if (_overlays is null || _magnifier is null) return;
        _overlays.SetVisible(_state.MasterEnabled);

        // 画面ペン: Master OFF などで状態が OFF になったら入力面を閉じる（線は残す。D2・D7）。
        if (_pen is not null)
        {
            if (!_state.IsPenActive && _pen.IsActive) _pen.Deactivate(_penEndReason ?? "master");
            var masterTurnedOn = _state.MasterEnabled && !_masterWasEnabled;
            _masterWasEnabled = _state.MasterEnabled;
            if (masterTurnedOn && _pen.Owner is not null) RecheckPen("master"); // 契機 (3)
        }

        // Key Display: モードが変わったら表示中の文字列を即座に消す（SPEC §15.1）。
        if (_keyModel.SetMode(_state.EffectiveKeyDisplayMode))
        {
            _keyTimer.Stop();
            _overlays.HideKeyDisplay();
        }

        var laserActive = _state.IsLaserActive;
        if (laserActive != _laserWasActive)
        {
            _laserWasActive = laserActive;
            _overlays.SetLaserActive(laserActive, CursorPosition());
        }
        if (!_state.LaserTriggers.HasFlag(LaserTrigger.Keyboard)) _laserHoldKey = 0;

        UpdateRing(trace: false);
        if (!ShouldShowClicks) _overlays.HideHold();
        // 描画を始めたクリック自身と直前のクリックの波紋・札も、描画中は見せない。
        // Click Effect の OFF では消さない（出ている波紋・札は寿命で消える。コードレビュー R1）。
        if (laserActive && !_settings.Laser.ShowClicksWhileDrawing) _overlays.ClearClicks();

        UpdateMagnifierVisibility();

        UpdateHooks();
        UpdatePasswordGate();
        RefreshUi();
        if (save) SaveSettings();
    }

    // ---- パスワード欄での自動非表示（V1.6.0。詳細設計 §2） ----

    /// <summary>最終の状態から、監視を 1 回だけ開始・停止する（§2.4）。</summary>
    private void UpdatePasswordGate()
    {
        var want = !IsExiting && _hook is not null
            && _state.EffectiveKeyDisplayMode != KeyDisplayMode.Off
            && _settings.KeyDisplay.HidePasswordInput;
        if (want == _gate.IsActive) return;
        if (!want)
        {
            StopPasswordGate();
            return;
        }
        _focusWorker ??= new FocusWatchWorker(new UiaFocusedFieldProbe(), Stopwatch.GetTimestamp,
            ticks => TimeSpan.FromSeconds((double)ticks / Stopwatch.Frequency),
            notice => _dispatcher.BeginInvoke(DispatcherPriority.Input, () => OnFocusNotice(notice)),
            kind => _dispatcher.BeginInvoke(() => ErrorLog.Write("Password field check failed: " + kind)));
#if DEBUG
        _focusWorker.Trace ??= what => TestTrace.Write("worker", what);
#endif
        var generation = _gate.Start(Stopwatch.GetTimestamp());
        _focusWorker.Start(generation, _gate.NextQueryAt); // 開始時の照会を購読より先に行う
        TestTrace.Write("gate-start", generation.ToString(CultureInfo.InvariantCulture));
        PumpGate();
    }

    /// <summary>監視を止め、保留を捨てる。離したイベントだけは表示処理へ渡す（§2.3）。</summary>
    private void StopPasswordGate()
    {
        if (!_gate.IsActive) return;
        _gateTimer.Stop();
        _focusWorker?.Stop();
        foreach (var up in _gate.Stop()) _keyModel.Process(up, Now);
        TestTrace.Write("gate-stop");
    }

    private void OnFocusNotice(FocusNotice notice)
    {
        if (!_gate.IsActive || notice.Generation != _gate.Generation) return; // 停止・終了後や古い回の通知（D2）
        if (notice.Kind == FocusNoticeKind.QueryFailed)
        {
            _gate.OnQueryFailed(notice.Generation, notice.Time);
            TestTrace.Write("query-failed");
        }
        else
        {
            var isEvent = notice.Kind == FocusNoticeKind.Event;
            _gate.OnObservation(notice.Generation, notice.Field, notice.Time, notice.Foreground, isEvent, notice.End);
            TestTrace.Write(isEvent ? "event" : "query", $"{notice.Field}\t{notice.Time}\t{notice.End}");
        }
        PumpGate();
    }

    /// <summary>判定の済んだキーを順に表示処理へ渡し、次の照会と時間切れを予約する。</summary>
    private void PumpGate()
    {
        if (!_gate.IsActive) return;
        // 実行中の照会を判定に知らせてから判定する（区切りより前に始めた照会の結果を待つため。R1・R4）。
        if (_focusWorker?.LastQueryStart(_gate.Generation) is { } started) _gate.NoteQueryStarted(started);
        var resolved = _gate.TakeResolved(Stopwatch.GetTimestamp());
        foreach (var key in resolved)
        {
            // 表示先は、キーを押した時の前面の窓のモニター（§2.4、D6）。
            if (key.Foreground != IntPtr.Zero && _hook?.IsOwnWindow(key.Foreground) == false) _lastExternalForeground = key.Foreground;
            if (key.Hidden)
            {
                _keyModel.ObserveHidden(key.Input);
                TestTrace.Write("hide-key", key.Timestamp.ToString(CultureInfo.InvariantCulture));
                ClearKeyDisplayForPassword();
            }
            else
            {
                if (key.Input.IsKeyDown) TestTrace.Write("show-key", key.Timestamp.ToString(CultureInfo.InvariantCulture));
                if (_keyModel.Process(key.Input, Now)) RefreshKeyDisplay();
            }
        }
        if (_gate.ConsumePasswordObserved()) ClearKeyDisplayForPassword();
        if (_gate.TimedOutCount > 0 && !_gateTimeoutLogged)
        {
            _gateTimeoutLogged = true;
            ErrorLog.Write("Password field check timed out");
        }

        if (_gate.NextQueryAt is { } at) _focusWorker?.RequestQuery(_gate.Generation, at);
        _gateTimer.Stop();
        if (_gate.NextTimeoutAt is { } deadline)
        {
            var wait = TimeSpan.FromSeconds((double)(deadline - Stopwatch.GetTimestamp()) / Stopwatch.Frequency);
            _gateTimer.Interval = wait < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : wait;
            _gateTimer.Start();
        }
    }

    /// <summary>表示中の文字・キー名を消す。除外中のショートカットの押下状態は残す（§2.3、D4）。</summary>
    private void ClearKeyDisplayForPassword()
    {
        var wasEmpty = _keyModel.IsEmpty;
        _keyModel.ClearDisplay();
        _keyTimer.Stop();
        _overlays?.HideKeyDisplay();
        if (!wasEmpty) TestTrace.Write("clear");
    }

    /// <summary>必要なときだけフックを導入する（SPEC §11.4・§21）。</summary>
    private void UpdateHooks()
    {
        if (_hook is null) return;
        var master = _state.MasterEnabled;
        var laserButton = _state.IsLaserReady ? _settings.Laser.MouseButton : MouseTriggerButton.None;
        var magnifierButton = master ? _settings.Magnifier.MouseButton : MouseTriggerButton.None;
        var mouse = master && (_state.CursorHighlightEnabled || _state.ClickEffectEnabled || _state.LaserEnabled
            || laserButton != MouseTriggerButton.None || magnifierButton != MouseTriggerButton.None);
        var keyboard = _state.EffectiveKeyDisplayMode != KeyDisplayMode.Off;
        _hook.Configure(mouse, keyboard, laserButton, magnifierButton);
    }

    private void RefreshUi()
    {
        _panel?.Refresh(_state, _settings, BuildStatus(), BuildShortcutHints(), IsHotkeyFailed);
        _tray?.Update(_state);
    }

    /// <summary>操作パネルに添えるショートカットの表記（SPEC §10.1）。表示しない設定なら空。</summary>
    private ShortcutHints BuildShortcutHints() =>
        _settings.General.ShowShortcutsInPanel
            ? ShortcutHints.Build(HotkeyBindings.Parse(_settings.Hotkeys), ControlPanelWindow.ShortcutActions)
            : ShortcutHints.Empty;

    private bool IsHotkeyFailed(HotkeyAction action) => _hotkeys?.Get(action)?.Status == HotkeyStatus.Failed;

    private string? BuildStatus()
    {
        var lines = new List<string>();
        var failed = _hotkeys?.Failures.Count() ?? 0;
        if (failed > 0) lines.Add(string.Format(Strings.StatusHotkeyFailedFormat, failed));
        // 設定画面のショートカット欄にフォーカスがある間は全ショートカットを一時解除している（D-17）。押しても反応しない理由を示す。
        if (_hotkeys?.IsSuspended == true) lines.Add(Strings.StatusHotkeysSuspended);
        if (_hookError is not null) lines.Add("⚠ " + _hookError);
        if (_saveError is not null) lines.Add("⚠ " + _saveError);
        if (_penNotice is not null) lines.Add("ℹ " + _penNotice);
        if (_memoNotice is not null) lines.Add("⚠ " + _memoNotice);
        if (_loadNotice is not null) lines.Add("ℹ " + _loadNotice);
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    private static PointInt CursorPosition() =>
        GetCursorPos(out var p) ? new PointInt(p.X, p.Y) : default;

    // ---- 入力 ----

    private void OnHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.ToggleMaster:
                _state.ToggleMaster();
                break;
            case HotkeyAction.ShowControlPanel:
                ShowPanel();
                break;
            case HotkeyAction.ToggleCursorHighlight:
                _state.SetCursorHighlight(!_state.CursorHighlightEnabled);
                break;
            case HotkeyAction.ToggleClickEffect:
                _state.SetClickEffect(!_state.ClickEffectEnabled);
                break;
            case HotkeyAction.ToggleLaser:
                _state.ToggleLaser();
                break;
            case HotkeyAction.LaserHold:
                if (IsLaserToggleMode)
                {
                    _state.ToggleLaserDrawing(LaserTrigger.Keyboard);
                    break;
                }
                var key = Hotkeys.Get(HotkeyAction.LaserHold)?.Shortcut.Key ?? 0;
                if (key != 0 && _state.BeginLaser(LaserTrigger.Keyboard)) _laserHoldKey = key;
                break;
            case HotkeyAction.ToggleMagnifier:
                _state.ToggleMagnifier();
                break;
            case HotkeyAction.ToggleKeyDisplay:
                _state.ToggleKeyDisplay();
                break;
            case HotkeyAction.TogglePen:
                TogglePen(fromHotkey: true);
                break;
            case HotkeyAction.ClearPen:
                ClearPenLines();
                break;
            case HotkeyAction.ToggleMemo:
                ToggleMemoByShortcut();
                break;
        }
    }

    /// <summary>
    /// ペンの全消去のショートカット（V1.11.0。docs/archive/design-1.11.0.md C4）。ペンの ON/OFF にかかわらず、
    /// Master ON・設定画面を閉じている・線がある、のときだけ消す。案内は出さない（J2）。
    /// </summary>
    private void ClearPenLines()
    {
        if (_pen is null || IsExiting) return;
        var decision = PenClearRule.Decide(_state.MasterEnabled, IsSettingsOpen, _pen.HasLines);
        if (decision == PenClearDecision.Cleared) _pen.ClearByShortcut(); // cleared の記録は消去の後に 1 回だけ書く
        else TestTrace.Write("pen-clear-key", PenClearRule.TraceName(decision));
    }

    private bool IsLaserToggleMode => _settings.Laser.TriggerMode == LaserTriggerMode.Toggle;

    /// <summary>
    /// アニメーション中のフレームごと。Hold では Laser 描画キーが離されたら、Toggle と操作パネルの［描く］では Esc が押されたら ACTIVE を終える。
    /// Esc は観測するだけで、前面のアプリにもそのまま届く（SPEC §8.4）。
    /// </summary>
    private void OnFrame()
    {
        if (_laserHoldKey != 0 && !IsKeyDown(_laserHoldKey))
        {
            _laserHoldKey = 0;
            _state.EndLaser(LaserTrigger.Keyboard);
        }
        // 操作パネルの［描く］で始めた描画は、描画方式に関係なく Esc で終えられる。
        var escEnds = IsLaserToggleMode || _state.LaserTriggers.HasFlag(LaserTrigger.Panel);
        if (escEnds && _state.IsLaserActive && IsKeyDown(VirtualKeys.Escape)) _state.EndAllLaser();
    }

    private void OnMouseMoved(PointInt p)
    {
        if (_overlays is null) return;
        if (_state.IsLaserActive) _overlays.AddLaserPoint(p);
        else if (_state.IsCursorHighlightVisible)
        {
            // ペン中の書き込み先ではリングを隠し、出たら現在位置に出し直す（D8）。
            if (_pen?.Covers(p) == true) _overlays.SetRingVisible(false);
            else _overlays.SetRingVisible(true, p);
        }
        _overlays.MoveHold(p);
    }

    private void OnMouseButton(MouseButtonKind kind, bool down, PointInt p)
    {
        switch (kind)
        {
            case MouseButtonKind.Left:
            case MouseButtonKind.Right:
                if (_overlays is null) break;
                var isRight = kind == MouseButtonKind.Right;
                // ペン中の書き込み先でのクリックには波紋・押下中の印を出さない（D8）。
                var effect = ShouldShowClicks && _pen?.Covers(p) != true;
                if (down && effect) _overlays.AddClick(p, isRight);
                // 解放は常に伝える（表示中に OFF にされても押下状態を残さないため）。
                if (effect || !down) _overlays.SetButtonHeld(isRight, down, p);
                break;
            case MouseButtonKind.XButton1:
            case MouseButtonKind.XButton2:
                var button = kind == MouseButtonKind.XButton1 ? MouseTriggerButton.XButton1 : MouseTriggerButton.XButton2;
                if (button == _settings.Laser.MouseButton)
                {
                    if (IsLaserToggleMode)
                    {
                        if (down) _state.ToggleLaserDrawing(LaserTrigger.Mouse);
                    }
                    else if (down) _state.BeginLaser(LaserTrigger.Mouse);
                    else _state.EndLaser(LaserTrigger.Mouse);
                }
                else if (button == _settings.Magnifier.MouseButton && down && _state.MasterEnabled)
                {
                    _state.ToggleMagnifier();
                }
                break;
        }
    }

    private void OnKeyEvent(KeyInput input, IntPtr foreground, long timestamp)
    {
        if (_hook is null) return;
        if (_gate.IsActive)
        {
            // パスワード欄での自動非表示が働いている間は、判定が済むまで保留する（V1.6.0。詳細設計 §2）。
            _gate.Enqueue(input, timestamp, foreground);
            PumpGate();
            return;
        }
        if (foreground != IntPtr.Zero && !_hook.IsOwnWindow(foreground)) _lastExternalForeground = foreground;
        if (_keyModel.Process(input, Now)) RefreshKeyDisplay();
    }

    private void RefreshKeyDisplay()
    {
        if (_overlays is null || _monitors is null) return;
        // 表示先はアクティブウィンドウのモニター。自分のウィンドウなら直前の他アプリのモニター（SPEC §13）。
        var target = _lastExternalForeground != IntPtr.Zero ? _monitors.FromWindow(_lastExternalForeground) : _monitors.Primary;
        _overlays.ShowKeyDisplay(target, _keyModel);
        TestTrace.Write("show", $"{TestTrace.Map(_keyModel.DisplayText)}\t{TestTrace.MapChord(_keyModel.ChordKeys)}\t{target.DeviceName}");
        ScheduleKeyTimer();
    }

    private void ScheduleKeyTimer()
    {
        _keyTimer.Stop();
        if (_keyModel.NextDeadline is not { } deadline) return;
        var wait = deadline - Now;
        _keyTimer.Interval = wait < TimeSpan.FromMilliseconds(15) ? TimeSpan.FromMilliseconds(15) : wait;
        _keyTimer.Start();
    }

    private void OnKeyTimer(object? sender, EventArgs e)
    {
        _keyTimer.Stop();
        if (_keyModel.Tick(Now)) RefreshKeyDisplay();
        else ScheduleKeyTimer();
    }

    private void OnHookFailed(bool mouse, int error)
    {
        var feature = mouse ? Strings.HookFeatureMouse : Strings.HookFeatureKeyboard;
        _hookError = string.Format(Strings.HookFailedFormat, feature, error);
        ErrorLog.Write(_hookError);
        RefreshUi();
    }

    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        if (_overlays is null || _monitors is null) return;
        // 順序は docs/archive/design-1.7.0.md D11 の「再構築の順序」。
        _pen?.Detach();
        _overlays.Rebuild();
        _panel?.EnsureOnScreen(_monitors.Monitors);
        _memo?.OnDisplaysChanged(); // 表示中のメモを見える位置へ戻す（窓は作り直さない。M12）
        _pen?.OnDisplaysChanged("settings-changed", _monitors.Snapshot, _overlays);
        ClearPenGuideIfResolved(_monitors.Snapshot);
        ApplyState(save: false);
        RaisePanel();
        _settingsWindow?.OnDisplaysChanged();
    }
}
