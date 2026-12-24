using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PresenterTools.Core.Geometry;
using PresenterTools.Core.Localization;
using PresenterTools.Core.Memo;
using PresenterTools.Core.Models;
using PresenterTools.Services;
using PresenterTools.UI.Controls;
using static PresenterTools.Interop.NativeMethods;

namespace PresenterTools.UI;

/// <summary>
/// メモの窓（V1.12.0。docs/design-1.12.0.md M4〜M8・M12、M19 D16〜D21）。
/// 操作パネルの［ON］で遅延生成し、終了まで同じ窓を隠す・出すだけ（本文・Undo・位置・大きさ・文字サイズを保つ）。
/// 本文はこの窓の TextBox の中だけに持ち、ファイル・ログ・試験の記録に書かない（M10）。
/// 自分からフォーカスを取りに行かない（表示の操作の中以外で Activate・SetForegroundWindow・タイマーを使わない。M5）。
/// </summary>
public partial class MemoWindow : Window
{
    private readonly AppHost _host;
    private readonly WhitespaceAdorner _marks;
    private IntPtr _hwnd;
    /// <summary>一度でも表示して配置を決めたか（2 回目以降はプロセス内で覚えている位置・大きさ）。</summary>
    private bool _placed;
    /// <summary>通常の大きさのときの最後の矩形（物理ピクセル）。隠した・最小化した窓を出し直すときの基準。</summary>
    private RectInt _lastNormalRect;
    private bool _allowClose;
    private bool _discarded;
    /// <summary>本文のクリック（PreviewMouseDown）の直後の 1 回だけ有効（M19 D16 の代替の方式）。</summary>
    private bool _bodyClickPending;
    /// <summary>IME の組成中（M7・M19 D19、R1）。組成中は Memo のコピー・貼り付け・メニューの操作をしない。</summary>
    private readonly MemoComposition _composition = new();
    private bool _composing => _composition.IsComposing;
    private bool _redrawPending;
    private bool _retryArmed;
    private long _editStamp;
    /// <summary>settings.json に保存した位置・大きさ（M20 の 3）。最初の表示で使ったら null にする。</summary>
    private MemoWindowSettings? _savedWindow;

    public MemoWindow(AppHost host, MemoSettings settings)
    {
        _host = host;
        InitializeComponent();
        // 文字サイズ: ［文字サイズを記憶する］が ON なら保存値（段に丸める）、OFF・未保存・範囲外は 22（M20 の 4）。
        Body.FontSize = MemoText.InitialFontSize(settings.RememberFontSize, settings.FontSize);
        // 保存した位置・大きさ（M20 の 3）。起動後の最初の表示で 1 回だけ使う。
        _savedWindow = settings.Window?.Clone();

        _marks = new WhitespaceAdorner(Body)
        {
            LayoutNotReady = OnMarksLayoutNotReady,
            Drawn = OnMarksDrawn,
        };
        ApplySettings(settings);

        // ---- 本文の編集（M7） ----
        Body.ContextMenu = BuildMenu();
        Body.ContextMenuOpening += OnContextMenuOpening;
        // TextBox のクラスの既定の処理（Executed）より先に呼ばれる、トンネルの PreviewExecuted で受ける。
        // Ctrl+C／Ctrl+Insert、Ctrl+X／Shift+Delete、Ctrl+V／Shift+Insert はこの 3 つのコマンドを通る。工程 D の GUI 試験（T-03）で確認する。
        CommandManager.AddPreviewCanExecuteHandler(Body, OnPreviewCanExecute);
        CommandManager.AddPreviewExecutedHandler(Body, OnPreviewExecuted);
        // ドラッグ＆ドロップは受けない（J8）。AllowDrop = false に加え、本文の中の移動のドロップも断る。
        Body.AddHandler(DragDrop.PreviewDragEnterEvent, new DragEventHandler(RejectDrop), handledEventsToo: true);
        Body.AddHandler(DragDrop.PreviewDragOverEvent, new DragEventHandler(RejectDrop), handledEventsToo: true);
        Body.AddHandler(DragDrop.PreviewDropEvent, new DragEventHandler(RejectDrop), handledEventsToo: true);

        // IME の組成の追跡（M19 D19、工程 F の R1）。組成のイベントは Handled にしない。
        // 開始・文字の残る更新で立て、文字が空になった更新（取り消し・全部の削除）・確定・フォーカスの喪失で下ろす。IMM の照会は使わない。
        TextCompositionManager.AddPreviewTextInputStartHandler(Body, (_, e) =>
            OnComposition("start", CompositionLength(e), _composition.Started));
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Body, (_, e) =>
        {
            var length = CompositionLength(e);
            OnComposition("update", length, () => _composition.Updated(length));
        });
        TextCompositionManager.AddPreviewTextInputHandler(Body, (_, e) => OnComposition("end", e.Text?.Length ?? 0, _composition.Completed));
        Body.LostKeyboardFocus += (_, _) => OnComposition("lost-focus", 0, _composition.LostFocus);

        // ---- 印の描き直しの契機（M8） ----
        Body.TextChanged += OnBodyTextChanged;
        Body.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ScheduleMarks()));
        Body.SizeChanged += (_, _) => ScheduleMarks();
        Body.IsVisibleChanged += (_, _) => ScheduleMarks();
        DpiChanged += (_, _) => ScheduleMarks();
        Loaded += (_, _) =>
        {
            AdornerLayer.GetAdornerLayer(Body)?.Add(_marks);
            ScheduleMarks();
        };

        // ---- フォーカス（M5、M19 D16） ----
        Body.PreviewMouseDown += (_, _) => _bodyClickPending = true;
        Activated += OnActivatedMemo;
        Deactivated += OnDeactivatedMemo;

        // ---- 配置（M12） ----
        LocationChanged += (_, _) => RememberNormalRect();
        SizeChanged += (_, _) => RememberNormalRect();
        StateChanged += OnStateChangedMemo;

        UpdateFontButtons();
    }

    /// <summary>本文の長さ（UTF-16 のコード単位。終了・再起動の確認に使う。本文そのものは渡さない）。</summary>
    public int TextLength => Body.Text.Length;

    /// <summary>窓のハンドル（作成前は 0）。</summary>
    public IntPtr Handle => _hwnd;

    /// <summary>ピン（最前面）を適用済みか。</summary>
    public bool IsPinned => Topmost;

    /// <summary>見えていて最小化していない（終了の確認の所有者に使う。M10）。</summary>
    public bool IsShownNormally => IsVisible && WindowState != WindowState.Minimized;

    /// <summary>最小化している。</summary>
    public bool IsMinimized => _hwnd != IntPtr.Zero && IsIconic(_hwnd);

    /// <summary>この窓が持ち主の警告を出している（その間はショートカットで隠さない。V1.13.0 J16）。</summary>
    public bool IsShowingMessage { get; private set; }

    private void ShowMessage(string text, MessageBoxImage image)
    {
        IsShowingMessage = true;
        try { MessageBox.Show(this, text, "PresenterTools", MessageBoxButton.OK, image); }
        finally { IsShowingMessage = false; }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 移動・大きさの変更の終了で位置・大きさを保存する（M20 の 3）。
        if (msg == WM_EXITSIZEMOVE && !_discarded)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_discarded) return;
                RememberNormalRect();
                _host.OnMemoPlacementChanged();
            });
        return IntPtr.Zero;
    }

    // ---- 右端の操作列（M20 の 5） ----

    /// <summary>
    /// ［⠿］の左ボタンの押下を、タイトルバーの押下として Windows に渡す（通常の移動・スナップ）。
    /// ダブルクリックは渡さないので最大化しない。窓がアクティブになっても本文のクリックではないため、フォーカスは FocusSink（M5）。
    /// </summary>
    private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1 || _hwnd == IntPtr.Zero) return;
        e.Handled = true;
        ReleaseCapture();
        SendMessage(_hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    /// <summary>［×］は［OFF］と同じ（隠すだけ。M3）。</summary>
    private void OnCloseClick(object sender, RoutedEventArgs e) => _host.State.SetMemo(false);

    /// <summary>
    /// 保存する位置・大きさ（M20 の 3）。位置は物理ピクセル、大きさは窓の中心の画面の拡大率で割った DIP。その拡大率も残す（R2）。
    /// 最大化・最小化中は最後の通常の矩形（RestoreBounds 相当）。一度も表示していなければ null（保存値を変えない）。
    /// </summary>
    public MemoWindowSettings? CapturePlacement()
    {
        if (_discarded) return null;
        RememberNormalRect();
        if (!_placed || _lastNormalRect.IsEmpty || _host.MonitorsForMemo is not { } monitors) return null;
        var r = _lastNormalRect;
        var scale = monitors.FromPoint(new PointInt(r.Left + r.Width / 2, r.Top + r.Height / 2)).DpiScale;
        if (!(scale > 0)) scale = 1.0;
        return new MemoWindowSettings
        {
            Left = r.Left,
            Top = r.Top,
            Width = Math.Round(r.Width / scale, 2),
            Height = Math.Round(r.Height / scale, 2),
            Scale = scale,
        };
    }

    // ---- 表示・非表示（M3・M5・M12） ----

    /// <summary>
    /// フォーカスを移さずに表示する（M5 の表示の手順、M19 D16）。前面の HWND の記録 → ハンドルの確保・配置・通常の大きさへの復元 → Show() の順。
    /// 最大化のまま隠していた窓は通常の大きさで出す（J15）。表示の後に前面がメモになっていたら、記録した窓へ戻す。
    /// </summary>
    public void ShowInactive(bool pinned)
    {
        var before = GetForegroundWindow();
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        var firstShow = !_placed;
        RectInt? desired = null;
        try
        {
            var wasIconic = IsIconic(_hwnd);
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            desired = wasIconic ? null : ComputePlacement();
            if (desired is { } d) AutoMove(d);

            ShowActivated = false;
            Show();
            if (!firstShow) MemoFault.ThrowIfShowOnce(); // Debug の試験用（show-once）。Show() の後に例外

            // 隠したときに最小化・最大化のままだった窓が、その状態で出た場合は通常の大きさへ（非アクティブのまま）。工程 D の GUI 試験（T-02 (7)(8)）で確認する。
            if (IsIconic(_hwnd) || IsZoomed(_hwnd)) ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            _placed = true;
            // 拡大率の違う画面へ置いた場合、WPF の DPI の処理で大きさが変わることがある。実際の矩形を読んで違うときだけ合わせる（D21）。
            if (desired is { } want) FixRectIfMoved(want);
            else EnsureVisibleNow();
        }
        finally
        {
            // 拡大率の違う画面への初回の表示などで WPF がアクティブにした場合は、記録した前面へ戻す（PenController.StartSurface と同じ考え方）。
            // 途中で失敗したときも、呼び出し側が隠す前に戻す（1.13.0 のコードレビュー R2）。
            var result = ReturnForeground(before);
            TestTrace.Write("memo-show", result);
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_discarded || !IsVisible) return;
            if (desired is { } again) FixRectIfMoved(again);
        });

        ApplyPin(pinned);
        RememberNormalRect();
        ScheduleMarks();
    }

    /// <summary>
    /// 表示・復元・配置の間にメモが前面になっていたら、記録しておいた窓へ戻す。前面が第三の窓へ移っていれば何もしない。
    /// 戻す呼び出しを TestTrace.Write の引数に置かないこと（Release では引数の評価ごと消える。1.13.0 のコードレビュー R2）。
    /// </summary>
    private string ReturnForeground(IntPtr before)
    {
        if (before == IntPtr.Zero || before == _hwnd || GetForegroundWindow() != _hwnd || !IsWindowVisible(before)) return "none";
        return SetForegroundWindow(before) ? "returned" : "refused";
    }

    /// <summary>
    /// 表示中の窓を、前面を変えずに手前へ出す（V1.13.0 のショートカット。docs/design-1.13.0.md M4）。最小化・最大化なら通常の大きさへ戻す。
    /// 最大化してから最小化した窓は、1 回目で最大化に戻ることがあるので 2 回まで試す。戻らなければ例外（呼び出し側で隠して OFF にする）。
    /// </summary>
    public void BringUpInactive()
    {
        if (IsIconic(_hwnd) || IsZoomed(_hwnd))
        {
            var before = GetForegroundWindow();
            try
            {
                for (var i = 0; i < 2 && (IsIconic(_hwnd) || IsZoomed(_hwnd)); i++) ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                MemoFault.ThrowIfRestoreOnce(); // Debug の試験用（restore-once）
                if (IsIconic(_hwnd) || IsZoomed(_hwnd) || WindowState != WindowState.Normal)
                    throw new InvalidOperationException("The window did not return to the normal size.");
                EnsureVisibleNow();
            }
            finally
            {
                var result = ReturnForeground(before); // 復元に失敗したときも、隠す前に戻す
                TestTrace.Write("memo-restore", result);
            }
        }
        ApplyPin(true); // 同じ値でも重なり順を直す
    }

    /// <summary>隠す（［OFF］・［×］・Alt+F4。M3）。本文・選択・Undo は保つ。</summary>
    public void HideMemo()
    {
        RememberNormalRect();
        Hide();
        TestTrace.Write("memo-hide");
    }

    /// <summary>ピンの ON／OFF（M6）。前面・フォーカスは変えない。ON なら Memo の上に置く窓の下へ入れる。</summary>
    public void ApplyPin(bool pinned)
    {
        if (Topmost != pinned)
        {
            // WPF の Topmost は SetWindowPos(HWND_TOPMOST／HWND_NOTOPMOST, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE) と同じ。
            Topmost = pinned;
            TestTrace.Write("memo-pin", pinned ? "on" : "off");
        }
        if (pinned && IsVisible) PlaceBelowOwnTopmost();
    }

    /// <summary>
    /// ピン ON のメモを、Memo の上に置く窓（M6 の 2）のうち見えていて最前面で Z 順が一番下のものの直下へ入れる（M19 D17）。
    /// 最前面の窓を上から GetWindow(GW_HWNDNEXT) でたどり、メモがそれらのどれかより上にあるときだけ動かす。
    /// 失敗しても再試行しない（試験の記録だけ）。
    /// </summary>
    private void PlaceBelowOwnTopmost()
    {
        if (_hwnd == IntPtr.Zero || !Topmost) return;
        var lowest = IntPtr.Zero;
        var memoSeen = false;
        var memoAbove = false;
        var guard = 0;
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && guard < 10000; h = Interop.NativeMethods.GetWindow(h, GW_HWNDNEXT), guard++)
        {
            if ((GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) == 0) break; // 最前面の帯の終わり
            if (h == _hwnd)
            {
                memoSeen = true;
                continue;
            }
            if (!IsWindowVisible(h) || !_host.IsAboveMemoWindow(h)) continue;
            lowest = h;
            if (memoSeen) memoAbove = true;
        }
        if (lowest == IntPtr.Zero || !memoAbove)
        {
            TestTrace.Write("memo-zorder", "none");
            return;
        }
        var ok = SetWindowPos(_hwnd, lowest, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        TestTrace.Write("memo-zorder", ok ? "ok" : "failed");
    }

    /// <summary>モニターの構成が変わった（M12）。表示中で通常の大きさなら見える位置へ戻す。</summary>
    public void OnDisplaysChanged()
    {
        if (_discarded || !IsVisible || WindowState != WindowState.Normal) return;
        EnsureVisibleNow();
    }

    /// <summary>確定した終了（M10）・作成に失敗した窓の破棄（M3）。［×］の扱い（隠す）を通さずに閉じる。</summary>
    public void CloseForGood()
    {
        _discarded = true;
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_allowClose || _host.IsExiting) return;
        // ［×］・Alt+F4 は［OFF］と同じ（隠すだけ。M3）。
        e.Cancel = true;
        _host.State.SetMemo(false);
    }

    // ---- 配置（M12、M19 D21） ----

    /// <summary>表示の前に置く矩形（物理ピクセル）。初回は初期の位置、2 回目以降は覚えている矩形を見える位置へ戻したもの。</summary>
    private RectInt? ComputePlacement()
    {
        if (_host.MonitorsForMemo is not { } monitors) return null;
        var target = _host.MemoTargetMonitor();
        if (target is null) return null;
        if (!_placed && _savedWindow is { } saved)
        {
            // 保存した矩形を操作パネルと同じ判定にかける（M20 の 3）。見えなければ既定の右上（大きさは保存値を作業領域に収める）。
            _savedWindow = null;
            var areas = monitors.Monitors.Select(m => m.Area).ToList();
            // 保存時の拡大率は保存値を使い、無ければ各画面の拡大率で戻した中心がその画面の中にあるものから推定する（R2）。
            var savedScale = WindowPlacement.MemoRestoreScale(saved.Scale, saved.Left, saved.Top, saved.Width, saved.Height,
                monitors.Monitors.Select(m => (m.Bounds, m.DpiScale)).ToList(), target.DpiScale);
            var rect = WindowPlacement.MemoFromSaved(saved.Left, saved.Top, saved.Width, saved.Height, savedScale,
                areas, target.WorkArea, target.DpiScale, out var visible);
            TestTrace.Write("memo-placement", !visible ? "initial" : rect.Left == saved.Left && rect.Top == saved.Top ? "saved" : "fixed");
            return rect;
        }
        if (!_placed || _lastNormalRect.IsEmpty)
        {
            TestTrace.Write("memo-placement", "initial");
            return WindowPlacement.MemoInitial(target.WorkArea, target.DpiScale);
        }
        return Fit(_lastNormalRect, monitors, target);
    }

    /// <summary>今の矩形を見える位置へ戻す。見えていなければ対象の画面の初期の位置（大きさは保つ）。</summary>
    private RectInt Fit(RectInt current, MonitorService monitors, MonitorInfo target)
    {
        var areas = monitors.Monitors.Select(m => m.Area).ToList();
        var scale = monitors.FromPoint(new PointInt(current.Left + current.Width / 2, current.Top + current.Height / 2)).DpiScale;
        var fallback = WindowPlacement.MemoInitial(target.WorkArea, target.DpiScale, new SizeInt(current.Width, current.Height));
        var result = WindowPlacement.EnsureVisibleOr(current, areas, fallback, WindowPlacement.MemoMinSize(scale));
        if (!WindowPlacement.IsSufficientlyVisible(current, areas)) TestTrace.Write("memo-placement", "initial");
        else if (result != current) TestTrace.Write("memo-placement", "fixed");
        return result;
    }

    /// <summary>表示中の窓の実際の矩形を見える位置へ戻す（構成の変更・最小化／最大化からの復元の後）。</summary>
    private void EnsureVisibleNow()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible || WindowState != WindowState.Normal || !GetWindowRect(_hwnd, out var r)) return;
        if (_host.MonitorsForMemo is not { } monitors || _host.MemoTargetMonitor() is not { } target) return;
        var current = RectInt.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        var fixedRect = Fit(current, monitors, target);
        if (fixedRect != current) AutoMove(fixedRect);
        RememberNormalRect();
    }

    private void FixRectIfMoved(RectInt wanted)
    {
        if (_hwnd == IntPtr.Zero || WindowState != WindowState.Normal || !GetWindowRect(_hwnd, out var r)) return;
        if (RectInt.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) == wanted) return;
        AutoMove(wanted);
        RememberNormalRect();
    }

    /// <summary>
    /// アプリの配置で窓を動かす（表示・構成の変更・表示の後の補正。M12、工程 F の R3）。拡大率の違う画面へ移ると、WPF の DPI の処理
    /// （HwndTarget.OnDpiChanged）が推奨の矩形へ SWP_NOACTIVATE なしの SetWindowPos を同期的に行い、メモがアクティブになる
    /// （工程 F の実測。WM_WINDOWPOSCHANGING で SWP_NOACTIVATE を足しても防げない）。そのため、呼び出しの後に前面がメモに移っていたら、
    /// 直前の前面（メモ以外の見えている窓）へ戻す（M5 の表示の手順と同じ考え方）。結果は試験の記録 memo-autoplace。
    /// 利用者のドラッグ・クリック・タスクバー・Alt+Tab による前面化はここを通らない。
    /// </summary>
    private void AutoMove(RectInt rect)
    {
        var before = GetForegroundWindow();
        SetWindowPos(_hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        var result = ReturnForeground(before);
        if (result != "none") TestTrace.Write("memo-autoplace", result);
    }

    private void RememberNormalRect()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible || WindowState != WindowState.Normal || IsIconic(_hwnd) || IsZoomed(_hwnd)) return;
        if (GetWindowRect(_hwnd, out var r)) _lastNormalRect = RectInt.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private void OnStateChangedMemo(object? sender, EventArgs e)
    {
        // 最小化・最大化から通常に戻った直後に、見える位置か確かめる（最小化中に構成が変わった後のタスクバーからの復元を含む。M12）。
        if (WindowState == WindowState.Normal)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (!_discarded) EnsureVisibleNow();
            });
    }

    // ---- フォーカス（M5、M19 D16） ----

    private void OnDeactivatedMemo(object? sender, EventArgs e)
    {
        _bodyClickPending = false;
        // 非アクティブになる前に、本文のフォーカスを FocusSink へ移す。WPF は WM_KILLFOCUS でフォーカスの要素を記録し、
        // 次のアクティブ化（WM_SETFOCUS）でそこへ戻すため、タスクバー・Alt+Tab・タイトルバーで戻しても本文には入力されない（J2）。
        // 本文のキャレット・選択は TextBox が保つ。Win32 のフォーカスがまだこの窓にある時だけ移す（取りに行かない）。
        if (!Body.IsKeyboardFocusWithin) return;
        if (GetFocus() == _hwnd) Keyboard.Focus(FocusSink);
        else FocusManager.SetFocusedElement(this, FocusSink);
    }

    private void OnActivatedMemo(object? sender, EventArgs e)
    {
        // 代替の方式（D16 の (2)）: 本文のクリックで始まったアクティブ化でなければ FocusSink へ移す。
        // (1) が成立していれば、ここでは何もしない。どちらで成立したかは記録 memo-activate と工程 D の GUI 試験（T-04）で確かめる。
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_discarded || !IsActive) return;
            var focused = Keyboard.FocusedElement;
            if ((Body.IsKeyboardFocusWithin && !_bodyClickPending) || ReferenceEquals(focused, this) || focused is null)
                Keyboard.Focus(FocusSink);
            _bodyClickPending = false;
            TestTrace.Write("memo-activate", Body.IsKeyboardFocusWithin ? "body" : "sink");
        });
        // ピン ON のメモがアクティブになったら、OS のアクティブ化の処理が終わった後に 1 回、Memo の上に置く窓の下へ戻す（M6）。
        if (Topmost)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (!_discarded && IsVisible && Topmost) PlaceBelowOwnTopmost();
            });
    }

    // ---- 文字サイズ（M4） ----

    private void OnFontUpClick(object sender, RoutedEventArgs e) => StepFont(1);
    private void OnFontDownClick(object sender, RoutedEventArgs e) => StepFont(-1);
    /// <summary>［↺］で既定値（22）に戻す（M21）。保存は［＋］［−］と同じ。</summary>
    private void OnFontResetClick(object sender, RoutedEventArgs e)
    {
        if (MemoText.IsDefaultFontSize(Body.FontSize)) return;
        SetFont(MemoText.DefaultFontSize);
    }

    private void StepFont(int direction)
    {
        if (MemoText.StepFontSize(Body.FontSize, direction) is not { } size) return;
        SetFont(size);
    }

    private void SetFont(double size)
    {
        // 本文の文字サイズだけを変える（窓の大きさは変えない）。［文字サイズを記憶する］が ON なら AppHost が保存する（M20 の 4）。
        Body.FontSize = size;
        TestTrace.Write("memo-font", size.ToString(CultureInfo.InvariantCulture));
        UpdateFontButtons();
        ScheduleMarks();
        _host.OnMemoFontChanged(size);
    }

    private void UpdateFontButtons()
    {
        var current = Body.FontSize.ToString(CultureInfo.CurrentCulture);
        FontUpButton.IsEnabled = MemoText.StepFontSize(Body.FontSize, 1) is not null;
        FontDownButton.IsEnabled = MemoText.StepFontSize(Body.FontSize, -1) is not null;
        FontResetButton.IsEnabled = !MemoText.IsDefaultFontSize(Body.FontSize);
        var up = string.Format(CultureInfo.CurrentCulture, Strings.MemoFontUpFormat, current);
        var down = string.Format(CultureInfo.CurrentCulture, Strings.MemoFontDownFormat, current);
        FontUpButton.ToolTip = up;
        FontDownButton.ToolTip = down;
        AutomationProperties.SetName(FontUpButton, up);
        AutomationProperties.SetName(FontDownButton, down);
        var reset = string.Format(CultureInfo.CurrentCulture, Strings.MemoFontResetFormat, current);
        FontResetButton.ToolTip = reset;
        AutomationProperties.SetName(FontResetButton, reset);
    }

    // ---- 設定（M8・M9） ----

    /// <summary>確定した設定を反映する（印の描き直しだけ。本文・選択・Undo・スクロールは変えない）。</summary>
    public void ApplySettings(MemoSettings settings)
    {
        _marks.ShowWhitespace = settings.ShowWhitespace;
        _marks.ShowWrapMarks = settings.ShowWrapMarks;
        ScheduleMarks();
    }

    // ---- 印の描き直し（M8、M19 D18） ----

    private void OnBodyTextChanged(object sender, TextChangedEventArgs e)
    {
        _editStamp = Stopwatch.GetTimestamp();
        ScheduleMarks();
    }

    private static int CompositionLength(TextCompositionEventArgs e) => e.TextComposition?.CompositionText?.Length ?? 0;

    /// <summary>組成のイベントを旗に反映し、試験の記録に「イベント 組成の文字の長さ 旗」を残す（文字そのものは書かない）。</summary>
    private void OnComposition(string what, int length, Action apply)
    {
        apply();
        TestTrace.Write("memo-compose", $"{what} {length.ToString(CultureInfo.InvariantCulture)} {(_composing ? "on" : "off")}");
    }

    /// <summary>
    /// 描き直しを Render の優先度で 1 回にまとめて予約する。レイアウトが成立していない回は、次の LayoutUpdated で 1 回だけ描き直す。
    /// </summary>
    private void ScheduleMarks()
    {
        _retryArmed = true;
        if (_redrawPending || _discarded) return;
        _redrawPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _redrawPending = false;
            if (!_discarded) _marks.InvalidateVisual();
        });
    }

    private void OnMarksLayoutNotReady()
    {
        if (!_retryArmed) return;
        _retryArmed = false; // 1 回だけ
        Body.LayoutUpdated += RetryMarksOnce;
    }

    private void RetryMarksOnce(object? sender, EventArgs e)
    {
        Body.LayoutUpdated -= RetryMarksOnce;
        if (!_discarded) Dispatcher.BeginInvoke(DispatcherPriority.Render, () => _marks.InvalidateVisual());
    }

    private void OnMarksDrawn()
    {
        if (_editStamp == 0) return;
        var ms = (Stopwatch.GetTimestamp() - _editStamp) * 1000 / Stopwatch.Frequency;
        _editStamp = 0;
        TestTrace.Write("memo-marks", ms.ToString(CultureInfo.InvariantCulture));
    }

    // ---- コピー・貼り付け・メニュー（M7） ----

    private void OnPreviewCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut)
        {
            e.CanExecute = !_composing && Body.SelectionLength > 0;
            e.Handled = true;
        }
        else if (e.Command == ApplicationCommands.Paste)
        {
            // クリップボードは照会しない（実行時に読む）。
            e.CanExecute = !_composing;
            e.Handled = true;
        }
    }

    private void OnPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Copy)
        {
            e.Handled = true;
            if (!_composing) CopySelection();
        }
        else if (e.Command == ApplicationCommands.Cut)
        {
            e.Handled = true;
            if (!_composing) CutSelection();
        }
        else if (e.Command == ApplicationCommands.Paste)
        {
            e.Handled = true;
            if (!_composing) PasteFromClipboard();
        }
    }

    private MenuItem? _menuCopy, _menuPaste, _menuSelectAll, _menuCopyAll, _menuClearAll;

    private ContextMenu BuildMenu()
    {
        MenuItem Item(string header, RoutedEventHandler click)
        {
            var item = new MenuItem { Header = header };
            item.Click += click;
            return item;
        }
        _menuCopy = Item(Strings.MemoMenuCopy, (_, _) => { if (!_composing) CopySelection(); });
        _menuPaste = Item(Strings.MemoMenuPaste, (_, _) => { if (!_composing) PasteFromClipboard(); });
        _menuSelectAll = Item(Strings.MemoMenuSelectAll, (_, _) => { if (!_composing) Body.SelectAll(); });
        _menuCopyAll = Item(Strings.MemoMenuCopyAll, (_, _) => { if (!_composing) CopyAll(); });
        _menuClearAll = Item(Strings.MemoMenuClearAll, (_, _) => { if (!_composing) ClearAll(); });
        // 切り取り・元に戻すはメニューに入れない（Ctrl+X・Ctrl+Z・Ctrl+Y は使える）。
        return new ContextMenu
        {
            Items = { _menuCopy, _menuPaste, new Separator(), _menuSelectAll, _menuCopyAll, new Separator(), _menuClearAll },
        };
    }

    /// <summary>メニューを開くときに各項目の有効を決める。組成中は全項目を押せない（J17）。</summary>
    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var hasText = Body.Text.Length > 0;
        var idle = !_composing;
        _menuCopy!.IsEnabled = idle && Body.SelectionLength > 0;
        _menuPaste!.IsEnabled = idle && MemoClipboard.MayHaveText();
        _menuSelectAll!.IsEnabled = idle && hasText;
        _menuCopyAll!.IsEnabled = idle && hasText;
        _menuClearAll!.IsEnabled = idle && hasText;
    }

    private void CopySelection()
    {
        if (Body.SelectionLength == 0) return;
        WriteClipboard(Body.SelectedText, "copy");
    }

    private void CopyAll()
    {
        var text = Body.Text;
        if (text.Length == 0) return;
        WriteClipboard(text, "copy-all");
    }

    /// <summary>書き込みが成功した時だけ、選択の削除を 1 回の編集として行う。失敗なら何も消さない。</summary>
    private void CutSelection()
    {
        if (Body.SelectionLength == 0) return;
        if (!WriteClipboard(Body.SelectedText, "cut")) return;
        Body.BeginChange();
        try
        {
            Body.SelectedText = "";
        }
        finally
        {
            Body.EndChange();
        }
    }

    /// <summary>書き込む。失敗したら知らせ、本文・選択・キャレット・Undo の履歴は変えない（同じ操作で再試行できる）。</summary>
    private bool WriteClipboard(string text, string operation)
    {
        if (MemoClipboard.TryWrite(text, out var error))
        {
            TestTrace.Write("memo-copy", "ok " + text.Length.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        ErrorLog.Write($"Memo: {operation} to the clipboard failed. {MemoClipboard.Describe(error)}");
        TestTrace.Write("memo-copy", "failed " + text.Length.ToString(CultureInfo.InvariantCulture));
        ShowMessage(Strings.MemoCopyFailed, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>
    /// 貼り付け（M7）。文字なしは何もしない、失敗は知らせる、上限を超えるなら全体を貼り付けない（途中で切らない）。
    /// 挿入は 1 回の Undo の単位（BeginChange〜EndChange）。改行・タブ・全角空白・NBSP は変えない。
    /// </summary>
    private void PasteFromClipboard()
    {
        switch (MemoClipboard.TryRead(out var text, out var error))
        {
            case MemoClipboardRead.Empty:
                TestTrace.Write("memo-paste", "empty 0");
                return;
            case MemoClipboardRead.Failed:
                ErrorLog.Write($"Memo: paste from the clipboard failed. {MemoClipboard.Describe(error)}");
                TestTrace.Write("memo-paste", "failed 0");
                ShowMessage(Strings.MemoPasteFailed, MessageBoxImage.Warning);
                return;
        }
        var length = text.Length.ToString(CultureInfo.InvariantCulture);
        if (!MemoText.CanPaste(Body.Text.Length, Body.SelectionLength, text.Length))
        {
            TestTrace.Write("memo-paste", "rejected " + length);
            ShowMessage(string.Format(CultureInfo.CurrentCulture, Strings.MemoPasteTooLongFormat, MemoText.MaxLength), MessageBoxImage.Information);
            return;
        }
        Body.BeginChange();
        try
        {
            var start = Body.SelectionStart;
            Body.SelectedText = text;
            Body.Select(start + text.Length, 0); // キャレットを挿入した文字の後ろへ
        }
        finally
        {
            Body.EndChange();
        }
        TestTrace.Write("memo-paste", "ok " + length);
    }

    /// <summary>
    /// ［すべて削除］（M7・J10）。確認しない。Text = "" は使わず、全選択の削除を 1 回の編集にして、直後の Undo 1 回で戻せるようにする。
    /// Undo の単位は工程 D の GUI 試験（T-08）で確認する。
    /// </summary>
    private void ClearAll()
    {
        var length = Body.Text.Length;
        if (length == 0) return;
        TestTrace.Write("memo-clear", length.ToString(CultureInfo.InvariantCulture));
        Body.BeginChange();
        try
        {
            Body.SelectAll();
            Body.SelectedText = "";
        }
        finally
        {
            Body.EndChange();
        }
    }

    private static void RejectDrop(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }
}
