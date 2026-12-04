using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using AegisWin;

// ========================================
// 🧪 AEGIS ロジック層フィクスチャテスト
// ========================================
// 📌 GUI 非依存のロジック層 (Data.* / A2sStream / Settings) を、
// 実 API の形式を模したフィクスチャで検証する。外部通信は行わない
// (取得系はすべてテスト用フックで差し替える)。
// 実行: dotnet run --project src/AegisTest/AegisTest.csproj -c Release

int passed = 0;
void Check(bool cond, string name)
{
    if (!cond) throw new InvalidOperationException($"FAIL: {name}");
    passed++;
}

try
{
    // ----------------------------------------
    // 🧱 基盤: バージョン・時刻・数値・地点検証
    // ----------------------------------------
    Check(Data.Version == "1.0.0", "version is 1.0.0");
    Check(Data.TryParseJstTime("2026/11/28 12:34:56", out var parsedTime)
        && parsedTime.Hour == 12 && parsedTime.Minute == 34, "jst time parse");
    Check(Data.TryParseJstTime("2026/11/28 12:34:56+09:00", out _), "jst time parse with suffix");
    Check(!Data.TryParseJstTime("2026-11-28", out _), "jst time parse rejects short");
    Check(!Data.TryParseJstTime(null, out _), "jst time parse rejects null");
    Check(Data.Round1(2.25) == 2.3 && Data.Round1(2.24) == 2.2, "round1 away from zero");
    Check(Data.RoundToLong(2.5) == 3 && Data.RoundToLong(-2.5) == -3, "round to long away from zero");
    Check(Data.NumStr(9.0) == "9.0" && Data.NumStr(4.8) == "4.8", "numstr keeps .0");
    Check(Data.FormatAgo(DateTimeOffset.UtcNow.AddSeconds(-30), DateTimeOffset.UtcNow) == "たった今", "format ago just now");
    Check(Data.FormatAgo(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow) == "5分前", "format ago minutes");

    Check(Data.ValidateLocationCoords(36.0, 139.0).Error is null, "coords ok in japan");
    Check(Data.ValidateLocationCoords(91, 139).Error is not null, "coords lat range error");
    Check(Data.ValidateLocationCoords(36, 181).Error is not null, "coords lon range error");
    Check(Data.ValidateLocationCoords(double.NaN, 139).Error is not null, "coords nan error");
    var coordWarn = Data.ValidateLocationCoords(0, 0);
    Check(coordWarn.Error is null && coordWarn.Warning is not null
        && coordWarn.Warning.Contains("日本域外"), "coords outside japan warning");

    Check(Data.FriendlyError(new TaskCanceledException()) == "タイムアウトしました", "friendly timeout");
    Check(Data.FriendlyError(new HttpStatusException(503)) == "サーバーエラー（HTTP 503）", "friendly http 503");
    Check(Data.FriendlyError(new HttpRequestException("x",
        new SocketException((int)SocketError.ConnectionRefused))) == "サーバーに接続できませんでした",
        "friendly connection refused");
    Check(Data.FriendlyError(new InvalidOperationException()) == "通信エラーが発生しました", "friendly generic");

    // ----------------------------------------
    // 📝 ログ (ファミリー標準形式・共通仕様 §6)
    // ----------------------------------------
    var logInstant = new DateTimeOffset(2026, 12, 2, 5, 19, 33, TimeSpan.Zero);
    Check(Log.FormatLogTime(logInstant) == "2026-12-02 14:19:33 JST", "log time is JST wall clock");
    Check(Log.FormatLogLine("WARN", "cwa", "本文", logInstant)
        == "2026-12-02 14:19:33 JST [WARN] [cwa] 本文", "log line format");
    Check(Log.FormatLogLine("INFO", "a2s", "ok", logInstant)
        == "2026-12-02 14:19:33 JST [INFO] [a2s] ok", "log line info format");
    Check(Log.DescribeError(new InvalidOperationException("単体")) == "単体", "describe error single");
    var chainedError = new InvalidOperationException("外側",
        new HttpRequestException("中間", new SocketException((int)SocketError.ConnectionRefused)));
    string describedChain = Log.DescribeError(chainedError);
    Check(describedChain.StartsWith("外側 ← HttpRequestException: 中間"), "describe error chain head");
    Check(describedChain.Contains(" ← SocketException: "), "describe error chain names innermost type");
    Check(describedChain.Contains("HResult 0x"), "describe error includes non-default hresult");
    Check(!Log.DescribeError(new Exception("素")).Contains("HResult"), "describe error omits default hresult");
    Exception deepError = new Exception("最深");
    for (int i = 0; i < 5; i++) deepError = new Exception($"階層{i}", deepError);
    Check(Log.DescribeError(deepError).Split(" ← ").Length == 4, "describe error caps at 4 levels");

    // ----------------------------------------
    // 🌐 HTTP: リトライ・キャッシュ・同時取得の共有
    // ----------------------------------------
    Data.RetryDelayOverride = _ => Task.CompletedTask;
    int attempts = 0;
    Data.FetchAttemptOverride = (attempt, url, json) =>
    {
        attempts++;
        if (attempts < 3) throw new HttpRequestException("down");
        return Task.FromResult("ok-body");
    };
    Check(await Data.FetchAsync("https://example.test/retry") == "ok-body" && attempts == 3,
        "http retries then succeeds");
    attempts = 0;
    Data.FetchAttemptOverride = (attempt, url, json) =>
    {
        attempts++;
        throw new HttpStatusException(404);
    };
    bool threw404 = false;
    try { await Data.FetchAsync("https://example.test/notfound"); }
    catch (HttpStatusException e) { threw404 = e.StatusCode == 404; }
    Check(threw404 && attempts == 1, "http 404 fails immediately");
    attempts = 0;
    Data.FetchAttemptOverride = (attempt, url, json) =>
    {
        attempts++;
        if (attempts < 2) throw new HttpStatusException(503);
        return Task.FromResult("recovered");
    };
    Check(await Data.FetchAsync("https://example.test/flaky") == "recovered" && attempts == 2,
        "http 503 is retried");
    // キャッシュ: 同一 URL の2回目は試行しない
    attempts = 0;
    Data.FetchAttemptOverride = (attempt, url, json) =>
    {
        attempts++;
        return Task.FromResult("cached-body");
    };
    await Data.FetchAsync("https://example.test/cache");
    Check(await Data.FetchAsync("https://example.test/cache") == "cached-body" && attempts == 1,
        "http response cache");
    Data.FetchAttemptOverride = null;
    Data.RetryDelayOverride = null;

    // ----------------------------------------
    // 📏 震度・深刻度
    // ----------------------------------------
    Check(Data.ScaleToStr(0) == "不明" && Data.ScaleToStr(10) == "1" && Data.ScaleToStr(20) == "2"
        && Data.ScaleToStr(30) == "3" && Data.ScaleToStr(40) == "4", "scale to str basic");
    Check(Data.ScaleToStr(45) == "5弱" && Data.ScaleToStr(50) == "5強"
        && Data.ScaleToStr(55) == "6弱" && Data.ScaleToStr(60) == "6強"
        && Data.ScaleToStr(70) == "7", "scale to str upper");
    Check(Data.SeverityOf(45, null) == "CRITICAL" && Data.SeverityOf(0, 6.0) == "CRITICAL", "severity critical");
    Check(Data.SeverityOf(40, null) == "HIGH" && Data.SeverityOf(0, 5.0) == "HIGH", "severity high");
    Check(Data.SeverityOf(30, null) == "MEDIUM" && Data.SeverityOf(0, 4.5) == "MEDIUM", "severity medium");
    Check(Data.SeverityOf(20, null) == "LOW" && Data.SeverityOf(10, null) == "INFO", "severity low/info");
    Check(Data.SeverityEmoji("CRITICAL") == "🔴" && Data.SeverityEmoji("HIGH") == "🟠"
        && Data.SeverityEmoji("MEDIUM") == "🟡" && Data.SeverityEmoji("LOW") == "🟢"
        && Data.SeverityEmoji("INFO") == "ℹ️", "severity emoji");

    // ----------------------------------------
    // 🌋 地震: 電文マージと表示文
    // ----------------------------------------
    Check(Data.QuakeTypeRank("DetailScale") == 4 && Data.QuakeTypeRank("ScaleAndDestination") == 3
        && Data.QuakeTypeRank("Foreign") == 3 && Data.QuakeTypeRank("Destination") == 2
        && Data.QuakeTypeRank("ScalePrompt") == 1, "quake type rank");
    Check(Data.QuakeIssueLabel("ScalePrompt", "None") == "速報", "quake label prompt");
    Check(Data.QuakeIssueLabel("DetailScale", "None") == "確定", "quake label final");
    Check(Data.QuakeIssueLabel("DetailScale", "訂正報") == "訂正", "quake label correct");

    Data.ResetLocations();
    var tg = new Data.QuakeTelegram
    {
        Time = "2026/11/19 06:41:00",
        HypoName = "群馬県南部",
        Mag = 4.8,
        DepthKm = 40,
        MaxScale = 40,
        Lat = 36.3,
        Lon = 139.0,
        IssueType = "DetailScale",
        IssueCorrect = "None",
        TsunamiKind = "None",
    };
    tg.Points.Add(new Data.QuakePoint("群馬県", "高崎市高松町", 40, false));
    tg.Points.Add(new Data.QuakePoint("埼玉県", "さいたま市大宮区天沼町", 30, false));
    tg.PrefScales.Add(("群馬県", 40));
    tg.PrefScales.Add(("埼玉県", 30));
    var merged = Data.MergeQuakeGroup(new List<Data.QuakeTelegram> { tg });
    Check(merged.Place == "群馬県南部" && merged.MaxScale == 40 && merged.Sev == "HIGH", "quake merged basics");
    Check(merged.Detail.Contains("11/19 06:41発生") && merged.Detail.Contains("確定")
        && merged.Detail.Contains("M4.8") && merged.Detail.Contains("深さ約40km"), "quake detail head");
    Check(merged.Detail.Contains("津波の心配はありません"), "quake detail tsunami none");
    // 🕐 発表時刻 (段階 2): IssueTime 未設定の材料では併記しない
    Check(!merged.Detail.Contains("発表:"), "quake detail no announced without issue time");
    Check(merged.Detail.Contains("最大震度観測 高崎市高松町"), "quake detail top point");
    Check(merged.Detail.Contains("高崎市の震度 4（実測／観測点「高崎市高松町」の実測震度 4）"),
        "quake detail takasaki measured");
    Check(merged.Detail.Contains("さいたま市の震度 3（実測／観測点「さいたま市大宮区天沼町」の実測震度 3）"),
        "quake detail omiya measured");
    Check(merged.Detail.Contains("群馬県内の最大震度 4") && merged.Detail.Contains("埼玉県内の最大震度 3"),
        "quake detail pref max");
    Check(merged.Observation.Contains("観測点情報（実測）")
        && merged.Observation.Contains("最大震度観測点: 高崎市高松町 震度4"), "quake observation summary");
    // 📡 出典行 (段階 5 追補 G-2): 専用種別にもイベントごとの
    // 出典を付ける。国内は既定表記、国外は経路から機関を名指し
    Check(merged.Detail.Contains("出典: 気象庁・P2P地震情報｜A.A.S 編集電文"), "quake attribution domestic");
    Check(Data.QuakeAgencyText(false, new[] { "usgs" }) == "気象庁・P2P地震情報", "attribution domestic ignores sources");
    Check(Data.QuakeAgencyText(true, Array.Empty<string>()) == "気象庁・P2P地震情報", "attribution foreign without agency falls back to JMA text");
    Check(Data.QuakeAgencyText(true, new[] { "cwa", "dmdss", "cwa" }) == "台湾中央気象署（CWA）・気象庁", "attribution foreign dedups and adds JMA route");
    var tgForeign = new Data.QuakeTelegram
    {
        Time = "2026/11/19 06:41:00", HypoName = "インドネシア付近", Mag = 6.1, MaxScale = 0,
        Foreign = true, IssueType = "Foreign", TsunamiKind = "Unknown",
    };
    tgForeign.Sources.Add("emsc");
    tgForeign.Sources.Add("bmkg");
    Check(Data.MergeQuakeGroup(new List<Data.QuakeTelegram> { tgForeign }).Detail
        .Contains("出典: EMSC-CSEM・インドネシア気象気候地球物理庁（BMKG）｜A.A.S 編集電文"), "quake attribution foreign agencies");

    // 実測なしの地点は推定で埋めない
    var tgNoPoints = new Data.QuakeTelegram
    {
        Time = "2026/11/19 06:41:00", HypoName = "遠方", MaxScale = 20, IssueType = "DetailScale",
    };
    var mergedFar = Data.MergeQuakeGroup(new List<Data.QuakeTelegram> { tgNoPoints });
    Check(mergedFar.Detail.Contains("高崎の震度 不明（観測点の実測なし）"), "quake location unknown without points");
    Check(mergedFar.Detail.Contains("M不明") && mergedFar.Detail.Contains("深さ不明"), "quake unknown mag/depth");
    // 深さ 0 は「ごく浅い」
    var tgShallow = new Data.QuakeTelegram
    {
        Time = "2026/11/19 06:41:00", HypoName = "浅い", DepthKm = 0, MaxScale = 20, IssueType = "DetailScale",
    };
    Check(Data.MergeQuakeGroup(new List<Data.QuakeTelegram> { tgShallow }).Detail.Contains("深さごく浅い"),
        "quake depth zero is shallow");
    // マージ: 速報より詳細を優先し、津波は確定値を採る
    var tgPrompt = new Data.QuakeTelegram
    {
        Time = "2026/11/19 06:41:00", HypoName = "", MaxScale = 30,
        IssueType = "ScalePrompt", TsunamiKind = "Checking", IssueTime = new DateTime(2026, 11, 19, 6, 41, 30),
    };
    var tgDetail = new Data.QuakeTelegram
    {
        Time = "2026/11/19 06:41:00", HypoName = "群馬県南部", Mag = 4.8, MaxScale = 40,
        IssueType = "DetailScale", TsunamiKind = "None", IssueTime = new DateTime(2026, 11, 19, 6, 42, 0),
    };
    var mergedPair = Data.MergeQuakeGroup(new List<Data.QuakeTelegram> { tgPrompt, tgDetail });
    Check(mergedPair.Place == "群馬県南部" && mergedPair.MaxScale == 40
        && mergedPair.Detail.Contains("津波の心配はありません"), "quake merge prefers detail and decided tsunami");
    // 🕐 発表時刻 (段階 2): 主報 (DetailScale) の IssueTime が併記される
    Check(mergedPair.Detail.Contains("発表: 11/19 06:42"), "quake detail shows announced time");
    Check(Data.LocationCity(Data.Takasaki) == "高崎市" && Data.LocationCity(Data.Omiya) == "さいたま市",
        "location city fixed");
    Check(Data.LocationCity(new Location("伊勢崎市", 36.3, 139.2, "100000", "南部")) == "伊勢崎市",
        "location city from suffix");
    Check(Data.LocationCity(new Location("自宅", 36.3, 139.2, "100000", "南部")) is null,
        "location city null for plain name");

    // ----------------------------------------
    // 🌊 津波セクション
    // ----------------------------------------
    var tsunamiNone = Data.BuildTsunamiSection(null);
    Check(tsunamiNone.Level == "ok" && tsunamiNone.Body.Contains("発表されていません"), "tsunami none section");
    var tsunamiInfo = new Data.TsunamiInfo { Time = "2026/11/26 09:01:00" };
    tsunamiInfo.Areas.Add(new Data.TsunamiArea("宮城県沿岸", "Warning", "3m", "09:30", null));
    tsunamiInfo.Areas.Add(new Data.TsunamiArea("福島県沿岸", "Watch", "1m", null, "第1波の到達を確認"));
    var tsunamiSec = Data.BuildTsunamiSection(tsunamiInfo);
    Check(tsunamiSec.Level == "danger" && tsunamiSec.Body.Contains("津波警報")
        && tsunamiSec.Body.Contains("宮城県沿岸") && tsunamiSec.Body.Contains("予想 3m")
        && tsunamiSec.Body.Contains("第1波到達予想 09:30")
        && tsunamiSec.Body.Contains("第1波の到達を確認")
        && tsunamiSec.Body.Contains("発表: 2026/11/26 09:01:00"), "tsunami warning section");
    var tsunamiWatchOnly = new Data.TsunamiInfo { Time = "2026/11/26 09:01:00" };
    tsunamiWatchOnly.Areas.Add(new Data.TsunamiArea("福島県沿岸", "Watch", "1m", null, null));
    Check(Data.BuildTsunamiSection(tsunamiWatchOnly).Level == "warn", "tsunami watch level");
    // 🌊 ラベル表の正典化 (Aegis 系全体統一・段階 1): 閉じた語彙の
    // 全値を固定する。grade の生文字列が表示に出てはならない
    Check(Data.TsunamiGradeLabel("MajorWarning") == "大津波警報", "grade label MajorWarning");
    Check(Data.TsunamiGradeLabel("Warning") == "津波警報", "grade label Warning");
    Check(Data.TsunamiGradeLabel("Watch") == "津波注意報", "grade label Watch");
    Check(Data.TsunamiGradeLabel("Forecast") == "津波予報", "grade label Forecast");
    Check(Data.TsunamiGradeLabel("Unknown") == "津波情報", "grade label Unknown");
    Check(Data.TsunamiGradeLabel("SomethingNew") == "津波情報", "grade label fallback");
    Check(Data.TsunamiKindLabel("None") == "津波の心配はありません", "kind label None");
    Check(Data.TsunamiKindLabel("NonEffective") == "若干の海面変動が予想されますが、津波被害の心配はありません", "kind label NonEffective");
    Check(Data.TsunamiKindLabel("Forecast") == "若干の海面変動の可能性があります", "kind label Forecast");
    Check(Data.TsunamiKindLabel("Advisory") == "津波注意報が発表されています", "kind label Advisory");
    Check(Data.TsunamiKindLabel("Warning") == "津波警報が発表されています", "kind label Warning");
    Check(Data.TsunamiKindLabel("Checking") == "調査中", "kind label Checking");
    Check(Data.TsunamiKindLabel("Unknown") == "調査中", "kind label Unknown");
    Check(Data.TsunamiKindLabel("Unknown", foreign: true) == "情報なし", "kind label foreign Unknown");
    Check(Data.TsunamiKindLabel("SomethingNew") == "調査中", "kind label fallback");
    var tsunamiForecastOnly = new Data.TsunamiInfo { Time = "2026/11/26 09:01:00" };
    tsunamiForecastOnly.Areas.Add(new Data.TsunamiArea("千葉県沿岸", "Forecast", "0.2m", null, null));
    Check(Data.BuildTsunamiSection(tsunamiForecastOnly).Body.Contains("津波予報: 千葉県沿岸"),
        "tsunami forecast group label not raw");
    // 🌊 予報のみでは注意報の行動喚起を出さない (Bot の扱いに合わせる。
    // 全体統一・段階 5)。レベルは info で、まとめでは「予報あり」になる
    var tsunamiForecastSec = Data.BuildTsunamiSection(tsunamiForecastOnly);
    Check(tsunamiForecastSec.Level == "info"
        && tsunamiForecastSec.Body.Contains("津波予報が発表されています")
        && !tsunamiForecastSec.Body.Contains("津波注意報が発表されています"),
        "tsunami forecast-only has no advisory guidance");
    Check(Data.BuildTsunamiSection(tsunamiWatchOnly).Body
            .Contains("津波注意報が発表されています"),
        "tsunami watch keeps advisory guidance");
    var tsunamiCancelled = new Data.TsunamiInfo { Cancelled = true, Time = "2026/11/26 10:00:00" };
    Check(Data.BuildTsunamiSection(tsunamiCancelled).Level == "ok"
        && Data.BuildTsunamiSection(tsunamiCancelled).Body.Contains("解除"), "tsunami cancelled section");
    // 📡 出典行 (段階 5 追補 G-2): イベントがある津波セクション
    // には出典が付き、発表なしのセクションには付かない
    Check(tsunamiSec.Body.Contains("出典: 気象庁・P2P地震情報（津波情報）｜A.A.S 編集電文"), "tsunami attribution line");
    Check(Data.BuildTsunamiSection(tsunamiCancelled).Body.Contains("出典: 気象庁・P2P地震情報（津波情報）｜A.A.S 編集電文"), "tsunami cancelled attribution line");
    Check(!tsunamiNone.Body.Contains("出典:"), "tsunami none has no attribution");
    var tsunamiMany = new Data.TsunamiInfo();
    for (int i = 0; i < 15; i++)
        tsunamiMany.Areas.Add(new Data.TsunamiArea($"区域{i}", "Watch", null, null, null));
    Check(Data.BuildTsunamiSection(tsunamiMany).Body.Contains("ほか3区域"), "tsunami truncation");
    Check(Data.TsunamiGradeRank("MajorWarning") == 3 && Data.TsunamiGradeRank("Warning") == 2
        && Data.TsunamiGradeRank("Watch") == 1, "tsunami grade rank");

    Console.WriteLine($"--- part 1 done ({passed}) ---");

    // ----------------------------------------
    // 🚨 EEW: 見出し・ガイド・同一視キー・到達予想
    // ----------------------------------------
    string Fmt(DateTime t) => t.ToString("yyyy/MM/dd HH:mm:ss",
        System.Globalization.CultureInfo.InvariantCulture);
    var eewNow = Data.NowInTokyo();
    var eew = new Data.EewInfo
    {
        OriginTime = Fmt(eewNow.AddSeconds(-30)),
        HypoName = "群馬県南部",
        EstMaxScale = 45,
        Mag = 5.2,
        Depth = 10,
        Lat = 36.0,
        Lon = 139.0,
        IsWarn = true,
        Serial = 3,
        EventId = "20261126000123",
    };
    eew.Areas.Add(new Data.EewArea
    {
        Name = "群馬県南部", Pref = "群馬県", ScaleFrom = 45, ScaleTo = 50,
        ArrivalTime = eewNow.AddSeconds(40),
    });
    eew.Areas.Add(new Data.EewArea { Name = "埼玉県南部", Pref = "埼玉県", ScaleFrom = 40, ScaleTo = 99 });

    Check(Data.EewTitle(eew) == "🚨 緊急地震速報（警報）", "eew title warn");
    var eewForecast = new Data.EewInfo { OriginTime = eew.OriginTime, HypoName = "x", IsWarn = false };
    Check(Data.EewTitle(eewForecast) == "🚨 緊急地震速報（予報）", "eew title forecast");
    Check(Data.EewTitle(new Data.EewInfo { IsCancel = true }) == "🚨 緊急地震速報（取消）", "eew title cancel");
    Check(Data.EewBaseBody(eew).Contains("第3報") && Data.EewBaseBody(eew).Contains("予想最大震度: 5弱"),
        "eew base body");
    // 🕐 発表時刻 (段階 2): AnnouncedTime があれば本文に併記される
    var eewAnnounced = new Data.EewInfo
    {
        OriginTime = "2026/11/26 10:00:00", AnnouncedTime = "2026/11/26 10:00:12",
        HypoName = "群馬県南部", EstMaxScale = 45, IsWarn = true,
    };
    Check(Data.EewBaseBody(eewAnnounced).Contains("発表時刻: 2026/11/26 10:00:12"),
        "eew base body shows announced time");
    Check(!Data.EewBaseBody(eew).Contains("発表時刻:"), "eew base body no announced time when unset");
    // 📡 出典行 (段階 5 追補 G-2): EEW セクションにも出典が付く
    Check(Data.EewSection(eew, eewNow)?.Body.Contains("出典: 気象庁 緊急地震速報（警報）｜A.A.S 編集電文") == true,
        "eew section attribution line warning");
    Check(Data.EewAttributionLine(false) == "出典: 気象庁 緊急地震速報（予報）｜A.A.S 編集電文",
        "eew attribution line forecast");
    Check(Data.EewActionGuide(new Data.EewInfo { EstMaxScale = 45 }).Contains("身の安全を確保"),
        "eew guide strong");
    Check(Data.EewActionGuide(new Data.EewInfo { EstMaxScale = 40 }) == "やや強い揺れに備えてください。",
        "eew guide middle");
    Check(Data.EewActionGuide(new Data.EewInfo { EstMaxScale = 30 }) == "揺れに注意してください。",
        "eew guide caution");
    Check(Data.EewActionGuide(new Data.EewInfo { EstMaxScale = 0, IsWarn = true }).Contains("身の安全を確保"),
        "eew guide unknown warn strong");
    Check(Data.EewActionGuide(new Data.EewInfo { EstMaxScale = 0, IsWarn = false }) == "揺れに注意してください。",
        "eew guide unknown forecast caution");
    Check(Data.EewActionGuide(new Data.EewInfo { EstMaxScale = 45, IsCancel = true }) == "",
        "eew guide none for cancel");
    Check(Data.EewIdentityKey(eew) == $"eew-{eew.OriginTime}@36.0,139.0", "eew identity key coords");
    var eewNoCoord = new Data.EewInfo { OriginTime = "2026/11/26 09:00:00", HypoName = "テスト震源" };
    Check(Data.EewIdentityKey(eewNoCoord) == "eew-2026/11/26 09:00:00-テスト震源", "eew identity key hypo");
    Check(Data.EewIdentityKey(new Data.EewInfo
    {
        OriginTime = "2026/11/26 09:00:00", HypoName = "x", IsCancel = true,
    }).EndsWith("-cancel"), "eew identity key cancel");
    // 📳 長周期地震動階級は震度階級とは別の尺度で、素の整数のまま出す
    Check(Data.LgClassLabel(3) == "階級3" && Data.LgRangeLabel(2, 3) == "階級2〜3"
        && Data.LgRangeLabel(3, null) == "階級3" && Data.LgRangeLabel(3, 3) == "階級3",
        "lg labels are plain integers");
    Check(Data.EewScaleRangeText(40, 99) == "4程度以上", "eew scale range or-more");
    Check(Data.EewScaleRangeText(45, 50) == "5弱〜5強", "eew scale range");
    Check(Data.EewScaleRangeText(40, 40) == "4", "eew scale range single");
    Check(Data.EewRegionalEstimateText(eew.Areas).Contains("埼玉県南部 震度4程度以上"),
        "eew regional estimate or-more");

    var selTakasaki = Data.SelectEewArea(eew, Data.Takasaki);
    Check(selTakasaki is not null && selTakasaki.Name == "群馬県南部", "eew select area takasaki");
    var arrTakasaki = Data.EewArrival(eew, Data.Takasaki);
    Check(arrTakasaki is not null && !arrTakasaki.Value.Estimated
        && Math.Abs((arrTakasaki.Value.Arrival - eewNow).TotalSeconds - 40) < 3,
        "eew arrival from announced");
    var arrOmiya = Data.EewArrival(eew, Data.Omiya);
    Check(arrOmiya is not null && arrOmiya.Value.Estimated, "eew arrival estimated fallback");
    var eewNoCoordInfo = new Data.EewInfo { OriginTime = Fmt(eewNow), HypoName = "x" };
    Check(Data.EewArrival(eewNoCoordInfo, Data.Takasaki) is null, "eew arrival null without coords");
    var countdown = Data.EewCountdownLines(eew, new[] { Data.Takasaki }, eewNow);
    Check(countdown.Count == 1 && countdown[0].Contains("高崎： あと約") && countdown[0].Contains("（予想）"),
        "eew countdown announced");
    var countdownPast = Data.EewCountdownLines(eew, new[] { Data.Takasaki }, eewNow.AddSeconds(50));
    Check(countdownPast.Count == 1 && countdownPast[0].Contains("到達した可能性が高いです"),
        "eew countdown arrived");
    Check(Data.EewCountdownLines(eew, new[] { Data.Takasaki }, eewNow.AddSeconds(100)).Count == 0,
        "eew countdown drops long past");
    Check(Data.EewLevel(eew, eewNow) == "danger", "eew level danger");
    Check(Data.EewLevel(new Data.EewInfo { OriginTime = Fmt(eewNow.AddMinutes(-10)) }, eewNow) == "warn",
        "eew level warn");
    Check(Data.EewLevel(new Data.EewInfo { OriginTime = Fmt(eewNow.AddMinutes(-20)) }, eewNow) is null,
        "eew level hidden after 15min");
    Check(Data.EewLevel(new Data.EewInfo { OriginTime = Fmt(eewNow.AddMinutes(1)) }, eewNow) == "danger",
        "eew level future is danger");
    var sample = Data.CreateSampleEew(eewNow);
    Check(sample.IsDemo && sample.EstMaxScale == 45
        && Math.Abs((sample.DemoArrival!.Value - eewNow).TotalSeconds - 30) < 1.5, "eew sample demo");

    // ----------------------------------------
    // 🌤️ 天気: WMO・気象庁予報・Open-Meteo
    // ----------------------------------------
    Check(Data.WmoText(0) == "快晴" && Data.WmoText(1) == "晴れ" && Data.WmoText(3) == "曇り"
        && Data.WmoText(65) == "大雨" && Data.WmoText(82) == "激しい雨"
        && Data.WmoText(99) == "雹を伴う雷雨" && Data.WmoText(12345) == "不明", "wmo text");
    Check(Data.WmoEmoji(0, null, 12) == "☀️" && Data.WmoEmoji(0, null, 23) == "🌙"
        && Data.WmoEmoji(1, null, 3) == "🌙", "wmo emoji day/night");
    Check(Data.WmoEmoji(2, 60, 12) == "🌧", "wmo emoji fair with high pop is rain");
    Check(Data.WmoEmoji(61, null, 12) == "🌧" && Data.WmoEmoji(3, null, 12) == "☁️"
        && Data.WmoEmoji(95, null, 12) == "⛈", "wmo emoji kinds");

    var jmaNow = Data.NowInTokyo();
    string Iso(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss+09:00",
        System.Globalization.CultureInfo.InvariantCulture);
    var jmaRoot = JsonNode.Parse($$"""
        [
          {"timeDefines":["{{Iso(jmaNow)}}","{{Iso(jmaNow.AddDays(1))}}"],
           "areas":[{"area":{"name":"南部","code":"100010"},
             "weatherCodes":["101","200"],"weathers":["晴れ 時々 くもり","くもり"],
             "winds":["北の風","南の風"],"waves":[]}]},
          {"timeDefines":["{{Iso(jmaNow.Date.AddHours(0))}}","{{Iso(jmaNow.Date.AddHours(6))}}","{{Iso(jmaNow.Date.AddHours(12))}}","{{Iso(jmaNow.Date.AddHours(18))}}"],
           "areas":[{"area":{"name":"南部","code":"100010"},"pops":["10","20","30","40"]}]},
          {"timeDefines":["{{Iso(jmaNow)}}","{{Iso(jmaNow)}}","{{Iso(jmaNow.AddDays(1))}}","{{Iso(jmaNow.AddDays(1))}}"],
           "areas":[{"area":{"name":"前橋","code":"100010"},"temps":["8","15","7","16"]}]}
        ]
        """);
    Check(Data.ForecastAreaCode(jmaRoot, Data.Takasaki) == "100010", "jma area code");
    var labeled = Data.ParseForecastLabeled(jmaRoot, Data.Takasaki, jmaNow);
    Check(labeled.Count == 2 && labeled[0].Label == "今日" && labeled[0].Text == "晴れ 時々 くもり"
        && labeled[1].Label == "明日", "jma forecast labeled");
    Check(Data.ParseForecast(jmaRoot, Data.Takasaki, jmaNow).Contains("今日: 晴れ 時々 くもり"),
        "jma forecast text");
    string popsEarly = Data.ParsePops(jmaRoot, jmaNow.Date);
    Check(popsEarly.Contains("0〜6時 10%") && popsEarly.Contains("18〜0時 40%"), "jma pops frames");
    string popsLate = Data.ParsePops(jmaRoot, jmaNow.Date.AddHours(13));
    Check(!popsLate.Contains("0〜6時") && !popsLate.Contains("6〜12時") && popsLate.Contains("12〜18時 30%"),
        "jma pops drops elapsed");
    Check(Data.ParseTemps(jmaRoot, Data.Takasaki) == "気温（前橋）: 今日 8〜15℃ / 明日 7〜16℃",
        "jma temps");

    // Open-Meteo: サフィックス付きキーだけを読む (サフィックス無しはダミー値)
    var omTimes = new List<string>();
    for (int i = 0; i < 48; i++) omTimes.Add(Iso(jmaNow.Date.AddHours(i)));
    string omTimesJson = string.Join(",", omTimes.Select(t => $"\"{t}\""));
    string Rep(string s, int n) => string.Join(",", Enumerable.Repeat(s, n));
    var omRoot = JsonNode.Parse($$"""
        {
          "current":{"temperature_2m":99.9,"temperature_2m_jma_seamless":12.34,
            "weather_code_jma_seamless":0,"wind_speed_10m_jma_seamless":9.6},
          "hourly":{"time":[{{omTimesJson}}],
            "temperature_2m_jma_seamless":[{{Rep("10.0", 48)}}],
            "precipitation_probability_ecmwf_ifs025":[{{Rep("20", 48)}}],
            "weather_code_jma_seamless":[{{Rep("1", 48)}}],
            "precipitation_jma_seamless":[{{Rep("0.0", 48)}}]},
          "daily":{"time":["{{Iso(jmaNow.Date)}}","{{Iso(jmaNow.Date.AddDays(1))}}","{{Iso(jmaNow.Date.AddDays(2))}}"],
            "temperature_2m_max_jma_seamless":[15.0,16.0,17.0],
            "temperature_2m_min_jma_seamless":[8.0,7.0,6.0],
            "precipitation_sum_jma_seamless":[3.2,0.0,0.0],
            "precipitation_probability_max_ecmwf_ifs025":[85,40,10],
            "weather_code_jma_seamless":[61,1,0]}
        }
        """);
    string omCurrent = Data.ParseOpenMeteoCurrent(omRoot, jmaNow);
    Check(omCurrent.Contains("現在：快晴 12.3℃") && !omCurrent.Contains("99"), "open-meteo current suffixed only");
    Check(omCurrent.Contains("風 10km/h") && omCurrent.Contains("今日 8〜15℃")
        && omCurrent.Contains("降水確率 最大85%"), "open-meteo current parts");
    Check(omCurrent.Contains("傘をお持ちください"), "open-meteo umbrella line at pop>=80");
    Check(omCurrent.Contains("今日の降水量： 3.2mm"), "open-meteo precipitation sum");
    Check(omCurrent.Contains("明日：晴れ 7〜16℃"), "open-meteo tomorrow line");
    var hourlyEntries = Data.ParseHourlyEntries(omRoot, jmaNow);
    Check(hourlyEntries.Count is > 0 and <= 12 && hourlyEntries.All(e => e.Time.Hour % 3 == 0),
        "open-meteo hourly entries 3h steps");
    Check(Data.ParseHourly(omRoot, jmaNow).StartsWith("時間別："), "open-meteo hourly text");
    var dailyEntries = Data.ParseDailyEntries(omRoot);
    Check(dailyEntries.Count == 3 && dailyEntries[0].Max == 15.0, "open-meteo daily entries");
    Check(Data.ParseWeekly(omRoot).StartsWith("週間：")
        && !Data.ParseWeekly(omRoot).Contains("85%"), "open-meteo weekly skips today");
    Check(Data.OpenMeteoModels == "jma_seamless,ecmwf_ifs025", "open-meteo models order fixed");
    Check(Data.OpenMeteoSourceNote.Contains("気象庁モデル") && Data.OpenMeteoSourceNote.Contains("ECMWF"),
        "open-meteo source note");

    // ----------------------------------------
    // 🌧️ レーダー: タイル計算・フレーム
    // ----------------------------------------
    var tokyoTile = Data.LatLonToTile(35.6812, 139.7671, 10);
    Check(tokyoTile.X == 909 && tokyoTile.Y == 403, "latlon to tile tokyo z10");
    Check(Data.JmaTileUrl("202611280900", "202611281200", 8, 10, 20)
        == "https://www.jma.go.jp/bosai/jmatile/data/nowc/202611280900/none/202611281200/surf/hrpns/8/10/20.png",
        "jma tile url");
    Check(Data.GsiTileUrl(8, 10, 20) == "https://cyberjapandata.gsi.go.jp/xyz/std/8/10/20.png",
        "gsi tile url");
    Check(Data.RainViewerTileUrl("/v2/radar/123", 7, 10, 20)
        == "https://tilecache.rainviewer.com/v2/radar/123/256/7/10/20/2/1_1.png", "rainviewer tile url");
    var coverage = Data.RainTileCoverage(100, 200);
    Check(coverage.Count == 4 && coverage.Any(p => p.OffsetX == -256 && p.OffsetY == -256)
        && coverage.Any(p => p.OffsetX == 256 && p.OffsetY == 256), "rain tile coverage z8 from z7");
    Check(Data.RainTileDrawSize == 512, "rain tile draw size");
    Check(Data.RadarFrameCacheReusable(jmaNow.AddMinutes(-9), jmaNow)
        && !Data.RadarFrameCacheReusable(jmaNow.AddMinutes(-11), jmaNow), "radar cache reusable 10min");
    Check(Data.RadarFrameAgeText(jmaNow.AddMinutes(-5), jmaNow) == "約5分前の観測", "radar age text");
    Check(Data.RadarFrameAgeText(jmaNow.AddMinutes(-25), jmaNow).Contains("古い観測です"),
        "radar age stale note");
    // フレーム選択: 配列の並び順に頼らず、実況 (basetime == validtime) の
    // うち validtime 最大のものを選ぶ。先頭は予測フレーム (basetime !=
    // validtime で validtime が最大)、末尾は最古の実況 — どちらも選ばない
    var targetTimes = Data.ParseJson("""
        [
          {"basetime":"20261202050000","validtime":"20261202060000"},
          {"basetime":"20261202050000","validtime":"20261202050000"},
          {"basetime":"20261202045500","validtime":"20261202045500"},
          {"basetime":"20261202045000","validtime":"20261202045000"}
        ]
        """);
    var jmaFrame = Data.SelectJmaNowcastFrame(targetTimes);
    Check(jmaFrame.Basetime == "20261202050000" && jmaFrame.Validtime == "20261202050000",
        "jma frame selects newest actual not last element");
    bool frameThrew = false;
    try
    {
        Data.SelectJmaNowcastFrame(Data.ParseJson(
            """[{"basetime":"20261202050000","validtime":"20261202060000"}]"""));
    }
    catch (InvalidOperationException) { frameThrew = true; }
    Check(frameThrew, "jma frame rejects forecast-only list");
    // validtime は 14 桁 UTC → JST 壁時計 (+9 時間)。12 桁や不正値は null
    var vtParsed = Data.ParseJmaValidtime("20261202050000");
    Check(vtParsed is not null && vtParsed.Value.Hour == 14 && vtParsed.Value.Minute == 0,
        "jma validtime 14-digit utc to jst");
    Check(Data.ParseJmaValidtime("202612020500") is null, "jma validtime rejects 12 digits");
    Check(Data.ParseJmaValidtime("not-a-time") is null && Data.ParseJmaValidtime(null) is null,
        "jma validtime rejects garbage");
    // 鮮度表示: 解析した実フレーム時刻で新しい観測は小さい経過、
    // 古い観測は警告文言になる (旧実装は常時「約0分前」だった)
    Check(Data.RadarFrameAgeText(vtParsed!.Value, vtParsed.Value.AddMinutes(5)) == "約5分前の観測",
        "jma frame age from parsed validtime fresh");
    Check(Data.RadarFrameAgeText(vtParsed.Value, vtParsed.Value.AddMinutes(30)).Contains("古い観測です"),
        "jma frame age from parsed validtime stale warns");
    // バイト取得: 404 は即失敗、5xx はリトライ
    int byteAttempts = 0;
    Data.FetchBytesAttemptOverride = (attempt, url) =>
    {
        byteAttempts++;
        throw new HttpStatusException(404);
    };
    bool byteThrew = false;
    try { await Data.FetchBytesAsync("https://example.test/tile404"); }
    catch (HttpStatusException) { byteThrew = true; }
    Check(byteThrew && byteAttempts == 1, "bytes 404 immediate");
    byteAttempts = 0;
    Data.FetchBytesAttemptOverride = (attempt, url) =>
    {
        byteAttempts++;
        if (byteAttempts < 3) throw new HttpStatusException(500);
        return Task.FromResult(new byte[] { 1, 2, 3 });
    };
    var bytes = await Data.FetchBytesAsync("https://example.test/tile500");
    Check(bytes.Length == 3 && byteAttempts == 3, "bytes 500 retried");
    Data.FetchBytesAttemptOverride = null;

    // ----------------------------------------
    // 📰 ニュース: RSS・要約・選択
    // ----------------------------------------
    const string rss = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0"><channel>
        <item><title>関東で震度4の地震</title><link>https://example.test/1</link>
          <description>&lt;p&gt;地震の概要&lt;/p&gt;</description>
          <pubDate>Sat, 28 Nov 2026 10:00:00 +0900</pubDate></item>
        <item><title>通常のニュース</title><link>https://example.test/2</link>
          <description>ふつうの本文</description>
          <pubDate>Sat, 28 Nov 2026 09:00:00 +0900</pubDate></item>
        <item><title>リンク無し</title><description>捨てられる</description></item>
        <item><title>重複リンク</title><link>https://example.test/2</link>
          <description>重複</description></item>
        </channel></rss>
        """;
    var rssItems = Data.ParseRss(rss);
    Check(rssItems.Count == 3 && rssItems[0].Title == "関東で震度4の地震", "rss parse");
    Check(rssItems[0].Summary == "地震の概要", "rss summary strips html");
    Check(rssItems[0].Published is not null && rssItems[0].Published!.Value.Hour == 10, "rss pubdate jst");
    var selected = Data.SelectNewsItems(rssItems);
    Check(selected.Count == 2 && selected[0].Link == "https://example.test/1",
        "news select dedupe + disaster first");
    Check(Data.IsDisasterNews("大雨警報が発表", "") && !Data.IsDisasterNews("通常の話題", "本文"),
        "news disaster keywords");
    Check(Data.NhkRssFeedUrls.Length == 2
        && Data.NhkRssFeedUrls.All(u => u.StartsWith("https://www3.nhk.or.jp/rss/news/")),
        "nhk rss host is www3");
    Check(Data.DisasterKeywords.Length == 16, "news disaster keyword count");
    Check(Data.SummarizeText("<p>abc</p>  def") == "abc def", "summarize collapses whitespace");
    string longText = Data.SummarizeText(new string('あ', 100));
    Check(longText.Length == 81 && longText.EndsWith("…"), "summarize truncates at 80");

    Console.WriteLine($"--- part 2 done ({passed}) ---");

    // ----------------------------------------
    // 🗾 都道府県マスタ
    // ----------------------------------------
    Check(Data.Prefectures.Length == 47, "prefectures count 47");
    Check(Data.PrefNameByCode("100000") == "群馬県" && Data.PrefNameByCode("110000") == "埼玉県"
        && Data.PrefNameByCode("471000") == "沖縄県", "pref name by code");
    // 代表予報区コードの例外3件 (家族標準) と、それ以外は XX0000 の原則
    Check(Data.PrefNameByCode("016000") == "北海道", "pref hokkaido representative code 016000");
    Check(Data.PrefNameByCode("460100") == "鹿児島県" && Data.PrefNameByCode("471000") == "沖縄県",
        "pref exception codes kagoshima okinawa");
    var prefExceptions = new[] { "北海道", "鹿児島県", "沖縄県" };
    Check(Data.Prefectures.Where(p => !prefExceptions.Contains(p.Name))
        .All(p => p.Code.EndsWith("0000")), "pref standard codes end with 0000");
    Check(Data.PrefNameByCode("999999") is null, "pref name unknown code");

    // ----------------------------------------
    // 🩺 診断の整形 / 🔔 通知判定
    // ----------------------------------------
    var diagText = Data.FormatDiag(new List<Data.DiagResult>
    {
        new("気象庁 予報", true, "", 123),
        new("A2S", false, "未設定（地震系・警報・台風の情報は表示されません）", 0),
    });
    Check(diagText.Contains("○ 接続OK（123ms）: 気象庁 予報")
        && diagText.Contains("× 失敗（未設定（地震系・警報・台風の情報は表示されません））: A2S"),
        "diag format");
    var freshNow = Data.NowInTokyo();
    Check(Data.IsFreshEvent(freshNow.AddMinutes(-30), freshNow), "fresh 30min ago");
    Check(!Data.IsFreshEvent(freshNow.AddSeconds(-3601), freshNow), "not fresh over 1h");
    Check(Data.IsFreshEvent(freshNow.AddSeconds(299), freshNow)
        && !Data.IsFreshEvent(freshNow.AddSeconds(301), freshNow), "fresh future tolerance 300s");

    var quakeCand = Data.QuakeCandidates(new List<Quake> { merged })[0];
    Check(quakeCand.Id == "quake:2026/11/19 06:41:00:群馬県南部", "quake candidate id");
    Check(Data.ShouldNotify(quakeCand, 30, false) && !Data.ShouldNotify(quakeCand, 45, false),
        "should notify quake by scale");
    Check(Data.ShouldNotify(new Data.NotifyCandidate("tsunami", "tsunami:x", "t", "b", 0, "danger"),
        45, false), "should notify tsunami always");
    var advisoryCand = new Data.NotifyCandidate("warning", "warning:x:0", "t", "b", 0, "advisory");
    Check(!Data.ShouldNotify(advisoryCand, 30, false) && Data.ShouldNotify(advisoryCand, 30, true),
        "should notify advisory only when enabled");
    Check(Data.ShouldNotify(new Data.NotifyCandidate("warning", "w", "t", "b", 0, "warning"), 30, false),
        "should notify warning grade");

    // EEW の再通知は震度上昇時のみ
    var notifiedSet = new HashSet<string>();
    Check(Data.ShouldNotifyEew(eew, notifiedSet), "eew notify first");
    notifiedSet.Add(Data.EewNotifyId(eew));
    Check(!Data.ShouldNotifyEew(eew, notifiedSet), "eew no re-notify same scale");
    var eewStronger = new Data.EewInfo
    {
        OriginTime = eew.OriginTime, EstMaxScale = 50, IsWarn = true,
    };
    Check(Data.ShouldNotifyEew(eewStronger, notifiedSet), "eew re-notify on scale increase");
    var legacySet = new HashSet<string> { $"eew:{eew.OriginTime}" };
    Check(Data.ShouldNotifyEew(eew, legacySet), "eew legacy bare id counts as scale 0");
    var eewCancel = new Data.EewInfo { OriginTime = eew.OriginTime, IsCancel = true };
    Check(!Data.ShouldNotifyEew(eewCancel, new HashSet<string>()), "eew cancel not notified if original unseen");
    Check(Data.ShouldNotifyEew(eewCancel, notifiedSet), "eew cancel notified if original seen");
    Check(Data.EewNotifyId(eewCancel) == $"eew:{eew.OriginTime}:cancel", "eew cancel id");
    Check(Data.EewCandidate(eew, new[] { Data.Takasaki }, eewNow)!.Title == "🚨 緊急地震速報（警報）",
        "eew candidate title");

    // 警報候補: ID はコード列の Java ハッシュ (報告日時は含めない)
    Check(Data.JavaHashHex("abc") == "17862", "java hash hex abc");
    Check(Data.JavaHashHex("") == "0", "java hash hex empty");
    var warnInfo = new Data.WarningInfo { ReportDatetime = "2026/11/17 11:00:00" };
    warnInfo.Codes.Add("14"); warnInfo.Names.Add("雷注意報");
    warnInfo.Codes.Add("06"); warnInfo.Names.Add("大雪警報");
    warnInfo.MaxSeverity = 3;
    var warnCand = Data.WarningCandidate(Data.Takasaki, warnInfo);
    Check(warnCand is not null && warnCand.Grade == "warning"
        && warnCand.Id == $"warning:高崎:{Data.JavaHashHex("06,14")}", "warning candidate id and grade");
    var warnInfoLater = new Data.WarningInfo { ReportDatetime = "2026/11/17 12:00:00" };
    warnInfoLater.Codes.AddRange(warnInfo.Codes); warnInfoLater.Names.AddRange(warnInfo.Names);
    warnInfoLater.MaxSeverity = 3;
    Check(Data.WarningCandidate(Data.Takasaki, warnInfoLater)!.Id == warnCand!.Id,
        "warning candidate id ignores report datetime");
    Check(Data.WarningCandidate(Data.Takasaki, new Data.WarningInfo()) is null,
        "warning candidate null when empty");
    var specialInfo = new Data.WarningInfo { MaxSeverity = 4 };
    specialInfo.Codes.Add("01"); specialInfo.Names.Add("大雨特別警報");
    Check(Data.WarningCandidate(Data.Takasaki, specialInfo)!.Grade == "special", "warning grade special");

    var manyIds = Enumerable.Range(0, 305).Select(i => $"id{i}").ToList();
    var pruned = Data.PruneNotifiedIds(manyIds);
    Check(pruned.Count == 300 && pruned[0] == "id5" && pruned[^1] == "id304", "prune notified ids cap 300");

    // ----------------------------------------
    // 📋 ブリーフィング: まとめ導出とサーバーモード
    // ----------------------------------------
    var sumSections = new List<Section>
    {
        new("🌤 高崎の天気", "⚠ 発表中： 大雨警報、雷注意報（2026/11/28 10:00発表）\n今日: 晴れ", "warn"),
        new("🌤 大宮の天気", "⚠ 発表中： 雷注意報（2026/11/28 10:00発表）\n今日: くもり", "warn"),
        new("🌊 津波情報", "津波警報が発表されています", "danger"),
        new("🌋 地震情報", "🔴 群馬県南部\n詳細", "info"),
    };
    var summary = Data.Summarize(sumSections);
    Check(summary.Title == "📌 現在のまとめ" && summary.Level == "danger", "summary title and level");
    Check(summary.Body.Contains("大雨警報") && summary.Body.Split('、').Length >= 2
        && summary.Body.Contains("雷注意報"), "summary collects warnings");
    Check(summary.Body.IndexOf("雷注意報") == summary.Body.LastIndexOf("雷注意報"),
        "summary dedupes warning names");
    Check(summary.Body.Contains("津波: 警報・注意報あり"), "summary tsunami danger");
    Check(summary.Body.Contains("最新の地震: 🔴 群馬県南部"), "summary latest quake");
    var sumWatch = Data.Summarize(new List<Section> { new("🌊 津波情報", "注意報", "warn") });
    Check(sumWatch.Body.Contains("津波: 注意報あり") && sumWatch.Level == "warn", "summary tsunami watch");
    var sumOk = Data.Summarize(new List<Section> { new("🌊 津波情報", "なし", "ok") });
    Check(sumOk.Body.Contains("津波: なし"), "summary tsunami none");
    // 🌊 予報のみの津波はまとめでも「予報あり」(段階 5)
    var sumForecast = Data.Summarize(new List<Section> { new("🌊 津波情報", "予報", "info") });
    Check(sumForecast.Body.Contains("津波: 予報あり") && sumForecast.Level == "ok",
        "summary tsunami forecast");
    // 📢 汎用種別 (段階 4) も warn 以上はまとめへ集約する (段階 5)。
    // info の汎用セクションは載せない
    var sumGeneric = Data.Summarize(new List<Section>(),
        new List<Section>
        {
            new("🏃 避難情報 草津町", "レベル4 避難指示", "danger"),
            new("🌡️ 熱中症警戒アラート 群馬県", "本文", "info"),
        });
    Check(sumGeneric.Body.Contains("その他の警戒情報: 🏃 避難情報 草津町")
        && !sumGeneric.Body.Contains("熱中症") && sumGeneric.Level == "danger",
        "summary aggregates generic sections");
    var sumEmpty = Data.Summarize(new List<Section>());
    Check(sumEmpty.Body.Contains("特に注意が必要な情報はありません"), "summary empty");

    // サーバーモード: severity → level 変換と行動ガイド付加
    Data.FetchCoreOverride = (url, json) => Task.FromResult("""
        {"sections":[
          {"title":"🌋 地震情報","body":"本文1","severity":"CRITICAL","action_guide":"避難してください"},
          {"title":"🌤 天気","body":"本文2","severity":"HIGH"},
          {"title":"🌊 津波","body":"本文3","severity":"MEDIUM"},
          {"title":"その他","body":"本文4","severity":"LOW"}
        ]}
        """);
    var serverSections = await Data.FetchServerBriefingAsync();
    Check(serverSections.Count == 4 && serverSections[0].Level == "danger"
        && serverSections[0].Body.Contains("▶ 行動ガイド： 避難してください"), "server briefing critical");
    Check(serverSections[1].Level == "warn" && serverSections[2].Level == "warn"
        && serverSections[3].Level == "info", "server briefing severity mapping");
    Data.FetchCoreOverride = null;
    Data.ClearResponseCache();

    // ----------------------------------------
    // ⚙️ 設定・キャッシュ (実ファイルがある場合は触らない)
    // ----------------------------------------
    if (!File.Exists(SettingsStore.CachePath))
    {
        SettingsStore.SaveCache(new List<Section> { new("t", "正常な本文", "info") });
        var cache = SettingsStore.LoadCache();
        Check(cache is not null && cache.Sections.Count == 1, "briefing cache roundtrip");
        File.Delete(SettingsStore.CachePath);
        SettingsStore.SaveCache(new List<Section> { new("t", "取得できませんでした", "warn") });
        Check(!File.Exists(SettingsStore.CachePath), "briefing cache refuses error sections");
        SettingsStore.SaveCache(new List<Section> { new("取得エラー", "本文", "warn") });
        Check(!File.Exists(SettingsStore.CachePath), "briefing cache refuses error title");
    }

    Console.WriteLine($"--- part 3 done ({passed}) ---");

    // ----------------------------------------
    // 📡 A.A.S: 検証・変換・保持・同期
    // ----------------------------------------
    const string a2sQuakeJson = """{"kind":"quake","key":"551:2026/11/19 06:41:00|@36.3,139.0","source":"p2p","sources":["p2p"],"receivedAt":"2026-11-19T06:42:05.000Z","updatedAt":"2026-11-19T06:42:05.000Z","telegramId":"q1","time":"2026/11/19 06:41:00","announcedTime":"2026/11/19 06:42:00","originTime":null,"hypocenter":"群馬県南部","magnitude":4.8,"depthKm":40,"maxScale":40,"tsunamiKind":"None","tsunamiText":null,"foreign":false,"issueType":"DetailScale","issueCorrect":"None","lat":36.3,"lon":139.0,"topPoint":"高崎市高松町","topPointIsArea":false,"prefScales":[{"pref":"群馬県","scale":40},{"pref":"埼玉県","scale":30}],"points":[{"pref":"群馬県","name":"高崎市高松町","scale":40,"isArea":false},{"pref":"埼玉県","name":"さいたま市大宮区天沼町","scale":30,"isArea":false}]}""";
    const string a2sTsunamiJson = """{"kind":"tsunami","key":"552:synthetic-552-001","source":"p2p","sources":["p2p"],"receivedAt":"2026-11-26T00:01:05.000Z","updatedAt":"2026-11-26T00:01:05.000Z","time":"2026/11/26 09:01:00","cancelled":false,"grade":"Warning","areas":[{"name":"宮城県沿岸","grade":"Warning","maxHeightLabel":"3m","maxHeightValue":3,"arrivalLabel":"09:30","firstHeightCondition":null},{"name":"福島県沿岸","grade":"Watch","maxHeightLabel":"1m","maxHeightValue":1,"arrivalLabel":null,"firstHeightCondition":"第1波の到達を確認"}]}""";
    string WarnJson(string areaCode, string areaName, string warningsInner, bool released = false)
        => "{\"kind\":\"warning\",\"key\":\"warning:100000:" + areaCode
            + "\",\"updatedAt\":\"2026-11-17T02:00:00.000Z\",\"officeCode\":\"100000\",\"areaCode\":\""
            + areaCode + "\",\"areaName\":\"" + areaName
            + "\",\"time\":\"2026/11/17 11:00:00\",\"released\":" + (released ? "true" : "false")
            + ",\"warnings\":[" + warningsInner + "]}";
    string TcJson(string linesInner)
        => "{\"kind\":\"typhoon\",\"key\":\"typhoon:T2621\",\"updatedAt\":\"2026-11-17T02:00:00.000Z\",\"lines\":["
            + linesInner + "]}";
    var wnEv = Data.ParseA2sEvent(JsonNode.Parse(
        WarnJson("100010", "南部", "{\"code\":\"14\",\"name\":\"雷注意報\",\"status\":\"発表\",\"severity\":2}")));
    var tcEv = Data.ParseA2sEvent(JsonNode.Parse(TcJson("\"・台風第21号\"")));

    var a2sNow = Data.NowInTokyo();
    string a2sOrigin = Fmt(a2sNow.AddSeconds(-30));
    string a2sAnnounced = Fmt(a2sNow.AddSeconds(-20));
    string a2sArrival = Fmt(a2sNow.AddSeconds(40));
    const string a2sEewTemplate = """{"kind":"eew","key":"eew-ORIGIN@36.0,139.0","baseKey":"eew-ORIGIN@36.0,139.0","source":"wolfx-ws","sources":["wolfx-ws"],"receivedAt":"2026-11-26T00:00:10.000Z","updatedAt":"2026-11-26T00:00:20.000Z","time":"ANNOUNCED","originTime":"ORIGIN","cancel":false,"isWarn":true,"isFinal":true,"serial":3,"eventId":"20261126000123","isAssumption":false,"hypocenter":"群馬県南部","estScale":45,"estMagnitude":5.2,"prefs":["群馬県","埼玉県"],"lat":36.0,"lon":139.0,"depthKm":10,"areaArrivals":[{"pref":"群馬県","arrivalTime":"ARRIVAL"}],"areaScales":[{"pref":"群馬県","name":"群馬県南部","scale":45,"scaleTo":50,"lgFrom":2,"lgTo":3},{"pref":"埼玉県","name":"埼玉県南部","scale":40,"scaleTo":99}],"lgForecast":{"from":2,"to":3}}""";
    string a2sEewJson = a2sEewTemplate.Replace("ORIGIN", a2sOrigin)
        .Replace("ANNOUNCED", a2sAnnounced).Replace("ARRIVAL", a2sArrival);

    try
    {
        // 設定式の有効化
        Data.A2sEnabled = false;
        Data.A2sBaseUrl = "";
        Data.A2sToken = "";
        Data.ClearA2sState();
        Check(!Data.A2sConfigured, "a2s disabled by default");
        Data.A2sBaseUrl = "https://a2s.example.test";
        Data.A2sToken = "test-token";
        Check(!Data.A2sConfigured, "a2s not configured while disabled");
        Data.A2sEnabled = true;
        Check(Data.A2sConfigured, "a2s configured with url and token");
        Data.A2sToken = "";
        Check(!Data.A2sConfigured, "a2s not configured without token");
        Data.A2sToken = "test-token";

        // 検証
        Check(Data.ParseA2sEvent(null) is null, "a2s parse null");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"quake"}""")) is null, "a2s parse missing key");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"unknown","key":"x"}""")) is null, "a2s parse unknown kind");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"quake","key":"k","time":"2026/11/19 06:41:00","hypocenter":"x","maxScale":40}""")) is null,
            "a2s parse quake missing points");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"eew","key":"k","originTime":"2026/11/19 06:41:00","estScale":40,"isWarn":true,"cancel":false}""")) is null,
            "a2s parse eew missing baseKey");
        var a2sMixed = Data.ParseA2sEvents(JsonNode.Parse("{\"events\":[" + a2sQuakeJson + ",{\"kind\":\"bad\"}," + a2sTsunamiJson + "]}"));
        Check(a2sMixed.Count == 2 && a2sMixed[0].Kind == "quake" && a2sMixed[1].Kind == "tsunami",
            "a2s parse events filters invalid");

        // 地震の変換
        var a2sQuakeEv = Data.ParseA2sEvent(JsonNode.Parse(a2sQuakeJson));
        Check(a2sQuakeEv is not null && a2sQuakeEv.Key == "551:2026/11/19 06:41:00|@36.3,139.0", "a2s quake envelope");
        var a2sQuake = Data.A2sQuakeToQuake(a2sQuakeEv!);
        Check(a2sQuake is not null && a2sQuake.Place == "群馬県南部" && a2sQuake.MaxScale == 40
            && a2sQuake.Time == "2026/11/19 06:41:00", "a2s quake converted");
        Check(a2sQuake!.Detail.Contains("M4.8") && a2sQuake.Detail.Contains("深さ約40km")
            && a2sQuake.Detail.Contains("群馬県内の最大震度 4"), "a2s quake detail");
        // 🕐 発表時刻 (段階 2): announcedTime が詳細に併記される
        Check(a2sQuake.Detail.Contains("発表: 11/19 06:42"), "a2s quake detail shows announced time");
        Check(Data.QuakeCandidates(new List<Quake> { a2sQuake })[0].Id == "quake:2026/11/19 06:41:00:群馬県南部",
            "a2s quake notify id");
        // 📳 長周期地震動の観測情報 (lg) が無い地震では出ない
        Check(!a2sQuake.Detail.Contains("長周期"), "a2s quake without lg has no lg text");
        var a2sQuakeLg = JsonNode.Parse(a2sQuakeJson)!;
        a2sQuakeLg["lg"] = JsonNode.Parse("""{"maxLgInt":3,"category":1,"areas":[{"pref":"群馬県","name":"群馬県南部","maxLgInt":3},{"pref":"埼玉県","name":"埼玉県南部","maxLgInt":2}],"stations":[{"name":"高崎","lgInt":3}]}""");
        var a2sQuakeLgConverted = Data.A2sQuakeToQuake(Data.ParseA2sEvent(a2sQuakeLg)!)!;
        Check(a2sQuakeLgConverted.Detail.Contains("最大長周期地震動 階級3"), "a2s quake lg max in detail");
        Check(a2sQuakeLgConverted.Detail.Contains("各地の長周期地震動: 群馬県南部 階級3 / 埼玉県南部 階級2"),
            "a2s quake lg areas in detail");
        var a2sQuakeLgNull = JsonNode.Parse(a2sQuakeJson)!;
        a2sQuakeLgNull["lg"] = null;
        Check(!Data.A2sQuakeToQuake(Data.ParseA2sEvent(a2sQuakeLgNull)!)!.Detail.Contains("長周期"),
            "a2s quake null lg is unknown");
        var a2sDepthNull = JsonNode.Parse(a2sQuakeJson)!;
        a2sDepthNull["depthKm"] = null;
        Check(Data.A2sQuakeToQuake(Data.ParseA2sEvent(a2sDepthNull)!)!.Detail.Contains("深さ不明"),
            "a2s quake depth null is unknown");
        var a2sDepth0 = JsonNode.Parse(a2sQuakeJson)!;
        a2sDepth0["depthKm"] = 0;
        Check(Data.A2sQuakeToQuake(Data.ParseA2sEvent(a2sDepth0)!)!.Detail.Contains("深さごく浅い"),
            "a2s quake depth zero is shallow");
        var a2sForeign = JsonNode.Parse(a2sQuakeJson)!;
        a2sForeign["foreign"] = true;
        a2sForeign["originTime"] = "2026/11/19 06:35:00";
        a2sForeign["time"] = "2026/11/19 06:50:00";
        a2sForeign["tsunamiText"] = "太平洋の広域に津波発生の可能性があります";
        a2sForeign["sources"] = new JsonArray("usgs", "p2p");
        var a2sForeignQuake = Data.A2sQuakeToQuake(Data.ParseA2sEvent(a2sForeign)!);
        Check(a2sForeignQuake is not null && a2sForeignQuake.Time == "2026/11/19 06:35:00",
            "a2s foreign quake uses originTime");
        Check(a2sForeignQuake!.Detail.Contains("太平洋の広域に津波発生の可能性があります"),
            "a2s foreign quake tsunamiText shown");
        // 📡 出典行 (段階 5 追補 G-2): A.A.S の sources が変換を
        // 通って出典行まで届く
        Check(a2sForeignQuake.Detail.Contains("出典: アメリカ地質調査所（USGS）・気象庁｜A.A.S 編集電文"),
            "a2s foreign quake attribution from sources");

        // EEW の変換
        var a2sEewEv = Data.ParseA2sEvent(JsonNode.Parse(a2sEewJson));
        var a2sEew = Data.A2sEewToInfo(a2sEewEv!);
        Check(a2sEew is not null && a2sEew.IsWarn && !a2sEew.IsCancel && a2sEew.Serial == 3
            && a2sEew.EventId == "20261126000123", "a2s eew converted flags");
        Check(a2sEew!.IsFinal, "a2s eew isFinal taken");
        Check(Data.EewBaseBody(a2sEew).Contains("（最終報）"), "a2s eew final label in body");
        Check(a2sEew.EstMaxScale == 45 && Math.Abs(a2sEew.Mag - 5.2) < 1e-9 && a2sEew.Depth == 10,
            "a2s eew converted estimates");
        Check(a2sEew.Areas.Count == 2 && a2sEew.Areas[0].ScaleFrom == 45 && a2sEew.Areas[0].ScaleTo == 50
            && a2sEew.Areas[0].ArrivalTime is not null && a2sEew.Areas[1].ScaleTo == 99,
            "a2s eew areas with arrivals and scaleTo");
        // 📳 予想長周期地震動階級 (DMDSS 由来): イベント最大と区域別を
        // 震度とは別の素の整数のまま保持・表示する
        Check(a2sEew.LgForecast is { } a2sLgf && a2sLgf.From == 2 && a2sLgf.To == 3,
            "a2s eew lgForecast parsed");
        Check(a2sEew.Areas[0].LgFrom == 2 && a2sEew.Areas[0].LgTo == 3
            && a2sEew.Areas[1].LgFrom is null && a2sEew.Areas[1].LgTo is null,
            "a2s eew area lg parsed, absent stays null");
        Check(Data.EewBaseBody(a2sEew).Contains("予想長周期地震動: 階級2〜3"), "a2s eew lg in body");
        Check(Data.EewRegionalEstimateText(a2sEew.Areas)
            .Contains("群馬県南部 震度5弱〜5強（長周期 階級2〜3）"), "a2s eew area lg in regional text");
        Check(!Data.EewRegionalEstimateText(a2sEew.Areas).Contains("埼玉県南部 震度4程度以上（長周期"),
            "a2s eew area without lg has no lg suffix");
        var a2sEewNoLg = JsonNode.Parse(a2sEewJson)!;
        a2sEewNoLg.AsObject().Remove("lgForecast");
        var a2sEewNoLgInfo = Data.A2sEewToInfo(Data.ParseA2sEvent(a2sEewNoLg)!)!;
        Check(a2sEewNoLgInfo.LgForecast is null
            && !Data.EewBaseBody(a2sEewNoLgInfo).Contains("長周期"), "a2s eew without lgForecast");
        var a2sEewNullLg = JsonNode.Parse(a2sEewJson)!;
        a2sEewNullLg["lgForecast"] = null;
        Check(Data.A2sEewToInfo(Data.ParseA2sEvent(a2sEewNullLg)!)!.LgForecast is null,
            "a2s eew null lgForecast is unknown");
        Check(Data.EewIdentityKey(a2sEew) == "eew-" + a2sOrigin + "@36.0,139.0",
            "a2s eew identity key matches baseKey");
        var a2sLocalArea = Data.SelectEewArea(a2sEew, Data.Takasaki);
        Check(a2sLocalArea is not null && a2sLocalArea.Name == "群馬県南部" && a2sLocalArea.ScaleFrom == 45,
            "a2s eew local forecast derived");
        var a2sLocalArrival = Data.EewArrival(a2sEew, Data.Takasaki);
        Check(a2sLocalArrival is not null && !a2sLocalArrival.Value.Estimated
            && Math.Abs((a2sLocalArrival.Value.Arrival - a2sNow).TotalSeconds - 40) < 3,
            "a2s eew local arrival derived");
        var a2sEewCancelNode = JsonNode.Parse(a2sEewJson)!;
        a2sEewCancelNode["cancel"] = true;
        Check(Data.A2sEewToInfo(Data.ParseA2sEvent(a2sEewCancelNode)!)!.IsCancel, "a2s eew cancel");

        // 津波の変換
        var a2sTsunamiEv = Data.ParseA2sEvent(JsonNode.Parse(a2sTsunamiJson));
        var a2sTsunamiSec = Data.A2sTsunamiSection(a2sTsunamiEv!);
        Check(a2sTsunamiSec is not null && a2sTsunamiSec.Level == "danger"
            && a2sTsunamiSec.Body.Contains("津波警報") && a2sTsunamiSec.Body.Contains("宮城県沿岸")
            && a2sTsunamiSec.Body.Contains("予想 3m") && a2sTsunamiSec.Body.Contains("第1波到達予想 09:30")
            && a2sTsunamiSec.Body.Contains("第1波の到達を確認"), "a2s tsunami section");
        var a2sTsunamiCand = Data.A2sTsunamiCandidate(a2sTsunamiEv!);
        Check(a2sTsunamiCand is not null && a2sTsunamiCand.Id == "tsunami:synthetic-552-001",
            "a2s tsunami notify id");
        var a2sTsunamiVal = JsonNode.Parse(a2sTsunamiJson)!;
        ((JsonArray)a2sTsunamiVal["areas"]!)[0]!["maxHeightLabel"] = null;
        Check(Data.A2sTsunamiSection(Data.ParseA2sEvent(a2sTsunamiVal)!)!.Body.Contains("予想 3m"),
            "a2s tsunami maxHeightValue fallback label");
        // 🌊 観測値 (沿岸 VTSE51 / 沖合 VTSE52): 地点・高さ・観測時刻を
        // 出し、沖合はその旨を明示する。数値化できない高さは原文ラベル
        Check(!a2sTsunamiSec!.Body.Contains("観測値:"), "a2s tsunami without observations has none");
        var a2sTsunamiObs = JsonNode.Parse(a2sTsunamiJson)!;
        a2sTsunamiObs["observations"] = JsonNode.Parse("""[{"station":"石巻","observedAt":"2026/11/26 09:25","height":0.5,"heightLabel":"0.5m","offshore":false},{"station":"沖合GPS波浪計","observedAt":"2026/11/26 09:20","height":null,"heightLabel":"微弱","offshore":true}]""");
        var a2sTsunamiObsSec = Data.A2sTsunamiSection(Data.ParseA2sEvent(a2sTsunamiObs)!)!;
        Check(a2sTsunamiObsSec.Body.Contains("観測値:")
            && a2sTsunamiObsSec.Body.Contains("石巻（沿岸）: 0.5m / 2026/11/26 09:25")
            && a2sTsunamiObsSec.Body.Contains("沖合GPS波浪計（沖合）: 微弱 / 2026/11/26 09:20"),
            "a2s tsunami observations in section");
        // 観測情報だけ (予報区域なし) のイベントも落とさず表示・通知する
        var a2sTsunamiObsOnly = JsonNode.Parse(a2sTsunamiJson)!;
        ((JsonArray)a2sTsunamiObsOnly["areas"]!).Clear();
        a2sTsunamiObsOnly["observations"] = JsonNode.Parse("""[{"station":"石巻","observedAt":"2026/11/26 09:25","height":0.5,"heightLabel":"0.5m","offshore":false}]""");
        var a2sTsunamiObsOnlyEv = Data.ParseA2sEvent(a2sTsunamiObsOnly)!;
        Check(Data.A2sTsunamiSection(a2sTsunamiObsOnlyEv)!.Body.Contains("石巻（沿岸）: 0.5m"),
            "a2s tsunami observation-only section");
        Check(Data.A2sTsunamiCandidate(a2sTsunamiObsOnlyEv) is not null,
            "a2s tsunami observation-only candidate");

        // 無効時の不変
        Data.A2sEnabled = false;
        Data.ClearA2sState();
        Check(Data.NoteA2sEvent(a2sQuakeEv!, replay: false) == Data.A2sAcceptResult.Duplicate,
            "a2s note ignored while disabled");
        Check(Data.A2sQuakesSnapshot().Count == 0, "a2s no state while disabled");
        Check((await Data.QuakeItemsAsync(10)).Count == 0, "quake items empty while disabled");
        Check(await Data.EewInfoAsync() is null, "eew info empty while disabled");
        Check((await Data.TsunamiSectionAsync()).Level == "ok", "tsunami none while disabled");
        Check(Data.A2sCurrentTsunamiCandidate() is null && Data.A2sCurrentTsunamiSection() is null,
            "a2s tsunami empty while disabled");
        Check(Data.NoteA2sEvent(wnEv!, replay: false) == Data.A2sAcceptResult.Duplicate,
            "a2s warning note ignored while disabled");
        Check(Data.A2sWarningInfoFor("100000", "100010").Names.Count == 0,
            "a2s warning empty while disabled");
        Check(await Data.TyphoonSectionAsync() is null, "typhoon none while disabled");
        Check((await Data.FetchA2sEventsAsync()).Count == 0, "a2s rest empty while not configured");
        Data.A2sEnabled = true;

        // 重複判定 (key + updatedAt)
        Data.ClearA2sState();
        Check(Data.NoteA2sEvent(a2sQuakeEv!, replay: false) == Data.A2sAcceptResult.New, "a2s note new");
        Check(Data.NoteA2sEvent(a2sQuakeEv!, replay: false) == Data.A2sAcceptResult.Duplicate, "a2s note duplicate");
        var a2sQuakeUpd = JsonNode.Parse(a2sQuakeJson)!;
        a2sQuakeUpd["updatedAt"] = "2026-11-19T06:43:05.000Z";
        a2sQuakeUpd["maxScale"] = 45;
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(a2sQuakeUpd)!, replay: false) == Data.A2sAcceptResult.Updated,
            "a2s note updated");
        Check(Data.A2sQuakesSnapshot().Count == 1 && Data.A2sQuakesSnapshot()[0].MaxScale == 45,
            "a2s quake state updated in place");
        var a2sQuakeStale = JsonNode.Parse(a2sQuakeJson)!;
        a2sQuakeStale["updatedAt"] = "2026-11-19T06:42:30.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(a2sQuakeStale)!, replay: false) == Data.A2sAcceptResult.Duplicate,
            "a2s note stale updatedAt duplicate");
        var a2sQuake2 = JsonNode.Parse(a2sQuakeJson)!;
        a2sQuake2["key"] = "551:2026/11/19 07:41:00|@36.3,139.0";
        a2sQuake2["time"] = "2026/11/19 07:41:00";
        a2sQuake2["updatedAt"] = "2026-11-19T07:42:05.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(a2sQuake2)!, replay: false) == Data.A2sAcceptResult.New,
            "a2s note second quake");
        var a2sItems = await Data.QuakeItemsAsync(10);
        Check(a2sItems.Count == 2 && a2sItems[0].Time == "2026/11/19 07:41:00",
            "quake items from a2s sorted desc");
        Check((await Data.QuakeItemsAsync(1)).Count == 1, "quake items respects limit");

        // EEW は保持分だけから返る (鮮度切れは返らない)
        Data.ClearA2sState();
        Check(Data.NoteA2sEvent(a2sEewEv!, replay: false) == Data.A2sAcceptResult.New, "a2s note eew");
        var a2sInfoAsync = await Data.EewInfoAsync();
        Check(a2sInfoAsync is not null && a2sInfoAsync.Serial == 3, "eew info from a2s state");
        var a2sSecAsync = await Data.EewSectionAsync();
        Check(a2sSecAsync is not null && a2sSecAsync.Title == "🚨 緊急地震速報（警報）", "eew section from a2s state");
        string a2sOldOrigin = Fmt(a2sNow.AddMinutes(-20));
        string a2sOldAnnounced = Fmt(a2sNow.AddMinutes(-19));
        var a2sOldEew = JsonNode.Parse(a2sEewJson)!;
        a2sOldEew["key"] = "eew-old";
        a2sOldEew["baseKey"] = "eew-old";
        a2sOldEew["originTime"] = a2sOldOrigin;
        a2sOldEew["time"] = a2sOldAnnounced;
        a2sOldEew["updatedAt"] = "2026-11-26T00:02:20.000Z";
        Data.ClearA2sState();
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(a2sOldEew)!, replay: false) == Data.A2sAcceptResult.New,
            "a2s note old eew");
        Data.A2sHttpGetOverride = (url, token) => Task.FromResult("{\"events\":[]}");
        Check(await Data.EewInfoAsync() is null, "eew info expired not returned");
        Data.A2sHttpGetOverride = null;

        // 津波は保持分だけから返る
        Check(Data.NoteA2sEvent(a2sTsunamiEv!, replay: false) == Data.A2sAcceptResult.New, "a2s note tsunami");
        Check((await Data.TsunamiSectionAsync()).Body.Contains("宮城県沿岸"), "tsunami section from a2s state");
        Check(Data.A2sCurrentTsunamiCandidate()?.Id == "tsunami:synthetic-552-001", "a2s tsunami candidate held");

        // 警報は区域コードで照合する
        Data.ClearA2sState();
        Check(Data.NoteA2sEvent(wnEv!, replay: false) == Data.A2sAcceptResult.New, "a2s note warning");
        var wnOther = JsonNode.Parse(WarnJson("100020", "北部",
            "{\"code\":\"06\",\"name\":\"大雪警報\",\"status\":\"発表\",\"severity\":3}"))!;
        wnOther["updatedAt"] = "2026-11-17T02:01:00.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(wnOther)!, replay: false) == Data.A2sAcceptResult.New,
            "a2s note warning other area");
        var wnHeld = Data.A2sWarningInfoFor("100000", "100010");
        Check(wnHeld.Names.Contains("雷注意報") && !wnHeld.Names.Contains("大雪警報"),
            "a2s warning matched by area code");
        Check(Data.A2sWarningInfoFor("100000", "100030").Names.Count == 0, "a2s warning unmatched code empty");
        Check(Data.A2sWarningInfoFor("110000", "100010").Names.Count == 0, "a2s warning other office empty");
        var wnWide = Data.A2sWarningInfoFor("100000", "");
        Check(wnWide.Names.Contains("大雪警報") && wnWide.Names.Contains("雷注意報"),
            "a2s warning prefecture-wide when code empty");
        Check(Data.WarningCandidate(Data.Takasaki, wnHeld)?.Grade == "advisory",
            "a2s warning candidate grade advisory for severity 2");
        var wnRel = JsonNode.Parse(WarnJson("100010", "南部", "", released: true))!;
        wnRel["updatedAt"] = "2026-11-17T03:00:00.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(wnRel)!, replay: false) == Data.A2sAcceptResult.Updated,
            "a2s note warning released");
        Check(Data.A2sWarningInfoFor("100000", "100010").Names.Count == 0, "a2s warning released removed");
        Check(Data.A2sWarningInfoFor("100000", "100020").Names.Contains("大雪警報"),
            "a2s warning release keeps other areas");

        // 台風とスナップショット間引き
        Check(Data.NoteA2sEvent(tcEv!, replay: false) == Data.A2sAcceptResult.New, "a2s note typhoon");
        var tcSec = await Data.TyphoonSectionAsync();
        Check(tcSec is not null && tcSec.Body.Contains("台風第21号"), "typhoon section from a2s state");
        Check(Data.A2sEventsUrl(null, "warning").Contains("limit=700")
            && Data.A2sEventsUrl(null, "warning").Contains("kind=warning"),
            "a2s warning events url kind and limit");
        Data.A2sHttpGetOverride = (url, token) => Task.FromResult("{\"events\":[]}");
        try
        {
            await Data.A2sSyncAsync(kind: "typhoon");
            Check(Data.A2sTyphoonsSnapshot().Count == 0, "a2s snapshot prune removes stale typhoon");
            Check(await Data.TyphoonSectionAsync() is null, "typhoon section gone after prune");
            await Data.A2sSyncAsync(kind: "warning");
            Check(Data.A2sWarningInfoFor("100000", "").Names.Count == 0, "a2s snapshot prune removes stale warnings");
        }
        finally { Data.A2sHttpGetOverride = null; }

        // REST: URL・トークン・初期同期 (再生扱い)・履歴回収
        Data.ClearA2sState();
        Data.A2sBaseUrl = "https://a2s.example.test/";
        Check(Data.A2sEventsUrl() == "https://a2s.example.test/v1/events?limit=100", "a2s events url");
        Check(Data.A2sEventsUrl("2026-11-26T00:00:00.000Z").Contains("&since=2026-11-26T00%3A00%3A00.000Z"),
            "a2s events url since encoded");
        string? a2sCapturedToken = null;
        Data.A2sHttpGetOverride = (url, token) =>
        {
            a2sCapturedToken = token;
            return Task.FromResult("{\"events\":[" + a2sQuakeJson + ",{\"kind\":\"bad\"}]}");
        };
        var a2sFetched = await Data.FetchA2sEventsAsync();
        Check(a2sFetched.Count == 1 && a2sCapturedToken == "test-token", "a2s rest fetch with token");
        int a2sSynced = await Data.A2sSyncAsync();
        Check(a2sSynced == 1 && Data.IsA2sReplaySuppressed("quake:2026/11/19 06:41:00:群馬県南部"),
            "a2s sync notes as replay");
        Data.ClearA2sState();
        var a2sHistory = await Data.QuakeItemsAsync(10);
        Check(a2sHistory.Count == 1 && a2sHistory[0].Place == "群馬県南部", "quake items recover history via rest");
        Data.A2sHttpGetOverride = null;

        // 再生は通知にならない。実況の続報 (震度上昇) は通知候補に現れる
        Data.ClearA2sState();
        Check(Data.NoteA2sEvent(a2sEewEv!, replay: true) == Data.A2sAcceptResult.New, "a2s note replay eew");
        var a2sReplayCandId = Data.EewCandidate(a2sEew!, new[] { Data.Takasaki }, Data.NowInTokyo())!.Id;
        Check(Data.IsA2sReplaySuppressed(a2sReplayCandId), "a2s replay candidate suppressed");
        try
        {
            Data.FetchCoreOverride = (url, acceptJson) => Task.FromException<string>(new HttpRequestException("all down"));
            Data.A2sHttpGetOverride = (url, token) => Task.FromException<string>(new HttpRequestException("a2s down"));
            Data.ClearResponseCache();
            var a2sCands1 = await Data.FetchNotifyCandidatesAsync();
            Check(!a2sCands1.Exists(c => c.Kind == "eew"), "a2s replay eew not in notify candidates");
            var a2sEewUpd = JsonNode.Parse(a2sEewJson)!;
            a2sEewUpd["updatedAt"] = "2026-11-26T00:01:20.000Z";
            a2sEewUpd["serial"] = 4;
            a2sEewUpd["estScale"] = 50;
            Check(Data.NoteA2sEvent(Data.ParseA2sEvent(a2sEewUpd)!, replay: false) == Data.A2sAcceptResult.Updated,
                "a2s note live eew update");
            Data.ClearResponseCache();
            var a2sCands2 = await Data.FetchNotifyCandidatesAsync();
            Check(a2sCands2.Exists(c => c.Kind == "eew" && c.MaxScale == 50),
                "a2s live eew update in notify candidates");
        }
        finally
        {
            Data.FetchCoreOverride = null;
            Data.A2sHttpGetOverride = null;
            Data.ClearResponseCache();
        }

        // ----------------------------------------
        // 📢 汎用種別 (段階 4 + 対象拡大): 13種別の検証・変換・色・時刻・出典
        // ----------------------------------------
        const string floodJson = """{"kind":"flood","key":"flood:熊本地方気象台:白川:白川下流","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","office":"熊本地方気象台 熊本河川国道事務所","river":"白川","rivers":["白川"],"area":"白川下流","category":"氾濫危険情報","categoryCode":"40","severity":4,"cancelled":false,"reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","title":"白川氾濫危険情報","headline":"白川の代継橋水位観測所では、氾濫危険水位に到達しました","text":"今後の洪水予報に注意してください","stations":[{"name":"代継橋","waterLevel":"3.21","condition":"上昇"}]}""";
        const string sedimentJson = """{"kind":"sediment","key":"sediment:石川県:輪島市","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","prefName":"石川県","cityName":"輪島市","cityCode":"1720400","reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","headline":"輪島市に土砂災害警戒情報が発表されました","released":false}""";
        const string tornadoJson = """{"kind":"tornado","key":"tornado:水戸地方気象台:2026-11-26T10:00:00+09:00","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","office":"水戸地方気象台","areas":["茨城県南部"],"reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","validUntil":"2026-11-26T11:10:00+09:00","headline":"茨城県南部で竜巻などの激しい突風が発生しやすい気象状況になっています","text":"空の様子に注意してください","witnessed":true}""";
        const string recordRainJson = """{"kind":"record-rain","key":"record-rain:金沢地方気象台:2026-11-26T10:00:00+09:00","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","office":"金沢地方気象台","areas":["石川県能登"],"station":"珠洲市付近","rainfallMm":110,"rainfallLabel":"約110ミリ","rainfallType":"analysis","reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","headline":"石川県で記録的短時間大雨情報が発表されました","text":"災害の発生につながるおそれがあります"}""";
        const string linearRainJson = """{"kind":"linear-rain","key":"linear-rain:福岡管区気象台:2026-11-26T10:00:00+09:00","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","office":"福岡管区気象台","title":"顕著な大雨に関する福岡県気象情報","areas":["福岡県"],"reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","headline":"福岡県では、線状降水帯が発生しています","text":"命に危険が及ぶ災害が起こる可能性が急激に高まっています"}""";
        const string volcanoJson = """{"kind":"volcano","key":"volcano:桜島:噴火速報:2026-11-26T10:00:00+09:00","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","volcanoName":"桜島","volcanoCode":"506","lat":31.59,"lon":130.65,"category":"噴火速報","level":null,"levelName":null,"areas":["鹿児島市"],"reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","title":"噴火速報","headline":"桜島で噴火が発生しました","text":"今後の情報に注意してください","plume":null,"eruption":{"time":"2026-11-26T09:58:00+09:00","craterName":"南岳山頂火口"},"ashfall":null}""";
        const string riverJson = """{"kind":"river","key":"river:level:0860130000000","source":"kawabou","sources":["kawabou"],"receivedAt":"2026-11-26T02:20:05.000Z","updatedAt":"2026-11-26T02:20:05.000Z","metric":"level","stationCode":"0860130000000","stationName":"代継橋","riverName":"白川","systemName":"白川水系","lat":null,"lon":null,"value":3.2,"rain10m":null,"observedAt":"2026/11/26 11:20","time":"2026/11/26 11:20","levelState":"氾濫危険水位超過","stateSeverity":4,"thresholds":{"standby":1.5,"caution":2.0,"refuge":2.5,"danger":3.0,"flood":3.5}}""";
        const string riverEmptyJson = """{"kind":"river","key":"river:level:0860140000000","source":"kawabou","sources":["kawabou"],"receivedAt":"2026-11-26T02:20:05.000Z","updatedAt":"2026-11-26T02:20:05.000Z","metric":"level","stationCode":"0860140000000","stationName":"子飼橋","riverName":"白川","systemName":"白川水系","lat":null,"lon":null,"value":null,"rain10m":null,"observedAt":"2026/11/26 11:20","time":"2026/11/26 11:20","levelState":"欠測","stateSeverity":-1,"thresholds":{"standby":null,"caution":null,"refuge":null,"danger":null,"flood":null}}""";
        const string damJson = """{"kind":"dam","key":"dam:0860150000000","source":"kawabou","sources":["kawabou"],"receivedAt":"2026-11-26T02:10:05.000Z","updatedAt":"2026-11-26T02:10:05.000Z","damCode":"0860150000000","name":"立野ダム","riverName":"白川","systemName":"白川水系","lat":null,"lon":null,"storageLevel":152.3,"storageRate":55.5,"inflow":12.0,"outflow":8.5,"discharging":true,"observedAt":"2026/11/26 11:10","time":"2026/11/26 11:10"}""";
        const string damEmptyJson = """{"kind":"dam","key":"dam:0860160000000","source":"kawabou","sources":["kawabou"],"receivedAt":"2026-11-26T02:10:05.000Z","updatedAt":"2026-11-26T02:10:05.000Z","damCode":"0860160000000","name":"緑川ダム","riverName":"緑川","systemName":"緑川水系","lat":null,"lon":null,"storageLevel":null,"storageRate":null,"inflow":null,"outflow":null,"discharging":false,"observedAt":"2026/11/26 11:10","time":"2026/11/26 11:10"}""";
        const string heatJson = """{"kind":"heat","key":"heat:430000","source":"wbgt","sources":["wbgt"],"receivedAt":"2026-08-15T00:00:05.000Z","updatedAt":"2026-08-15T00:00:05.000Z","areaCode":"430000","areaName":"熊本県","prefName":"熊本県","level":2,"levelName":"熱中症特別警戒アラート","target1":{"date":"2026/08/15","flag":2},"target2":{"date":"2026/08/16","flag":0},"maxWbgt":33.5,"maxWbgtStation":"熊本","stations":[{"name":"熊本","wbgt":33.5}],"reportDate":"2026/08/15","reportTime":"14:00","reportDatetime":"2026-08-15T14:00:00+09:00","time":"2026-08-15T14:00:00+09:00","released":false}""";
        string EvacJson(int districts, int? maxLevel, bool official, string status = "issued")
        {
            var ds = new List<string>();
            for (int i = 1; i <= districts; i++)
                ds.Add($"{{\"name\":\"地区{i}\",\"category\":\"避難指示\",\"level\":4,\"status\":\"issued\",\"issuedAt\":\"2026/11/26 10:00\",\"households\":100,\"people\":200}}");
            return "{\"kind\":\"evacuation\",\"key\":\"evacuation:12:市原市\",\"source\":\""
                + (official ? "evac-portal" : "evac-yahoo") + "\",\"sources\":[\""
                + (official ? "evac-portal" : "evac-yahoo")
                + "\"],\"receivedAt\":\"2026-11-26T01:00:05.000Z\",\"updatedAt\":\"2026-11-26T01:00:05.000Z\",\"prefCode\":\"12\",\"prefName\":\"千葉県\",\"cityCode\":\"12219\",\"cityName\":\"市原市\",\"status\":\""
                + status + "\",\"maxLevel\":" + (maxLevel?.ToString() ?? "null")
                + ",\"headline\":\"令和8年台風第25号\",\"announcedAt\":\"2026/11/26 10:00\",\"time\":\"2026/11/26 10:00\",\"districts\":["
                + string.Join(",", ds)
                + "],\"totalHouseholds\":1200,\"totalPeople\":2400,\"official\":"
                + (official ? "true" : "false") + ",\"sourceUrl\":\"https://example.test/evac\"}";
        }
        const string quakeAdvisoryJson = """{"kind":"quake-advisory","key":"quake-advisory:気象庁:2026-11-26T10:00:00+09:00","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","category":"nankai-temporary","keyword":"巨大地震注意","office":"気象庁","title":"南海トラフ地震臨時情報（巨大地震注意）","headline":"南海トラフ地震臨時情報（巨大地震注意）が発表されました","text":"今後の政府や自治体などからの情報に注意してください","reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00"}""";
        const string weatherInfoJson = """{"kind":"weather-info","key":"weather-info:福岡管区気象台:2026-11-26T10:00:00+09:00","source":"jma-xml","sources":["jma-xml"],"receivedAt":"2026-11-26T01:00:05.000Z","updatedAt":"2026-11-26T01:00:05.000Z","office":"福岡管区気象台","title":"大雨に関する福岡県気象情報","category":"大雨","areas":["福岡県"],"reportDatetime":"2026-11-26T10:00:00+09:00","time":"2026-11-26T10:00:00+09:00","headline":"福岡県では、大雨が続いています","text":"土砂災害に警戒してください"}""";
        const string powerOutageJson = """{"kind":"power-outage","key":"power-outage:tepco-pg:13","source":"power-outage","sources":["power-outage"],"receivedAt":"2026-11-26T01:05:05.000Z","updatedAt":"2026-11-26T01:05:05.000Z","utilityId":"tepco-pg","utilityName":"東京電力パワーグリッド","prefCode":"13","prefName":"東京都","status":"ongoing","municipalities":[{"name":"世田谷区","households":1200,"householdsLabel":"約1,200軒","lessThan":false,"districts":[{"name":"三軒茶屋","households":300,"householdsLabel":"約300軒","lessThan":false}]},{"name":"目黒区","households":null,"householdsLabel":"","lessThan":false}],"totalHouseholds":1200,"totalHouseholdsLabel":"約1,200軒","reportedAt":"2026-11-26T10:05:00+09:00","time":"2026-11-26T10:05:00+09:00","sourceUrl":"https://example.test/tepco-outage","transition":"occurred"}""";
        string PowerOutageRecoveredJson()
        {
            var node = JsonNode.Parse(powerOutageJson)!;
            node["status"] = "recovered";
            node["municipalities"] = new JsonArray();
            node["totalHouseholds"] = 0;
            node["totalHouseholdsLabel"] = "";
            node.AsObject().Remove("transition");
            return node.ToJsonString();
        }
        const string telecomDocomoJson = """{"kind":"telecom-outage","key":"telecom-outage:docomo:4:20261126","source":"telecom-outage","sources":["telecom-outage"],"receivedAt":"2026-11-26T01:10:05.000Z","updatedAt":"2026-11-26T01:10:05.000Z","carrier":"docomo","carrierName":"NTTドコモ","status":"degraded","areas":[{"name":"東京都","status":"down"},{"name":"神奈川県","status":"degraded"}],"startedAt":"2026-11-26T10:10:00+09:00","endedAt":null,"detail":"一部の地域で通信サービスがご利用しづらい状況が発生しています","reportedAt":null,"time":"2026-11-26T10:10:00+09:00","sourceUrl":"https://www.docomo.ne.jp/info/status/"}""";
        const string telecomRakutenJson = """{"kind":"telecom-outage","key":"telecom-outage:rakuten:12345","source":"telecom-outage","sources":["telecom-outage"],"receivedAt":"2026-11-26T01:12:05.000Z","updatedAt":"2026-11-26T01:12:05.000Z","carrier":"rakuten","carrierName":"楽天モバイル","status":"down","areas":[{"name":"東京都の一部地域"}],"startedAt":"2026-11-26T09:30:00+09:00","endedAt":null,"detail":"一部の地域で音声通話・データ通信がご利用いただけない状況が発生しています","reportedAt":"2026-11-26T10:12:00+09:00","time":"2026-11-26T09:30:00+09:00","sourceUrl":"https://network.mobile.rakuten.co.jp/info/outage/"}""";
        string TelecomRecoveredJson()
        {
            var node = JsonNode.Parse(telecomRakutenJson)!;
            node["status"] = "recovered";
            node["endedAt"] = "2026-11-26T11:45:00+09:00";
            return node.ToJsonString();
        }
        string TelecomManyAreasJson(int count)
        {
            var areas = new List<string>();
            for (int i = 1; i <= count; i++)
                areas.Add($"{{\"name\":\"エリア{i}\",\"status\":\"degraded\"}}");
            var node = JsonNode.Parse(telecomDocomoJson)!;
            node["areas"] = JsonNode.Parse("[" + string.Join(",", areas) + "]");
            return node.ToJsonString();
        }
        // 🛣️ 道路規制情報のフィクスチャは aegis-lib-road-closure の
        // 実フィクスチャ (MLIT 一覧・NEXCO東日本 RSS の実データ) が正
        const string roadClosureMlitJson = """{"kind":"road-closure","key":"road-closure:国土交通省:国道16号:町田市相原町７２２番地先～町田市相原町７２０番地先間","source":"mlit-road","sources":["mlit-road"],"receivedAt":"2026-11-26T02:00:00.000Z","updatedAt":"2026-11-26T02:00:00.000Z","provider":"mlit","administrator":"国土交通省","roadName":"国道16号","routeCode":null,"direction":null,"section":"町田市相原町７２２番地先～町田市相原町７２０番地先間","sectionStart":"町田市相原町７２２番地先","sectionEnd":"町田市相原町７２０番地先間","category":"planned-work","causeText":"水道工事","status":"active","startedAt":"2026-11-16T00:00:00+09:00","liftPlannedAt":"2027-01-25T00:00:00+09:00","announcedAt":null,"prefecture":"東京都","roadClass":"national","winter":false,"lengthKm":0.04,"note":"2026/12/03 09:00～18:00","title":"国道16号 町田市相原町７２２番地先～町田市相原町７２０番地先間 通行止（水道工事）","time":"2026-11-16T00:00:00+09:00","sourceUrl":"https://www.road-info-prvs.mlit.go.jp/roadinfo/pc/pcTukokiseiList_83_1.html"}""";
        const string roadClosureRssJson = """{"kind":"road-closure","key":"road-closure:NEXCO東日本:道央自動車道:長万部IC～豊浦IC","source":"mlit-road","sources":["mlit-road"],"receivedAt":"2026-12-02T08:30:00.000Z","updatedAt":"2026-12-02T08:30:00.000Z","provider":"nexco-east-rss","administrator":"NEXCO東日本","roadName":"道央自動車道","routeCode":"E5","direction":"両方向","section":"長万部IC～豊浦IC","sectionStart":"長万部IC","sectionEnd":"豊浦IC","category":"emergency-work","causeText":"緊急","status":"active","startedAt":null,"liftPlannedAt":null,"announcedAt":"2026-12-02T17:28:44+09:00","prefecture":null,"roadClass":"expressway","winter":false,"lengthKm":null,"note":null,"title":"【E5】道央自動車道 長万部IC⇔豊浦IC（両方向）緊急夜間通行止めのお知らせ","time":"2026-12-02T17:28:44+09:00","sourceUrl":"https://www.e-nexco.co.jp/cms_assets/emergency/2026/12/02/261202.pdf"}""";
        string RoadClosureLiftedJson()
        {
            var node = JsonNode.Parse(roadClosureMlitJson)!;
            node["status"] = "lifted";
            return node.ToJsonString();
        }
        var genericJsons = new Dictionary<string, string>
        {
            ["flood"] = floodJson, ["sediment"] = sedimentJson, ["tornado"] = tornadoJson,
            ["record-rain"] = recordRainJson, ["linear-rain"] = linearRainJson,
            ["volcano"] = volcanoJson, ["river"] = riverJson, ["dam"] = damJson,
            ["heat"] = heatJson, ["evacuation"] = EvacJson(3, 4, true),
            ["quake-advisory"] = quakeAdvisoryJson, ["weather-info"] = weatherInfoJson,
            ["power-outage"] = powerOutageJson, ["telecom-outage"] = telecomDocomoJson,
            ["road-closure"] = roadClosureMlitJson,
        };

        // 検証: 14種別すべてが受理され、必須欠落は落ちる
        foreach (var (kind, json) in genericJsons)
        {
            var parsed = Data.ParseA2sEvent(JsonNode.Parse(json));
            Check(parsed is not null && parsed.Kind == kind, $"generic parse {kind}");
            Check(Data.A2sKindLabel(kind).Length > 0 && Data.IsGenericKind(kind), $"generic kind table {kind}");
        }
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"flood","key":"k","office":"x"}""")) is null,
            "generic parse flood missing fields rejected");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"river","key":"k","stationCode":"1","stationName":"x","levelState":"平常","stateSeverity":0}""")) is null,
            "generic parse river missing observedAt rejected");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"quake-advisory","key":"k","category":"nankai-temporary","office":"気象庁"}""")) is null,
            "generic parse quake-advisory missing fields rejected");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"weather-info","key":"k","office":"x","title":"t","category":"大雨"}""")) is null,
            "generic parse weather-info missing areas rejected");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"power-outage","key":"k","utilityId":"tepco-pg","utilityName":"x","prefCode":"13","prefName":"東京都","status":"ongoing"}""")) is null,
            "generic parse power-outage missing municipalities rejected");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"telecom-outage","key":"k","carrier":"docomo","carrierName":"NTTドコモ","status":"degraded"}""")) is null,
            "generic parse telecom-outage missing areas rejected");
        Check(Data.ParseA2sEvent(JsonNode.Parse("""{"kind":"road-closure","key":"k","provider":"mlit","administrator":"国土交通省"}""")) is null,
            "generic parse road-closure missing fields rejected");
        Check(Data.A2sEventKinds.Count == 20 && Data.A2sEventKinds.Distinct().Count() == 20,
            "generic kind canon has 20 kinds");

        // 変換: タイトル・色・時刻ラベル・出典
        var floodG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(floodJson))!)!;
        Check(floodG.Title == "白川氾濫危険情報" && floodG.ColorHex == "#d32f2f" && floodG.Level == "danger",
            "generic flood title and severity color");
        Check(floodG.TimeText.StartsWith("発表時刻:") && !floodG.TimeText.Contains("発生"),
            "generic flood time is announced not origin");
        Check(floodG.Lines.Exists(l => l.Contains("代継橋") && l.Contains("水位 3.21m")),
            "generic flood station line");
        Check(Data.FloodColorHex(5, false) == "#8e24aa" && Data.FloodColorHex(0, false) == "#43a047"
            && Data.FloodColorHex(4, true) == "#43a047", "generic flood color ladder");
        var sedimentG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(sedimentJson))!)!;
        Check(sedimentG.Title == "土砂災害警戒情報 石川県 輪島市" && sedimentG.ColorHex == "#d32f2f",
            "generic sediment title and color");
        var tornadoG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(tornadoJson))!)!;
        Check(tornadoG.Title == "竜巻注意情報（目撃情報あり）" && tornadoG.ColorHex == "#e64a19",
            "generic tornado witnessed title and color");
        var rrG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(recordRainJson))!)!;
        Check(rrG.Meta.Contains("約110ミリ（解析雨量）") && rrG.Meta.Contains("地点: 珠洲市付近"),
            "generic record-rain rainfall type label");
        var lrG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(linearRainJson))!)!;
        Check(lrG.Title == "顕著な大雨に関する福岡県気象情報" && lrG.ColorHex == "#5e35b1",
            "generic linear-rain title and color");
        var volcanoG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(volcanoJson))!)!;
        Check(volcanoG.Title == "桜島 噴火速報" && volcanoG.ColorHex == "#d32f2f",
            "generic volcano eruption flash color");
        Check(Data.VolcanoColorHex("噴火警報・予報", 3) == "#ef6c00"
            && Data.VolcanoColorHex("解説情報", null) == "#607d8b", "generic volcano color ladder");
        var riverG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(riverJson))!)!;
        Check(riverG.Title == "白川 代継橋（氾濫危険水位超過）" && riverG.ColorHex == "#d32f2f",
            "generic river title and state color");
        Check(riverG.TimeText == "観測時刻: 2026/11/26 11:20" && riverG.Meta.Contains("現在水位: 3.2m")
            && riverG.Lines.Exists(l => l.Contains("基準水位:") && l.Contains("氾濫危険 3m")),
            "generic river observed time and thresholds");
        Check(riverG.SourceText.Contains("国土交通省 川の防災情報"), "generic river source");
        // 河川・ダムの空・欠測は落とさず「欠測」で変換できる
        var riverEmptyG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(riverEmptyJson))!)!;
        Check(riverEmptyG.Meta.Contains("現在水位: 欠測") && !riverEmptyG.Lines.Exists(l => l.Contains("基準水位")),
            "generic river missing values handled");
        var damG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(damJson))!)!;
        Check(damG.Title == "立野ダム（白川） 放流中" && damG.ColorHex == "#ef6c00"
            && damG.TimeText.StartsWith("観測時刻:") && damG.Meta.Contains("貯水率: 55.5%"),
            "generic dam discharging, observed time, storage rate");
        var damEmptyG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(damEmptyJson))!)!;
        Check(damEmptyG.Meta.Contains("貯水率: 欠測") && damEmptyG.Meta.Contains("全放流量: 欠測"),
            "generic dam missing values handled");
        var heatG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(heatJson))!)!;
        Check(heatG.Title == "熱中症特別警戒アラート 熊本県" && heatG.ColorHex == "#d32f2f"
            && heatG.Meta.Contains("日最高WBGT: 33.5（熊本）") && heatG.TimeText.StartsWith("発表時刻:"),
            "generic heat title color wbgt announced time");
        // 避難情報: レベル色・地区上限・公式/非公式の出典区別
        var evacG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(EvacJson(12, 4, true)))!)!;
        Check(evacG.ColorHex == "#8e24aa" && evacG.Meta.Contains("レベル4 避難指示"),
            "generic evacuation level 4 color and label");
        Check(evacG.Lines.Exists(l => l.Contains("対象地区（12地区）") && l.Contains("ほか2地区")),
            "generic evacuation districts capped at 10 plus rest");
        Check(evacG.SourceText.Contains("千葉県防災ポータル") && !evacG.Lines.Exists(l => l.Contains("非公式")),
            "generic evacuation official source label");
        var evacYahooG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(EvacJson(1, 3, false)))!)!;
        Check(evacYahooG.ColorHex == "#d32f2f" && evacYahooG.SourceText.Contains("Yahoo!天気・災害")
            && evacYahooG.Lines.Exists(l => l.Contains("非公式ソース")),
            "generic evacuation non-official distinguished");
        Check(Data.EvacuationColorHex("issued", 5) == "#212121"
            && Data.EvacuationColorHex("issued", null) == "#ef6c00"
            && Data.EvacuationColorHex("lifted", 4) == "#78909c", "generic evacuation color canon");
        var evacLiftedG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(EvacJson(0, null, true, "lifted")))!)!;
        Check(evacLiftedG.Title.StartsWith("避難情報 解除") && evacLiftedG.Level == "ok",
            "generic evacuation lifted title and level");
        // 🌏 地震関連の臨時・解説情報: 系統名・キーワード・色
        var qaG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(quakeAdvisoryJson))!)!;
        Check(qaG.Title == "南海トラフ地震臨時情報（巨大地震注意）" && qaG.ColorHex == "#ef6c00"
            && qaG.Level == "warn", "generic quake-advisory title and keyword color");
        Check(qaG.Meta.Contains("種別: 南海トラフ地震臨時情報") && qaG.Meta.Contains("キーワード: 巨大地震注意")
            && qaG.TimeText.StartsWith("発表時刻:") && qaG.SourceText.Contains("気象庁"),
            "generic quake-advisory meta and announced time");
        Check(Data.QuakeAdvisoryCategoryLabel("nankai-commentary") == "南海トラフ地震関連解説情報"
            && Data.QuakeAdvisoryCategoryLabel("hokkaido-sanriku") == "北海道・三陸沖後発地震注意情報"
            && Data.QuakeAdvisoryCategoryLabel("unknown") == "地震関連情報",
            "generic quake-advisory category labels");
        Check(Data.QuakeAdvisoryColorHex("nankai-temporary", "巨大地震警戒") == "#d32f2f"
            && Data.QuakeAdvisoryColorHex("nankai-temporary", "調査終了") == "#43a047"
            && Data.QuakeAdvisoryColorHex("hokkaido-sanriku", null) == "#ef6c00"
            && Data.QuakeAdvisoryColorHex("nankai-commentary", null) == "#42a5f5",
            "generic quake-advisory color ladder");
        // 🌦️ 気象情報: 分類色・対象地域
        var wiG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(weatherInfoJson))!)!;
        Check(wiG.Title == "大雨に関する福岡県気象情報" && wiG.ColorHex == "#5e35b1"
            && wiG.Meta.Contains("分類: 大雨") && wiG.Meta.Contains("対象地域: 福岡県")
            && wiG.TimeText.StartsWith("発表時刻:"), "generic weather-info title color meta");
        Check(Data.WeatherInfoColorHex("台風") == "#d32f2f" && Data.WeatherInfoColorHex("高温") == "#ef6c00"
            && Data.WeatherInfoColorHex("大雪・暴風雪") == "#42a5f5"
            && Data.WeatherInfoColorHex("その他") == "#78909c", "generic weather-info color ladder");
        // 🔌 停電情報: 市区町村・地区別・合計・遷移・出典時点・事業者出典
        var poG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(powerOutageJson))!)!;
        Check(poG.Title == "停電情報 東京都" && poG.ColorHex == "#ef6c00" && poG.Level == "warn",
            "generic power-outage title and color");
        Check(poG.Meta.Contains("事業者: 東京電力パワーグリッド")
            && poG.Meta.Contains("停電戸数（合計）: 約1,200軒") && poG.Meta.Contains("状況: 新規発生"),
            "generic power-outage meta utility total transition");
        Check(poG.Lines.Exists(l => l.Contains("停電中の市区町村（2件）")
                && l.Contains("世田谷区: 約1,200軒") && l.Contains("地区別: 三軒茶屋 約300軒")
                && l.Contains("目黒区")),
            "generic power-outage municipalities with districts");
        Check(poG.TimeText == "出典時点: 2026-11-26T10:05:00+09:00"
            && poG.SourceText.Contains("東京電力パワーグリッド 停電情報"),
            "generic power-outage reported-at label and utility source");
        Check(Data.PowerOutageColorHex("ongoing", 10000) == "#d32f2f"
            && Data.PowerOutageColorHex("ongoing", null) == "#ef6c00"
            && Data.PowerOutageColorHex("recovered", 50000) == "#43a047",
            "generic power-outage color ladder");
        Check(Data.PowerOutageTransitionLabel("grew") == "停電戸数が増加"
            && Data.PowerOutageTransitionLabel("recovered") == "全復旧"
            && Data.PowerOutageTransitionLabel(null) == "", "generic power-outage transition labels");
        var poRecoveredG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(PowerOutageRecoveredJson()))!)!;
        Check(poRecoveredG.Title == "停電復旧 東京都" && poRecoveredG.Level == "ok"
            && poRecoveredG.Lines.Exists(l => l.Contains("県内の停電は復旧しました")),
            "generic power-outage recovered title and level");
        // 📶 通信障害情報: 事業者・状態・エリア別状態・概要・出典時点・事業者出典
        var telDocomoG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(telecomDocomoJson))!)!;
        Check(telDocomoG.Title == "通信障害情報 NTTドコモ" && telDocomoG.ColorHex == "#ef6c00"
            && telDocomoG.Level == "warn", "generic telecom-outage docomo title and color");
        Check(telDocomoG.Meta.Contains("事業者: NTTドコモ") && telDocomoG.Meta.Contains("状態: 利用しづらい")
            && telDocomoG.Meta.Contains("発生時刻: 2026-11-26T10:10:00+09:00"),
            "generic telecom-outage docomo meta carrier status started");
        Check(telDocomoG.Lines.Exists(l => l.Contains("ご利用しづらい状況が発生しています"))
            && telDocomoG.Lines.Exists(l => l.Contains("影響エリア（2件）")
                && l.Contains("東京都（利用不可）") && l.Contains("神奈川県（利用しづらい）")),
            "generic telecom-outage docomo detail and per-area status");
        Check(telDocomoG.TimeText == "出典時点: 2026-11-26T10:10:00+09:00"
            && telDocomoG.SourceText.Contains("NTTドコモ 通信障害情報"),
            "generic telecom-outage docomo time fallback and carrier source");
        var telRakutenG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(telecomRakutenJson))!)!;
        Check(telRakutenG.Title == "通信障害情報 楽天モバイル" && telRakutenG.ColorHex == "#d32f2f"
            && telRakutenG.Level == "danger" && telRakutenG.Meta.Contains("状態: 利用不可"),
            "generic telecom-outage rakuten down title color status");
        Check(telRakutenG.Lines.Exists(l => l.Contains("影響エリア（1件）")
                && l.Contains("東京都の一部地域") && !l.Contains("（利用"))
            && telRakutenG.TimeText == "出典時点: 2026-11-26T10:12:00+09:00",
            "generic telecom-outage rakuten areas without status and reported-at");
        Check(Data.TelecomOutageStatusLabel("degraded") == "利用しづらい"
            && Data.TelecomOutageStatusLabel("down") == "利用不可"
            && Data.TelecomOutageStatusLabel("recovered") == "復旧"
            && Data.TelecomOutageStatusLabel(null) == "", "generic telecom-outage status labels");
        Check(Data.TelecomOutageColorHex("down") == "#d32f2f"
            && Data.TelecomOutageColorHex("degraded") == "#ef6c00"
            && Data.TelecomOutageColorHex("recovered") == "#43a047",
            "generic telecom-outage color ladder");
        var telManyG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(TelecomManyAreasJson(17)))!)!;
        Check(telManyG.Lines.Exists(l => l.Contains("影響エリア（17件）") && l.Contains("ほか2件")),
            "generic telecom-outage areas capped at 15 plus rest");
        var telRecoveredG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(TelecomRecoveredJson()))!)!;
        Check(telRecoveredG.Title == "通信障害復旧 楽天モバイル" && telRecoveredG.Level == "ok"
            && telRecoveredG.Lines.Exists(l => l.Contains("通信障害は復旧しました"))
            && telRecoveredG.Meta.Contains("復旧時刻: 2026-11-26T11:45:00+09:00"),
            "generic telecom-outage recovered title level and ended");
        // 🛣️ 道路規制情報: MLIT 由来 (都道府県・期間・備考つき) と
        // RSS 由来 (路線番号・方向・発表時刻) の両形、解除の扱い
        var rcMlitG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(roadClosureMlitJson))!)!;
        Check(rcMlitG.Title == "国道16号 町田市相原町７２２番地先～町田市相原町７２０番地先間 通行止（水道工事）"
            && rcMlitG.ColorHex == "#ef6c00" && rcMlitG.Level == "warn",
            "generic road-closure mlit title color level");
        Check(rcMlitG.Meta.Contains("都道府県: 東京都") && rcMlitG.Meta.Contains("路線: 国道16号")
            && rcMlitG.Meta.Contains("区間: 町田市相原町７２２番地先～町田市相原町７２０番地先間")
            && rcMlitG.Meta.Contains("原因: 水道工事（計画工事）")
            && rcMlitG.Meta.Contains("道路種別: 国道") && rcMlitG.Meta.Contains("管理者: 国土交通省")
            && rcMlitG.Meta.Contains("規制延長: 0.04km"),
            "generic road-closure mlit meta fields");
        Check(rcMlitG.Lines.Exists(l => l == "規制期間: 2026-11-16T00:00:00+09:00 〜 2027-01-25T00:00:00+09:00")
            && rcMlitG.Lines.Exists(l => l == "備考: 2026/12/03 09:00～18:00")
            && rcMlitG.TimeText == "規制開始時刻: 2026-11-16T00:00:00+09:00"
            && rcMlitG.SourceText.Contains("国土交通省 道路情報提供システム"),
            "generic road-closure mlit period note started source");
        var rcRssG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(roadClosureRssJson))!)!;
        Check(rcRssG.Title == "【E5】道央自動車道 長万部IC⇔豊浦IC（両方向）緊急夜間通行止めのお知らせ"
            && rcRssG.Meta.Contains("路線: 道央自動車道（E5）")
            && rcRssG.Meta.Contains("方向: 両方向") && rcRssG.Meta.Contains("原因: 緊急（緊急工事）")
            && !rcRssG.Meta.Contains("都道府県:")
            && rcRssG.TimeText == "発表時刻: 2026-12-02T17:28:44+09:00"
            && rcRssG.SourceText.Contains("NEXCO東日本 発表")
            && !rcRssG.Lines.Exists(l => l.Contains("規制期間:")),
            "generic road-closure rss route direction announced source");
        Check(Data.RoadClosureCategoryLabel("accident") == "事故"
            && Data.RoadClosureCategoryLabel("weather-disaster") == "気象・災害"
            && Data.RoadClosureCategoryLabel("planned-work") == "計画工事"
            && Data.RoadClosureCategoryLabel(null) == "その他"
            && Data.RoadClosureClassLabel("expressway") == "高速道路"
            && Data.RoadClosureClassLabel("prefectural") == "都道府県道"
            && Data.RoadClosureClassLabel(null) == "",
            "generic road-closure category and class labels");
        var rcLiftedG = Data.A2sGenericEvent(Data.ParseA2sEvent(JsonNode.Parse(RoadClosureLiftedJson()))!)!;
        Check(rcLiftedG.Title.EndsWith("（解除）") && rcLiftedG.Level == "ok"
            && rcLiftedG.ColorHex == "#78909c",
            "generic road-closure lifted marked");
        Check(Data.A2sGenericEvent(a2sQuakeEv!) is null && Data.A2sGenericSection(a2sQuakeEv!) is null,
            "generic converter ignores dedicated kinds");

        // 無言で落とさない: 全20種別を流して保持・表示・通知まで通す
        Data.ClearA2sState();
        var allJson = "{\"events\":[" + string.Join(",", new[]
        {
            a2sQuakeJson, a2sEewJson, a2sTsunamiJson,
            WarnJson("100010", "南部", "{\"code\":\"14\",\"name\":\"雷注意報\",\"status\":\"発表\",\"severity\":2}"),
            TcJson("\"・台風第21号\""),
            floodJson, sedimentJson, tornadoJson, recordRainJson, linearRainJson,
            volcanoJson, riverJson, damJson, heatJson, EvacJson(3, 4, true),
            quakeAdvisoryJson, weatherInfoJson, powerOutageJson, telecomDocomoJson,
            roadClosureMlitJson,
        }) + "]}";
        var allEvents = Data.ParseA2sEvents(JsonNode.Parse(allJson));
        Check(allEvents.Count == 20
            && Data.A2sEventKinds.All(k => allEvents.Exists(e => e.Kind == k)),
            "generic pipeline parses all 20 kinds");
        Check(allEvents.All(e => Data.NoteA2sEvent(e, replay: false) == Data.A2sAcceptResult.New),
            "generic pipeline stores all 20 kinds");
        Check(Data.A2sGenericSectionsSnapshot().Count == 15,
            "generic pipeline renders all 15 generic kinds");
        var genericCands = Data.A2sGenericCandidatesSnapshot();
        Check(genericCands.Count == 15
            && genericCands.All(c => Data.ShouldNotify(c, 30, false)),
            "generic pipeline notifies all 15 generic kinds");
        Check(genericCands.All(c => c.Id.StartsWith($"generic:{c.Kind}:")),
            "generic candidate ids are kind-scoped");
        // 解除は保持から外れる (土砂・避難・停電復旧・通信障害復旧・道路規制解除)
        var sedimentRel = JsonNode.Parse(sedimentJson)!;
        sedimentRel["released"] = true;
        sedimentRel["updatedAt"] = "2026-11-26T02:00:05.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(sedimentRel)!, replay: false) == Data.A2sAcceptResult.Updated
            && Data.A2sGenericSectionsSnapshot().Count == 14,
            "generic sediment released removed from store");
        var evacLifted = JsonNode.Parse(EvacJson(3, 4, true, "lifted"))!;
        evacLifted["updatedAt"] = "2026-11-26T02:00:05.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(evacLifted)!, replay: false) == Data.A2sAcceptResult.Updated
            && Data.A2sGenericSectionsSnapshot().Count == 13,
            "generic evacuation lifted removed from store");
        var poRecovered = JsonNode.Parse(PowerOutageRecoveredJson())!;
        poRecovered["updatedAt"] = "2026-11-26T02:00:05.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(poRecovered)!, replay: false) == Data.A2sAcceptResult.Updated
            && Data.A2sGenericSectionsSnapshot().Count == 12,
            "generic power-outage recovered removed from store");
        var telRecovered = JsonNode.Parse(TelecomRecoveredJson())!;
        telRecovered["updatedAt"] = "2026-11-26T02:00:05.000Z";
        // 復旧イベントのキーは楽天の案件キーのまま (docomo の保持分とは
        // 別キー) ため、先に楽天の保持分を入れてから復旧で外れることを見る
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(JsonNode.Parse(telecomRakutenJson))!, replay: false)
                == Data.A2sAcceptResult.New
            && Data.A2sGenericSectionsSnapshot().Count == 13,
            "generic telecom-outage stored before recovery");
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(telRecovered)!, replay: false) == Data.A2sAcceptResult.Updated
            && Data.A2sGenericSectionsSnapshot().Count == 12,
            "generic telecom-outage recovered removed from store");
        var rcLifted = JsonNode.Parse(RoadClosureLiftedJson())!;
        rcLifted["updatedAt"] = "2026-11-26T02:00:05.000Z";
        Check(Data.NoteA2sEvent(Data.ParseA2sEvent(rcLifted)!, replay: false) == Data.A2sAcceptResult.Updated
            && Data.A2sGenericSectionsSnapshot().Count == 11,
            "generic road-closure lifted removed from store");
        // 再生 (初期同期) 由来の汎用候補も抑制される
        Data.ClearA2sState();
        var floodEv = Data.ParseA2sEvent(JsonNode.Parse(floodJson))!;
        Check(Data.NoteA2sEvent(floodEv, replay: true) == Data.A2sAcceptResult.New
            && Data.IsA2sReplaySuppressed(Data.A2sGenericCandidate(floodEv)!.Id),
            "generic replay candidate suppressed");
        Check(A2sStreamClient.ParseFrameEvent(new A2sSseFrame("flood", floodJson))?.Kind == "flood"
            && A2sStreamClient.ParseFrameEvent(new A2sSseFrame("evacuation", EvacJson(1, 4, true)))?.Kind == "evacuation",
            "generic sse frames accepted");
        Check(A2sStreamClient.ParseFrameEvent(new A2sSseFrame("quake-advisory", quakeAdvisoryJson))?.Kind == "quake-advisory"
            && A2sStreamClient.ParseFrameEvent(new A2sSseFrame("weather-info", weatherInfoJson))?.Kind == "weather-info"
            && A2sStreamClient.ParseFrameEvent(new A2sSseFrame("power-outage", powerOutageJson))?.Kind == "power-outage"
            && A2sStreamClient.ParseFrameEvent(new A2sSseFrame("telecom-outage", telecomDocomoJson))?.Kind == "telecom-outage"
            && A2sStreamClient.ParseFrameEvent(new A2sSseFrame("road-closure", roadClosureMlitJson))?.Kind == "road-closure",
            "generic sse frames accepted for expanded kinds");
        Data.ClearA2sState();

        // ----------------------------------------
        // 📶 SSE: フレーム解析とストリームクライアント
        // ----------------------------------------
        var a2sParser = new A2sSseParser();
        var a2sFrames = new List<A2sSseFrame>();
        a2sFrames.AddRange(a2sParser.Push(": ping 2026-11-26T00:00:00Z\nevent: quake\nda"));
        a2sFrames.AddRange(a2sParser.Push("ta: " + a2sQuakeJson + "\n\nevent: ready\ndata: {}\n\n"));
        Check(a2sFrames.Count == 2 && a2sFrames[0].Type == "quake" && a2sFrames[1].Type == "ready",
            "sse parser frames across chunks");
        Check(A2sStreamClient.ParseFrameEvent(a2sFrames[0])?.Kind == "quake", "sse frame to event");
        Check(A2sStreamClient.ParseFrameEvent(new A2sSseFrame("warning",
            WarnJson("100010", "南部", "{\"code\":\"14\",\"name\":\"雷注意報\",\"status\":\"継続\",\"severity\":2}")))?.Kind == "warning",
            "sse warning frame to event");
        Check(A2sStreamClient.ParseFrameEvent(new A2sSseFrame("typhoon", TcJson("\"・台風第21号\"")))?.Kind == "typhoon",
            "sse typhoon frame to event");
        Check(A2sStreamClient.ParseFrameEvent(a2sFrames[1]) is null, "sse ready not an event");
        Check(A2sStreamClient.ParseFrameEvent(new A2sSseFrame("quake", "{broken")) is null,
            "sse broken json ignored");
        Check(A2sStreamClient.ReconnectDelayMs(0) == 5000 && A2sStreamClient.ReconnectDelayMs(1) == 10000
            && A2sStreamClient.ReconnectDelayMs(2) == 30000 && A2sStreamClient.ReconnectDelayMs(9) == 60000,
            "sse reconnect backoff 5-10-30-60");

        string a2sStreamText = ": connected\n"
            + "event: quake\ndata: " + a2sQuakeJson + "\n\n"
            + "event: ready\ndata: {}\n\n"
            + "event: eew\ndata: " + a2sEewJson + "\n\n"
            + "event: quake\ndata: {broken\n\n";
        var a2sReceived = new List<(Data.A2sEvent Ev, bool Replay)>();
        bool a2sReadyFired = false;
        int a2sConnects = 0;
        using var a2sCts = new CancellationTokenSource();
        var a2sClient = new A2sStreamClient("https://a2s.example.test", "test-token",
            (ev, replay) => { lock (a2sReceived) a2sReceived.Add((ev, replay)); },
            onReady: () => a2sReadyFired = true,
            transportFactory: () =>
            {
                int n = Interlocked.Increment(ref a2sConnects);
                return new FakeA2sTransport(n == 1 ? a2sStreamText : null);
            },
            delayOverride: _ => Task.CompletedTask);
        var a2sRunTask = a2sClient.RunAsync(a2sCts.Token);
        var a2sDeadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < a2sDeadline)
        {
            lock (a2sReceived) { if (a2sReceived.Count >= 2 && a2sReadyFired) break; }
            await Task.Delay(20);
        }
        lock (a2sReceived)
        {
            Check(a2sReceived.Count == 2 && a2sReceived[0].Ev.Kind == "quake" && a2sReceived[0].Replay
                && a2sReceived[1].Ev.Kind == "eew" && !a2sReceived[1].Replay,
                "sse stream replay flag before/after ready");
        }
        Check(a2sReadyFired, "sse stream ready callback");
        a2sCts.Cancel();
        bool a2sStopped = true;
        try { await a2sRunTask.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception) { a2sStopped = false; }
        Check(a2sStopped, "sse stream stops on cancel");
    }
    finally
    {
        Data.A2sEnabled = false;
        Data.A2sBaseUrl = "";
        Data.A2sToken = "";
        Data.A2sHttpGetOverride = null;
        Data.ClearA2sState();
    }

    Console.WriteLine($"ALL TESTS PASSED ({passed})");
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine($"TESTS FAILED after {passed} checks");
    Environment.Exit(1);
}

// A2S SSE のフェイク (実接続しない単体テスト用)。
// text があればその内容のストリームを返し、null のときはキャンセルまで
// 読み取りがブロックするストリームを返す (再接続後の常時接続の再現)
sealed class FakeA2sTransport : IA2sStreamTransport
{
    private readonly string? _text;

    public FakeA2sTransport(string? text) => _text = text;

    public Task<Stream> ConnectAsync(Uri uri, string? token, CancellationToken ct) =>
        Task.FromResult<Stream>(_text is not null
            ? new MemoryStream(System.Text.Encoding.UTF8.GetBytes(_text))
            : new BlockingStream());

    public void Dispose() { }
}

// 読み取りがキャンセルまでブロックするストリーム (接続維持中の再現用)
sealed class BlockingStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }
}
