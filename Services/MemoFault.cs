namespace PresenterTools.Services;

/// <summary>
/// メモの窓の試験用の故障（docs/design-1.12.0.md M15。Debug ビルドだけ）。
/// 環境変数 <c>PRESENTERTOOLS_TEST_MEMO_FAIL</c> の値: <c>create</c>（窓の生成を毎回失敗させる。可視化の前）、
/// <c>show-once</c>（2 回目以降の表示を 1 回だけ失敗させる。<c>Show()</c> の後に例外）、
/// <c>restore-once</c>（ショートカットでの最小化・最大化からの復元を 1 回だけ失敗させる。V1.13.0）。Release では常に何もしない。
/// </summary>
public static class MemoFault
{
#if DEBUG
    private static readonly string Mode = (Environment.GetEnvironmentVariable("PRESENTERTOOLS_TEST_MEMO_FAIL") ?? "").Trim().ToLowerInvariant();
#else
    private static readonly string Mode = ""; // const だと Release で到達できないコードの警告になる
#endif

    private static bool _showUsed, _restoreUsed;

    /// <summary>窓の生成を失敗させる（create）。</summary>
    public static void ThrowIfCreate()
    {
        if (Mode == "create") throw new InvalidOperationException("Test failure: PRESENTERTOOLS_TEST_MEMO_FAIL create");
    }

    /// <summary>2 回目以降の表示を 1 回だけ失敗させる（show-once）。</summary>
    public static void ThrowIfShowOnce()
    {
        if (Mode != "show-once" || _showUsed) return;
        _showUsed = true;
        throw new InvalidOperationException("Test failure: PRESENTERTOOLS_TEST_MEMO_FAIL show-once");
    }

    /// <summary>最小化・最大化からの復元を 1 回だけ失敗させる（restore-once）。</summary>
    public static void ThrowIfRestoreOnce()
    {
        if (Mode != "restore-once" || _restoreUsed) return;
        _restoreUsed = true;
        throw new InvalidOperationException("Test failure: PRESENTERTOOLS_TEST_MEMO_FAIL restore-once");
    }
}
