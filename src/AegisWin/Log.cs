using System.Globalization;

namespace AegisWin;

// ========================================
// 📝 ログ出力 (Aegis ファミリー標準)
// ========================================
// 📌 形式は Aegis 系共通仕様 §6 (2026-12-02、正本: aegis-bot
// docs/COMMON-SPEC.md) と同一。1 行は必ず次の形にする:
//   `2026-12-02 14:19:33 JST [WARN] [source] 本文`
// - 時刻は JST の壁時計表記 (UTC の ISO は運用時に読みにくいため)
// - レベルは INFO / WARN / ERROR のいずれか
// - [source] はコンポーネント名 (cli / main / briefing / diag /
//   notify / a2s-stream / settings 等)
// 📌 エラーは DescribeError で InnerException の原因チェーンを
// 最大 4 階層まで ` ← ` でつないで 1 行に展開する。UI 表示用の
// FriendlyError は要約文しか返さないため、そのままでは切り分けに
// 使えない (ログは切り分け用、表示は利用者用と役割を分ける)。
// 📌 出力先は標準出力 (INFO) / 標準エラー (WARN・ERROR) と
// %AppData%\AEGIS\aegis.log への追記。GUI 本体はコンソールを持た
// ないため、ファイル側が実質の記録になる。ログの書き込み失敗で
// 本処理を止めないよう、例外はすべて握りつぶす。
// ⚠️ 秘密情報 (A.A.S トークン等) をメッセージに含めないこと。

public static class Log
{
    // 🕐 日本時間 (Asia/Tokyo) の扱い。Data.ResolveTokyoTz と同じ規則:
    // タイムゾーン ID は OS で異なる (Linux/macOS: Asia/Tokyo、
    // Windows: Tokyo Standard Time) ため両方を試し、どちらも無い
    // 環境では UTC+9 の固定ゾーンへ倒す
    private static readonly TimeZoneInfo TokyoTz = ResolveTokyoTz();

    private static TimeZoneInfo ResolveTokyoTz()
    {
        foreach (string id in new[] { "Asia/Tokyo", "Tokyo Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST");
    }

    /// <summary>例外の既定 HResult (COR_E_EXCEPTION)。これと異なる
    /// HResult は切り分けに有用な情報として併記する</summary>
    private const int DefaultHResult = unchecked((int)0x80131500);

    private static readonly object Gate = new();

    /// <summary>ログファイルの保存先 (設定と同じ %AppData%\AEGIS\)</summary>
    public static string LogFilePath => Path.Combine(SettingsStore.DirPath, "aegis.log");

    /// <summary>時刻を JST 壁時計表記にする (例: 2026-12-02 14:19:33 JST)</summary>
    public static string FormatLogTime(DateTimeOffset utc)
        => TimeZoneInfo.ConvertTime(utc, TokyoTz)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " JST";

    /// <summary>1 行分のログ文字列を組み立てる</summary>
    public static string FormatLogLine(string level, string source, string message,
        DateTimeOffset? utc = null)
        => $"{FormatLogTime(utc ?? DateTimeOffset.UtcNow)} [{level}] [{source}] {message}";

    /// <summary>例外を原因チェーン (InnerException) まで 1 行に展開する。
    /// 先頭は例外メッセージのみとし、原因側 (2 つ目以降) は型名を
    /// 前置し、既定と異なる HResult があれば併記する (参照実装の
    /// describeError が先頭だけ素のメッセージにし、原因側へ型名と
    /// コードを付けるのと同じ考え方)。例:
    /// `接続に失敗しました ← HttpRequestException: ... ← SocketException: Connection refused (HResult 0x0000274D)`</summary>
    public static string DescribeError(Exception e)
    {
        var parts = new List<string>();
        Exception? cur = e;
        for (int depth = 0; depth < 4 && cur is not null; depth++)
        {
            string s = string.IsNullOrEmpty(cur.Message) ? cur.GetType().Name : cur.Message;
            if (parts.Count > 0)
            {
                string name = cur.GetType().Name;
                if (!s.StartsWith(name, StringComparison.Ordinal)) s = $"{name}: {s}";
                if (cur.HResult != DefaultHResult && cur.HResult != 0)
                    s += $" (HResult 0x{cur.HResult:X8})";
            }
            parts.Add(s);
            cur = cur.InnerException;
        }
        return string.Join(" ← ", parts);
    }

    /// <summary>INFO レベルのログを出す</summary>
    public static void Info(string source, string message) => Write("INFO", source, message, null);

    /// <summary>WARN レベルのログを出す。例外を渡すと原因チェーンを後ろへつなぐ</summary>
    public static void Warn(string source, string message, Exception? ex = null)
        => Write("WARN", source, message, ex);

    /// <summary>ERROR レベルのログを出す。例外を渡すと原因チェーンを後ろへつなぐ</summary>
    public static void Error(string source, string message, Exception? ex = null)
        => Write("ERROR", source, message, ex);

    private static void Write(string level, string source, string message, Exception? ex)
    {
        if (ex is not null) message = $"{message} ← {DescribeError(ex)}";
        string line = FormatLogLine(level, source, message);
        lock (Gate)
        {
            try
            {
                if (level == "INFO") Console.WriteLine(line);
                else Console.Error.WriteLine(line);
            }
            catch (Exception) { /* コンソールが無い環境では何もしない */ }
            try
            {
                Directory.CreateDirectory(SettingsStore.DirPath);
                File.AppendAllText(LogFilePath, line + Environment.NewLine);
            }
            catch (Exception) { /* ログ保存の失敗は本処理を止めない */ }
        }
    }
}
