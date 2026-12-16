using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PresenterTools.Core.Licensing;
using PresenterTools.Core.Localization;
using PresenterTools.Core.Models;
using PresenterTools.Core.Settings;
using PresenterTools.Core.State;
using PresenterTools.UI.Controls;

namespace PresenterTools.UI;

/// <summary>
/// 詳細設定画面（SPEC §10.2）。設定の複製を編集し、［適用］／［OK］で検証してから反映する。
/// 見た目（Cursor Highlight・Click Effect・Laser）は編集した時点でプレビューし、確定せずに閉じたら確定済みの見た目に戻す。
/// </summary>
public partial class SettingsWindow : Window
{
    private static readonly Brush PendingBrush = Frozen(0x8A, 0x4B, 0x00);
    private static readonly Brush ErrorBrush = Frozen(0xC6, 0x28, 0x28);
    private static readonly Brush QuietBrush = Frozen(0x55, 0x55, 0x55);

    private readonly AppHost _host;
    private readonly SettingsDraft _draft;
    private int _suspended;
    private bool _previewPending;
    private bool _closed;
    /// <summary>この画面で一度でも［適用］／［OK］で反映したか（［キャンセル］で戻らない変更があることを示す。V1.5.0）。</summary>
    private bool _appliedOnce;
    /// <summary>再起動の確認に「いいえ」と答えた表示言語（同じ選択で何度も聞かない）。</summary>
    private string? _declinedLanguage;

    public SettingsWindow(AppHost host)
    {
        _host = host;
        _draft = new SettingsDraft(host.Settings, host.State.MagnifierEnabled, host.State.KeyDisplayMode);
        // 重複は他の欄にも関係するので、1 つの欄が変わったらすべての欄の状態を見直す。
        foreach (var entry in _draft.Hotkeys.All) entry.StatusSource = _ => RefreshStatuses();
        InitializeComponent();
        foreach (var zoom in SettingsNormalizer.ZoomPercents)
            MagZoomBox.Items.Add(new ComboBoxItem { Content = $"{zoom}%", Tag = zoom });
        DataContext = _draft;
        VersionText.Text = string.Format(Strings.AboutVersionFormat, AppVersion);
        ManualLink.ToolTip = AppLinks.Manual(System.Globalization.CultureInfo.CurrentUICulture);
        SourceLink.ToolTip = AppLinks.Repository;
        RefreshStatuses();
        LaserPreview.ApplySettings(_draft.Settings.Laser);
        KeyPreview.ApplySettings(_draft.Settings.KeyDisplay);
        PenPreview.ApplySettings(_draft.Settings.Pen);
        RebuildPenTargets();
        RebuildMagnifierSize();
        UpdateDependentControls(_draft.Settings);
        UpdatePending();
        _host.Hotkeys.RegistrationsChanged += OnRegistrationsChanged;
        _host.State.Changed += OnStateChanged;

        // 入力欄の変更（スライダー・コンボボックス・チェック・色欄）と初期化による差し替えをまとめてプレビューへ回す。
        AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, _) => SchedulePreview()));
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => SchedulePreview()));
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => SchedulePreview()));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => SchedulePreview()));
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => SchedulePreview()));
        _draft.PropertyChanged += OnDraftChanged;

        Closed += (_, _) =>
        {
            _closed = true;
            _draft.PropertyChanged -= OnDraftChanged;
            // ［キャンセル］・×・Esc で閉じた場合もプレビューを確定済みの見た目に戻す（確定後なら同じ見た目のまま）。
            _host.RestoreAppearance();
            _host.PreviewMagnifier(null); // 拡大窓のプレビューも終える（V1.9.0。M5）
            _host.Hotkeys.RegistrationsChanged -= OnRegistrationsChanged;
            _host.State.Changed -= OnStateChanged;
            // 入力中のまま閉じた場合も一時解除を戻す。
            while (_suspended > 0)
            {
                _suspended--;
                _host.Hotkeys.Resume();
            }
        };
    }

    /// <summary>設定画面に表示するアプリのバージョン（csproj の Version）。</summary>
    private static string AppVersion =>
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? Strings.SetVersionUnknown;

    /// <summary>指定のタブを開く（V1.5.0。操作パネルの Laser の案内・設定エラーの場所の表示に使う）。</summary>
    public void SelectSection(SettingsSection section) => Tabs.SelectedItem = TabOf(section);

    private TabItem TabOf(SettingsSection section) => section switch
    {
        SettingsSection.CursorHighlight => CursorTab,
        SettingsSection.ClickEffect => ClickTab,
        SettingsSection.Laser => LaserTab,
        SettingsSection.Magnifier => MagnifierTab,
        SettingsSection.KeyDisplay => KeyDisplayTab,
        SettingsSection.Pen => PenTab,
        SettingsSection.Memo => MemoTab,
        _ => GeneralTab,
    };

    private void OnRegistrationsChanged(object? sender, EventArgs e) => RefreshStatuses();

    private void OnDraftChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 開いたときの値・既定値・読み込み・適用で設定が差し替わったら、書き込み先の選択も読み直す。
        if (e.PropertyName == nameof(SettingsDraft.Settings))
        {
            RebuildPenTargets();
            RebuildMagnifierSize();
        }
        SchedulePreview();
    }

    // ---- Magnifier の縦横比・大きさ・プレビュー（V1.9.0。docs/archive/design-1.9.0.md M3・M5） ----

    /// <summary>縦横比の一覧の 1 項目。「その他」は開いた（差し替わった）ときの寸法を持ち、選び直すとその寸法に戻す。</summary>
    private sealed record MagRatioItem(string Label, double Value, MagnifierSize? Other)
    {
        public override string ToString() => Label;
    }

    private bool _magUpdating;
    private IReadOnlyList<MagnifierSize> _magSteps = [];

    private static int RoundDip(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    private static string RatioLabel(MagnifierRatio r) =>
        r == MagnifierSteps.Wide16x10 ? Strings.SetMagRatioDefault
        : r == MagnifierSteps.Wide2x1 ? Strings.SetMagRatioWide
        : r.Key;

    /// <summary>設定が差し替わったとき（開く・既定値・開いたときの値・読み込み・適用）に、縦横比・スライダーを幅・高さから作り直す。</summary>
    private void RebuildMagnifierSize()
    {
        var m = _draft.Settings.Magnifier;
        var items = MagnifierSteps.Ratios.Select(r => new MagRatioItem(RatioLabel(r), r.Value, null)).ToList();
        var match = MagnifierSteps.MatchRatio(m.Width, m.Height);
        MagRatioItem selected;
        if (match is null)
        {
            selected = new(string.Format(Strings.SetMagRatioOtherFormat, RoundDip(m.Width), RoundDip(m.Height)),
                m.Width / m.Height, new MagnifierSize(m.Width, m.Height));
            items.Add(selected);
        }
        else selected = items.First(i => i.Value == match.Value);

        _magUpdating = true;
        try
        {
            MagRatioBox.ItemsSource = items;
            MagRatioBox.SelectedItem = selected;
            SyncMagSizeSlider(selected.Value);
        }
        finally
        {
            _magUpdating = false;
        }
        UpdateMagSizeText();
    }

    /// <summary>スライダーをその比の段に合わせ、今の幅に最も近い段を指す（値は変えない）。段が無ければ操作できなくする（D2）。</summary>
    private void SyncMagSizeSlider(double ratio)
    {
        _magSteps = MagnifierSteps.StepsFor(ratio);
        MagSize.Maximum = Math.Max(0, _magSteps.Count - 1);
        MagSize.Value = Math.Max(0, MagnifierSteps.NearestIndex(_magSteps, _draft.Settings.Magnifier.Width));
        MagSize.IsEnabled = _magSteps.Count > 0;
    }

    private void UpdateMagSizeText()
    {
        var m = _draft.Settings.Magnifier;
        MagSizeText.Text = string.Format(Strings.SetMagSizeFormat, RoundDip(m.Width), RoundDip(m.Height));
    }

    private void OnMagRatioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_magUpdating || MagRatioBox.SelectedItem is not MagRatioItem item) return;
        var m = _draft.Settings.Magnifier;
        _magUpdating = true;
        try
        {
            if (item.Other is { } other)
            {
                m.Width = other.Width;
                m.Height = other.Height;
                SyncMagSizeSlider(item.Value);
            }
            else
            {
                SyncMagSizeSlider(item.Value);
                if (_magSteps.Count > 0)
                {
                    var step = _magSteps[(int)MagSize.Value];
                    m.Width = step.Width;
                    m.Height = step.Height;
                }
            }
        }
        finally
        {
            _magUpdating = false;
        }
        UpdateMagSizeText();
        SchedulePreview();
    }

    private void OnMagSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_magUpdating || _magSteps.Count == 0) return;
        var index = Math.Clamp(RoundDip(MagSize.Value), 0, _magSteps.Count - 1);
        var m = _draft.Settings.Magnifier;
        m.Width = _magSteps[index].Width;
        m.Height = _magSteps[index].Height;
        UpdateMagSizeText();
    }

    private void OnMagPreviewChanged(object sender, RoutedEventArgs e)
    {
        if (MagPreviewToggle.IsChecked == true) UpdateMagnifierPreview();
        else _host.PreviewMagnifier(null);
    }

    /// <summary>プレビュー中なら編集中の倍率・大きさを拡大窓へ渡す。Magnifier 以外のタブへ移ったら終える（M5、設計レビュー D6）。</summary>
    private void UpdateMagnifierPreview()
    {
        if (_closed || MagPreviewToggle.IsChecked != true) return;
        if (Tabs.SelectedItem != MagnifierTab)
        {
            MagPreviewToggle.IsChecked = false; // Unchecked で PreviewMagnifier(null)
            return;
        }
        var m = _draft.Settings.Magnifier;
        _host.PreviewMagnifier(new MagnifierSettings
        {
            ZoomPercent = m.ZoomPercent,
            Width = m.Width,
            Height = m.Height,
            MouseButton = m.MouseButton,
        });
    }

    // ---- 画面ペンの書き込み先（V1.7.0。docs/archive/design-1.7.0.md D9） ----

    /// <summary>書き込み先の一覧の 1 項目。選ぶと 4 項目を組で設定する（選び直しは false）。</summary>
    private sealed record PenTargetItem(string Label, string DevicePath, string DeviceName, string TargetLabel, bool Reselect)
    {
        // 読み上げ・UI Automation の名前に表示名だけを出す（デバイスパスを出さない）。
        public override string ToString() => Label;
    }

    private bool _penTargetUpdating;

    /// <summary>モニター構成が変わった（AppHost から。一覧を作り直す）。</summary>
    public void OnDisplaysChanged()
    {
        if (!_closed) RebuildPenTargets();
    }

    private void RebuildPenTargets()
    {
        var pen = _draft.Settings.Pen;
        var items = new List<PenTargetItem> { new(Strings.PenTargetNone, "", "", "", false) };
        foreach (var d in _host.QueryDisplays().Displays.Where(d => d.Identity != Core.ScreenPen.DisplayIdentity.Failed))
            items.Add(new(Core.ScreenPen.PenDisplayLabel.Format(d), d.DeviceKey, d.DeviceName, Core.ScreenPen.PenDisplayLabel.SavedLabel(d), false));

        PenTargetItem selected;
        if (!pen.HasTarget) selected = items[0];
        else
        {
            var match = pen.TargetReselect ? null : items.Skip(1).FirstOrDefault(i =>
                pen.TargetDevicePath.Length > 0
                    ? string.Equals(i.DevicePath, pen.TargetDevicePath, StringComparison.Ordinal)
                    : i.DevicePath.Length == 0 && string.Equals(i.DeviceName, pen.TargetDeviceName, StringComparison.OrdinalIgnoreCase));
            if (match is not null) selected = match;
            else
            {
                // 保存した画面が未接続・選び直しが必要なら、その状態を選択中の項目として出す（値は保つ）。
                var name = Core.ScreenPen.PenDisplayLabel.Saved(pen);
                selected = new(string.Format(pen.TargetReselect ? Strings.PenTargetReselectFormat : Strings.PenTargetNotConnectedFormat, name),
                    pen.TargetDevicePath, pen.TargetDeviceName, pen.TargetLabel, pen.TargetReselect);
                items.Insert(1, selected);
            }
        }
        _penTargetUpdating = true;
        try
        {
            PenTargetBox.ItemsSource = items;
            PenTargetBox.SelectedItem = selected;
        }
        finally
        {
            _penTargetUpdating = false;
        }
        UpdatePenTargetToolTip();
    }

    /// <summary>選択欄では長い名前が省略記号で切れるため、ツールチップの先頭に選択中の項目の全文を出す（D9）。</summary>
    private void UpdatePenTargetToolTip() =>
        PenTargetBox.ToolTip = PenTargetBox.SelectedItem is PenTargetItem item
            ? item.Label + Environment.NewLine + Strings.SetPenTargetToolTip
            : Strings.SetPenTargetToolTip;

    private void OnPenTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_penTargetUpdating || PenTargetBox.SelectedItem is not PenTargetItem item) return;
        UpdatePenTargetToolTip();
        var pen = _draft.Settings.Pen;
        pen.TargetDevicePath = item.DevicePath;
        pen.TargetDeviceName = item.DeviceName;
        pen.TargetLabel = item.TargetLabel;
        pen.TargetReselect = item.Reselect;
        SchedulePreview();
    }

    private void OnPenIdentify(object sender, RoutedEventArgs e) =>
        Overlay.IdentifyWindow.ShowAll(_host.QueryDisplays().Displays.Select(d => (d.Bounds, Core.ScreenPen.PenDisplayLabel.Number(d.DeviceName))));

    // 操作パネル・ショートカットで ON/OFF を変えたときも、未適用の変更の表示を見直す。
    private void OnStateChanged(object? sender, StateChangedEventArgs e) => SchedulePreview();

    /// <summary>
    /// 操作パネルで確定済みの設定（倍率・大きさ・ピン留め）が変わり、保存を終えた後に呼ぶ（コードレビュー R1）。
    /// 編集中の値は変えず、未適用の変更の表示と［適用］の有効・無効を見直す。
    /// </summary>
    public void OnHostSettingsChanged() => SchedulePreview();

    /// <summary>
    /// 見た目のプレビューを予約する。入力イベントの時点ではバインドの書き戻しが済んでいない場合があるため、
    /// 書き戻しの後（Background 優先度）にまとめて 1 回反映する。未適用の変更の表示・連動する欄もここで見直す。
    /// </summary>
    private void SchedulePreview()
    {
        if (_previewPending || _closed) return;
        _previewPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _previewPending = false;
            if (_closed) return;
            var pending = _draft.Build(_host.Settings, _host.State.MagnifierEnabled, _host.State.KeyDisplayMode).Settings;
            _host.PreviewAppearance(pending);
            UpdateMagnifierPreview();
            LaserPreview.ApplySettings(_draft.Settings.Laser);
            KeyPreview.ApplySettings(_draft.Settings.KeyDisplay);
            PenPreview.ApplySettings(_draft.Settings.Pen);
            UpdateDependentControls(pending);
            UpdatePending();
        });
    }

    /// <summary>
    /// 編集中の値に連動する表示を更新する（V1.5.0）。Cursor Highlight の形で使わない項目を薄くし、
    /// Laser を描く操作が無いことと、Laser・Magnifier の同じマウスボタンを示す。
    /// </summary>
    private void UpdateDependentControls(AppSettings pending)
    {
        var filled = _draft.Settings.CursorHighlight.Style == CursorHighlightStyle.FilledCircle;
        SetRowEnabled(!filled, RingOpacityLabel, RingOpacity, RingOpacityValue);
        SetRowEnabled(filled, RingFillOpacityLabel, RingFillOpacity, RingFillOpacityValue);
        SetRowEnabled(!filled, RingThicknessLabel, RingThickness, RingThicknessValue);

        LaserNoTriggerNotice.Visibility = SettingsValidator.HasLaserTrigger(pending) ? Visibility.Collapsed : Visibility.Visible;

        var sameMouse = SettingsValidator.HasSameMouseButton(pending);
        foreach (var box in new[] { LaserMouseBox, MagMouseBox })
        {
            if (sameMouse) box.BorderBrush = ErrorBrush;
            else box.ClearValue(Control.BorderBrushProperty);
        }
    }

    private static void SetRowEnabled(bool enabled, params UIElement[] elements)
    {
        foreach (var e in elements)
        {
            e.IsEnabled = enabled;
            e.Opacity = enabled ? 1 : 0.4;
        }
    }

    /// <summary>
    /// 未適用の変更の有無を画面下部に出し、［適用］の有効・無効を決める（V1.5.0。SPEC §10.2）。
    /// 変更が無くても、保存の失敗・登録できないショートカットがある間は［適用］で再試行できるようにする。
    /// </summary>
    private void UpdatePending()
    {
        var hasChanges = _draft.HasChanges(_host.Settings, _host.State.MagnifierEnabled, _host.State.KeyDisplayMode);
        var retry = _host.HasSaveError || _host.Hotkeys.Failures.Any();
        ApplyButton.IsEnabled = hasChanges || retry;
        (PendingText.Text, PendingText.Foreground) = (hasChanges, retry, _appliedOnce) switch
        {
            (true, _, false) => (Strings.PendingChanges, PendingBrush),
            (true, _, true) => (Strings.PendingChangesAfterApply, PendingBrush),
            (false, true, _) => (Strings.PendingRetry, ErrorBrush),
            (false, false, true) => (Strings.PendingNoneAfterApply, QuietBrush),
            _ => ("", QuietBrush),
        };
    }

    private void RefreshStatuses()
    {
        // 適用する前に、入力規則・重複の問題がある欄を示す（V1.5.0）。重複は後の欄に出す（HotkeyBindings.Validate と同じ）。
        var problems = HotkeyBindings.Validate(_draft.Hotkeys.ToSettings()).ToDictionary(i => i.Action, i => i.Message);
        foreach (var entry in _draft.Hotkeys.All)
            entry.UpdateStatus(_host.Hotkeys.Get(entry.Action), problems.GetValueOrDefault(entry.Action));
        // 入力欄にフォーカスがある間は全ショートカットを一時解除している（D-17）。どのタブからも見える下部に理由を出す。
        SuspendNotice.Visibility = _host.Hotkeys.IsSuspended ? Visibility.Visible : Visibility.Collapsed;
        SchedulePreview();
    }

    private void OnCaptureStarted(object? sender, EventArgs e)
    {
        _suspended++;
        _host.Hotkeys.Suspend();
    }

    private void OnCaptureEnded(object? sender, EventArgs e)
    {
        if (_suspended == 0) return;
        _suspended--;
        _host.Hotkeys.Resume();
    }

    private void OnClearHotkey(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HotkeyEntry entry }) entry.Shortcut = "";
    }

    private void OnResetSection(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<SettingsSection>(tag, out var section)) return;
        _draft.ResetSection(section);
        ShowNotice(Strings.NoticeTabReset);
    }

    private void OnRevertSection(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<SettingsSection>(tag, out var section)) return;
        _draft.RevertSection(section);
        ShowNotice(Strings.NoticeTabReverted);
    }

    private void OnResetHotkeys(object sender, RoutedEventArgs e)
    {
        _draft.ResetHotkeys();
        ShowNotice(Strings.NoticeHotkeysReset);
    }

    private void OnResetAll(object sender, RoutedEventArgs e)
    {
        _draft.ResetAll();
        ShowNotice(Strings.NoticeAllReset);
    }

    /// <summary>戻した・読み込んだ内容はまだ確定していないことを示す。</summary>
    private void ShowNotice(string what, string after = "") =>
        NoticeText.Text = string.Format(Strings.NoticeNotAppliedFormat, what) + after;

    // ---- 設定の管理（V1.5.0。SPEC §10.2・§17.2） ----

    /// <summary>確定済みの設定をファイルに書き出す。未適用の変更は含まれないことを先に伝える。</summary>
    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (_draft.HasChanges(_host.Settings, _host.State.MagnifierEnabled, _host.State.KeyDisplayMode))
        {
            var answer = MessageBox.Show(this, Strings.ExportPendingPrompt, Strings.SettingsTitle,
                MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK) return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Strings.ExportDialogTitle,
            FileName = SettingsTransfer.DefaultFileName(DateTime.Now),
            DefaultExt = ".json",
            AddExtension = true,
            Filter = Strings.TransferFileFilter,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = Path.GetFullPath(dialog.FileName);
        try
        {
            SettingsTransfer.Write(path, SettingsTransfer.Serialize(_host.Settings, AppVersion, DateTimeOffset.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Services.ErrorLog.Write($"Settings export failed: {path}", ex);
            MessageBox.Show(this, string.Format(Strings.ExportFailedFormat, path, ex.Message),
                Strings.SettingsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NoticeText.Text = string.Format(Strings.NoticeExportedFormat, path);
    }

    /// <summary>ファイルの設定を編集中の値へ読み込む（確定は［適用］／［OK］）。</summary>
    private void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Strings.ImportDialogTitle,
            DefaultExt = ".json",
            Filter = Strings.TransferFileFilter,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = Path.GetFullPath(dialog.FileName);

        SettingsImportResult result;
        try
        {
            // 別用途の大きなファイルを誤って選んだ場合に、すべてを読み込まない。
            result = new FileInfo(path).Length > SettingsTransfer.MaxFileBytes
                ? new SettingsImportResult(null, SettingsImportError.TooLarge, [])
                : SettingsTransfer.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 暗号化などで読めない場合に利用者が確かめられるよう、フルパスを示す。
            Services.ErrorLog.Write($"Settings import failed: {path}", ex);
            ShowImportError(path, ex.Message);
            return;
        }

        if (result.Settings is null)
        {
            Services.ErrorLog.Write($"Settings import rejected: {path} {result.Error} {result.Detail}");
            ShowImportError(path, result.Error switch
            {
                SettingsImportError.TooLarge => Strings.ImportErrorTooLarge,
                SettingsImportError.NotJson => Strings.ImportErrorNotJson,
                SettingsImportError.NewerFormat => string.Format(Strings.ImportErrorNewerFormat, result.SourceAppVersion ?? Strings.SetVersionUnknown),
                SettingsImportError.InvalidSettings => Strings.ImportErrorInvalid,
                _ => Strings.ImportErrorNotExportFile,
            });
            return;
        }

        // 検証を通ったファイルだけ、何を読み込むかを選ばせる（ショートカット・マウスボタンは既定で読み込まない）。
        var exportedAt = DateTimeOffset.TryParse(result.ExportedAt, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var at) ? at.ToLocalTime().ToString("g") : null;
        var options = new ImportOptionsWindow(Path.GetFileName(path), result.SourceAppVersion, exportedAt) { Owner = this };
        if (options.ShowDialog() != true) return;

        if (result.Corrections.Count > 0)
            Services.ErrorLog.Write($"Settings import corrected: {path} " + string.Join(", ", result.Corrections));
        _draft.Import(result.Settings, options.IncludeHotkeys, options.IncludeMouseButtons);
        var notice = string.Format(Strings.NoticeImportedFormat, Path.GetFileName(path));
        if (result.Corrections.Count > 0) notice += Strings.NoticeImportCorrected;
        // 読み込んだ書き込み先がこの PC の画面に一致しなければ選び直しを促す（D9）。「（まだ適用していません）。」の後に続ける。
        var penTarget = Core.ScreenPen.PenTargetResolver.Resolve(result.Settings.Pen, _host.QueryDisplays()).Status;
        var reselect = result.Settings.Pen.HasTarget && penTarget is Core.ScreenPen.PenTargetStatus.NotConnected or Core.ScreenPen.PenTargetStatus.Reselect;
        ShowNotice(notice, reselect ? Strings.NoticeImportPenReselect : "");
    }

    private void ShowImportError(string path, string reason) =>
        MessageBox.Show(this, string.Format(Strings.ImportFailedFormat, reason, path),
            Strings.SettingsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);

    // ---- About（V1.5.0 で下部から移した） ----

    /// <summary>取扱説明書（Web）を既定のブラウザーで開く。開けなければ URL を見せる（設定画面は閉じない）。</summary>
    private void OnOpenManual(object sender, RoutedEventArgs e)
    {
        var url = AppLinks.Manual(System.Globalization.CultureInfo.CurrentUICulture);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Services.ErrorLog.Write("Failed to open the user guide", ex);
            MessageBox.Show(this, string.Format(Strings.SetManualOpenFailedFormat, ex.Message, url),
                "PresenterTools", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>同梱の LICENSE（MIT License の全文）をこの画面で表示する（V1.4.0）。読めなければフルパスを示す。</summary>
    private void OnShowLicense(object sender, RoutedEventArgs e)
    {
        var text = LicenseFiles.Read(LicenseFiles.LicenseName, out var problem);
        if (text is null)
        {
            Services.ErrorLog.Write($"Failed to read the license file: {problem}");
            MessageBox.Show(this, string.Format(Strings.SetLicenseUnreadableFormat, problem),
                "PresenterTools", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        MessageBox.Show(this, text, Strings.SetLicenseLink, MessageBoxButton.OK, MessageBoxImage.None);
    }

    /// <summary>公開リポジトリ（ソースコード）を既定のブラウザーで開く（V1.4.0）。開けなければ URL を見せる。</summary>
    private void OnOpenSource(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppLinks.Repository) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Services.ErrorLog.Write("Failed to open the source code page", ex);
            MessageBox.Show(this, string.Format(Strings.SetSourceOpenFailedFormat, ex.Message, AppLinks.Repository),
                "PresenterTools", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// 同梱の THIRD-PARTY-NOTICES.md をメモ帳で開く（V1.4.0。.md は関連付けが無いことがあるため）。
    /// 開けなければフルパスを示す（暗号化などで読めない場合に利用者が確かめられるように）。
    /// </summary>
    private void OnOpenNotices(object sender, RoutedEventArgs e)
    {
        var path = LicenseFiles.PathOf(LicenseFiles.NoticesName);
        string? problem = null;
        if (!File.Exists(path)) problem = path;
        else
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(path);
                System.Diagnostics.Process.Start(psi)?.Dispose();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                problem = $"{path}{Environment.NewLine}{ex.Message}";
            }
        }
        if (problem is null) return;
        Services.ErrorLog.Write($"Failed to open the third-party notices: {problem}");
        MessageBox.Show(this, string.Format(Strings.SetNoticesOpenFailedFormat, problem),
            "PresenterTools", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var outcome = Apply();
        if (OfferRestartIfLanguageChanged(outcome)) return; // 再起動中（この画面も閉じられる）
        if (outcome == ApplyOutcome.Applied) Close();
    }

    private void OnApply(object sender, RoutedEventArgs e) => OfferRestartIfLanguageChanged(Apply());

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private enum ApplyOutcome
    {
        /// <summary>入力に問題があり反映しなかった。</summary>
        Invalid,
        /// <summary>動作には反映したが保存できなかった。</summary>
        NotSaved,
        /// <summary>保存したが、登録できなかったショートカットがある。</summary>
        HotkeyFailed,
        Applied,
    }

    /// <summary>
    /// 保存した表示言語が今の表示と違えば再起動を確認する（SPEC §34。AreaShot と同じ）。保存できていない場合は、
    /// 新しいプロセスが古い言語を読んでしまうため確認しない。「いいえ」と答えた言語は、この画面では再び聞かない。
    /// 再起動を始めた場合は true。
    /// </summary>
    private bool OfferRestartIfLanguageChanged(ApplyOutcome outcome)
    {
        if (outcome is ApplyOutcome.Invalid or ApplyOutcome.NotSaved) return false;
        if (_host.PendingLanguage() is not { } wanted || wanted.Name == _declinedLanguage) return false;
        if (_host.OfferRestart(this, wanted)) return true;
        _declinedLanguage = wanted.Name;
        return false;
    }

    /// <summary>検証して反映する。問題があればメッセージを出す（Applied 以外では画面を閉じない）。</summary>
    private ApplyOutcome Apply()
    {
        var pending = _draft.Build(_host.Settings, _host.State.MagnifierEnabled, _host.State.KeyDisplayMode);
        var settings = pending.Settings;
        var problems = SettingsValidator.Validate(settings);
        if (problems.Count > 0)
        {
            // 最初の問題がある欄のタブを開いて見せてから、すべての問題を一覧で示す（V1.5.0）。
            ShowProblem(problems[0].Section, problems[0].Field, problems[0].Action);
            MessageBox.Show(this, Strings.ValidationHeader + "\n\n" + string.Join("\n", problems.Select(p => p.Message)),
                Strings.SettingsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return ApplyOutcome.Invalid;
        }

        var result = _host.ApplySettings(settings, pending.MagnifierEnabled, pending.KeyDisplayMode);
        _draft.Accept(new SettingsEditResult(_host.Settings, _host.State.MagnifierEnabled, _host.State.KeyDisplayMode));
        _appliedOnce = true;
        var failures = result.HotkeyFailures;
        RefreshStatuses();
        NoticeText.Text = "";
        UpdatePending();
        if (!result.SaveResult.Success)
        {
            NoticeText.Text = Strings.SaveFailedNotice;
            var hotkeyNotice = failures.Count == 0 ? "" : "\n\n" + Strings.SaveFailedHotkeyNotice;
            MessageBox.Show(this, string.Format(Strings.SaveFailedMessageFormat, result.SaveResult.Error) + hotkeyNotice,
                Strings.SettingsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return ApplyOutcome.NotSaved;
        }
        if (failures.Count == 0) return ApplyOutcome.Applied;

        // 他のアプリ・Windows と競合して登録できなかった操作とキーを示し、その欄のタブを開く（V1.5.0）。
        ShowProblem(SettingsValidator.SectionOf(failures[0].Action), null, failures[0].Action);
        var lines = failures.Select(f => string.Format(Strings.HotkeyFailureLineFormat,
            HotkeyActionNames.GetDisplayName(f.Action), f.Shortcut, f.Describe()));
        MessageBox.Show(this, string.Format(Strings.HotkeyFailuresMessageFormat, string.Join("\n", lines)) + "\n\n" + Strings.HotkeyFailuresRetryHint,
            Strings.SettingsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        return ApplyOutcome.HotkeyFailed;
    }

    /// <summary>
    /// 問題がある欄のタブを開き、その欄を見える位置へ移す（V1.5.0）。ショートカットは General にもあるため、
    /// General を開いているときは General のまま見せる。欄の強調は各欄の表示（赤枠・赤字）で行う。
    /// ショートカット欄にはフォーカスを移さない（フォーカスがあると全ショートカットを一時解除するため。D-17）。
    /// </summary>
    private void ShowProblem(SettingsSection section, string? field, HotkeyAction? action)
    {
        if (!(action is not null && Tabs.SelectedItem == GeneralTab)) SelectSection(section);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_closed) return;
            FrameworkElement? target = field switch
            {
                "cursorHighlight.color" => CursorColor,
                "clickEffect.leftColor" => ClickLeftColor,
                "clickEffect.rightColor" => ClickRightColor,
                "laser.color" => LaserColor,
                "pen.color" => PenColor,
                "pen.highlighterColor" => PenHighlighterColor,
                SettingsValidator.PenThinWidthField => PenThinWidth,
                "keyDisplay.textColor" => KeyTextColor,
                "keyDisplay.backgroundColor" => KeyBackColor,
                SettingsValidator.LaserMouseField => LaserMouseBox,
                _ => null,
            };
            if (target is null && action is { } a && Tabs.SelectedItem is TabItem { Content: DependencyObject content })
                target = Descendants<ShortcutBox>(content).FirstOrDefault(b => b.DataContext is HotkeyEntry entry && entry.Action == a);
            if (target is null) return;
            target.BringIntoView();
            if (target is ColorField color) color.FocusInput();
            else if (target is ComboBox or Slider) target.Focus();
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
