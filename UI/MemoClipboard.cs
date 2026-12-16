using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using PresenterTools.Services;
#if DEBUG
using System.IO;
using System.Text.Json;
#endif

namespace PresenterTools.UI;

/// <summary>クリップボードの読み出しの結果（docs/design-1.12.0.md M7）。</summary>
public enum MemoClipboardRead
{
    /// <summary>文字を読めた。</summary>
    Text,
    /// <summary>文字が無い（画像だけ・空など）。何もしない。</summary>
    Empty,
    /// <summary>読めなかった（例外）。</summary>
    Failed,
}

/// <summary>
/// メモのコピー・貼り付けの窓口（docs/design-1.12.0.md M7、M15・M19 D24）。書き込みは Unicode テキストだけ。
/// 失敗しても本文には触れない（呼び出し側が本文・選択・Undo を変えない）。ログには操作と例外の型・HRESULT だけを書き、文字は書かない。
/// Debug ビルドでは環境変数で試験用のメモリの入れ物（OS のクリップボードに触れない）と失敗の注入に差し替える。
/// </summary>
public static class MemoClipboard
{
#if DEBUG
    private static readonly string? TestMode = Environment.GetEnvironmentVariable("PRESENTERTOOLS_TEST_CLIPBOARD");
    private static readonly string? SeedPath = Environment.GetEnvironmentVariable("PRESENTERTOOLS_TEST_CLIPBOARD_SEED");
    private static readonly string FailMode = (Environment.GetEnvironmentVariable("PRESENTERTOOLS_TEST_CLIPBOARD_FAIL") ?? "").Trim().ToLowerInvariant();
    /// <summary>試験用の入れ物（プロセスのメモリだけ。ファイルに書かない）。</summary>
    private static string _memory = "";
    /// <summary>前回の貼り付けで使った種の番号。</summary>
    private static long? _lastSeedId;
    private static bool _copyFailUsed, _pasteFailUsed;

    private static bool UseMemory => string.Equals(TestMode?.Trim(), "memory", StringComparison.OrdinalIgnoreCase);
    /// <summary>値が memory 以外: OS のクリップボードへ切り替えず、すべての操作を失敗にする（D24）。</summary>
    private static bool Invalid => !string.IsNullOrEmpty(TestMode) && !UseMemory;
#endif

    /// <summary>起動時に 1 回、試験用の差し替えが効いているかを試験の記録に書く（本文は書かない。M15・D24）。</summary>
    public static void TraceStartup()
    {
#if DEBUG
        if (UseMemory) TestTrace.Write("memo-clipboard", "memory " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        else if (Invalid) TestTrace.Write("memo-clipboard", "invalid");
#endif
    }

    /// <summary>文字を書き込む（コピー・全文コピー・切り取り）。失敗したら false と例外。</summary>
    public static bool TryWrite(string text, out Exception? error)
    {
        error = null;
#if DEBUG
        if (TakeFail("copy")) return Fail(out error, "copy");
        if (Invalid) return Fail(out error, "invalid");
        if (UseMemory)
        {
            _memory = text;
            return true;
        }
#endif
        try
        {
            // Unicode テキストだけを渡し（WPF の形式の自動変換を切る。R6）、アプリの終了後も貼り付けられるようにする（copy: true）。
            // WPF が内部で再試行する。
            Clipboard.SetDataObject(CreateTextData(text), true);
            return true;
        }
        catch (ExternalException ex) // COMException を含む
        {
            error = ex;
            return false;
        }
    }

    /// <summary>
    /// OS のクリップボードへ渡すデータ。<see cref="DataFormats.UnicodeText"/> だけを持ち、WPF の自動変換（他のテキスト形式の提供）を切る（M7、R6）。
    /// </summary>
    internal static DataObject CreateTextData(string text) => new(DataFormats.UnicodeText, text, autoConvert: false);

    /// <summary>貼り付けの実行時に毎回読む。</summary>
    public static MemoClipboardRead TryRead(out string text, out Exception? error)
    {
        text = "";
        error = null;
#if DEBUG
        if (TakeFail("paste") || Invalid)
        {
            Fail(out error, "paste");
            return MemoClipboardRead.Failed;
        }
        if (UseMemory)
        {
            if (!TryReadSeed(out var seed, out var id, out error)) return MemoClipboardRead.Failed;
            if (seed is not null && id != _lastSeedId)
            {
                _lastSeedId = id;
                text = seed;
            }
            else text = _memory;
            return text.Length == 0 ? MemoClipboardRead.Empty : MemoClipboardRead.Text;
        }
#endif
        try
        {
            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)) return MemoClipboardRead.Empty;
            text = Clipboard.GetText(TextDataFormat.UnicodeText) ?? "";
            return text.Length == 0 ? MemoClipboardRead.Empty : MemoClipboardRead.Text;
        }
        catch (ExternalException ex)
        {
            error = ex;
            text = "";
            return MemoClipboardRead.Failed;
        }
    }

    /// <summary>
    /// メニューを開いたときの［貼り付け］の有効の判定。照会に失敗したら押せる状態にする（押した後に結果を出す）。
    /// </summary>
    public static bool MayHaveText()
    {
#if DEBUG
        if (Invalid) return true;
        if (UseMemory)
        {
            if (_memory.Length > 0) return true;
            if (!TryReadSeed(out var seed, out var id, out _)) return true;
            return seed is { Length: > 0 } && id != _lastSeedId;
        }
#endif
        try
        {
            return Clipboard.ContainsText(TextDataFormat.UnicodeText);
        }
        catch (ExternalException)
        {
            return true;
        }
    }

    /// <summary>ログ用の短い説明（例外の型と HRESULT。メッセージに本文は含まれない）。</summary>
    public static string Describe(Exception? error) =>
        error is null ? "unknown" : $"{error.GetType().Name} 0x{error.HResult:X8}";

#if DEBUG
    private static bool TakeFail(string operation)
    {
        if (FailMode == operation) return true;
        if (FailMode != operation + "-once") return false;
        ref var used = ref operation == "copy" ? ref _copyFailUsed : ref _pasteFailUsed;
        if (used) return false;
        used = true;
        return true;
    }

    private static bool Fail(out Exception? error, string what)
    {
        error = new ExternalException("Test failure: PRESENTERTOOLS_TEST_CLIPBOARD " + what);
        return false;
    }

    /// <summary>
    /// 試験用の種（<c>{"id": 番号, "text": "…"}</c>）を読む。ファイルまたは親のフォルダーが無いのは「種なし」（true・seed null）、
    /// あって読めない（アクセス拒否・その他の読み込みの誤り・JSON の不正）のは失敗（false）。
    /// File.Exists はアクセス拒否でも false を返すため使わず、直接読む（D24、R7）。
    /// </summary>
    private static bool TryReadSeed(out string? seed, out long id, out Exception? error)
    {
        seed = null;
        id = 0;
        error = null;
        if (string.IsNullOrEmpty(SeedPath)) return true;
        string json;
        try
        {
            json = File.ReadAllText(SeedPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                       or System.Security.SecurityException)
        {
            error = ex;
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            id = doc.RootElement.GetProperty("id").GetInt64();
            seed = doc.RootElement.GetProperty("text").GetString() ?? "";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            error = ex;
            seed = null;
            return false;
        }
    }
#endif
}
