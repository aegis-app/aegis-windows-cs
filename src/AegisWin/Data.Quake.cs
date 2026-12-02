namespace AegisWin;

// ========================================
// 🌋 地震・津波の整形
// ========================================
// 📌 地震データは A.A.S 経由で「統合済みの1イベント」として届くが、
// 表示整形は電文単位のマージ (MergeQuakeGroup) を経由させる。統合側の
// 形式が変わっても、表示文・観測点情報・地点別震度はここで一元的に作る。
// 📌 地点別震度は「実測のみ」: 観測点の実測が無い地点は推定で埋めず
// 「不明（観測点の実測なし）」と明示する。

public static partial class Data
{
    // ----------------------------------------
    // 📏 震度スケールと深刻度
    // ----------------------------------------
    /// <summary>震度スケール値 (10,20,…,70) を表示文字列にする</summary>
    public static string ScaleToStr(int scale) => scale switch
    {
        <= 0 => "不明",
        < 15 => "1",
        < 25 => "2",
        < 35 => "3",
        < 45 => "4",
        45 => "5弱",
        < 55 => "5強",
        55 => "6弱",
        < 65 => "6強",
        _ => "7",
    };

    // ----------------------------------------
    // 📳 長周期地震動階級 (震度階級とは別の尺度、1〜4 の素の整数。
    // 震度のラベル表は使わず素の整数のまま出す。Bot の lg.ts が正)
    // ----------------------------------------
    /// <summary>長周期地震動階級1件の表示 (例: 階級3)</summary>
    public static string LgClassLabel(int lgInt) => $"階級{lgInt}";

    /// <summary>長周期地震動階級の範囲表示 (例: 階級2〜3、
    /// 単一値・上限なしなら階級3)</summary>
    public static string LgRangeLabel(int from, int? to)
        => to is null || to == from ? LgClassLabel(from) : $"階級{from}〜{to}";

    /// <summary>地震の長周期地震動の観測情報 (VXSE62 由来)。
    /// Areas は都道府県・区域ごとの最大階級、Stations は観測点ごと
    /// の階級 (パイプラインでは保持するが個別表示はしない。
    /// DESIGN.md の判断記録参照)</summary>
    public sealed record QuakeLg(int MaxLgInt, int? Category,
        List<(string Pref, string Name, int MaxLgInt)> Areas,
        List<(string Name, int LgInt)> Stations);

    /// <summary>深刻度を震度とマグニチュードから判定する</summary>
    public static string SeverityOf(int scale, double? mag)
    {
        double m = mag ?? 0;
        if (scale >= 45 || m >= 6.0) return "CRITICAL";
        if (scale >= 40 || m >= 5.0) return "HIGH";
        if (scale >= 30 || m >= 4.5) return "MEDIUM";
        if (scale >= 20) return "LOW";
        return "INFO";
    }

    /// <summary>深刻度の絵文字</summary>
    public static string SeverityEmoji(string sev) => sev switch
    {
        "CRITICAL" => "🔴",
        "HIGH" => "🟠",
        "MEDIUM" => "🟡",
        "LOW" => "🟢",
        _ => "ℹ️",
    };

    // ----------------------------------------
    // 🛰️ 電文 (統合前の1報) の表現
    // ----------------------------------------
    /// <summary>観測点1件 (Addr は観測点名または地域名)</summary>
    public sealed record QuakePoint(string Pref, string Addr, int Scale, bool IsArea);

    /// <summary>地震電文1報ぶんの生データ。MergeQuakeGroup で表示用に統合する</summary>
    public sealed class QuakeTelegram
    {
        public string Time { get; set; } = "";
        public DateTime IssueTime { get; set; }
        public string HypoName { get; set; } = "";
        public double? Mag { get; set; }
        public int? DepthKm { get; set; }
        public int MaxScale { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public bool Foreign { get; set; }
        public string IssueType { get; set; } = "";
        public string? IssueCorrect { get; set; }
        public string? TsunamiKind { get; set; }
        public string? TsunamiText { get; set; }
        public string? TopPoint { get; set; }
        public bool TopPointIsArea { get; set; }
        /// <summary>長周期地震動の観測情報 (DMDSS 経路だけが持つ)</summary>
        public QuakeLg? Lg { get; set; }
        /// <summary>寄与した全経路 (出典行の機関名の材料。段階 5 追補 G-2)</summary>
        public List<string> Sources { get; } = new();
        public List<QuakePoint> Points { get; } = new();
        public List<(string Pref, int Scale)> PrefScales { get; } = new();
    }

    /// <summary>電文種別の優先順位 (詳細 > 震度速報系 > 震源情報 > 速報)</summary>
    public static int QuakeTypeRank(string? issueType) => issueType switch
    {
        "DetailScale" => 4,
        "ScaleAndDestination" => 3,
        "Foreign" => 3,
        "Destination" => 2,
        "ScalePrompt" => 1,
        _ => 0,
    };

    /// <summary>電文の状態ラベル (訂正 / 速報 / 確定)</summary>
    public static string QuakeIssueLabel(string? issueType, string? issueCorrect)
    {
        if (!string.IsNullOrEmpty(issueCorrect) && issueCorrect != "None") return "訂正";
        if (issueType == "ScalePrompt") return "速報";
        return "確定";
    }

    private static bool IsDecidedTsunami(string? kind)
        => kind is not null and not "Checking" and not "Unknown";

    /// <summary>
    /// 同一イベントの電文群を表示用 Quake に統合する。優先順位の高い電文を
    /// 主とし、震源・マグニチュード・深さ・座標は「最初に値が入った電文」、
    /// 津波区分は Checking/Unknown でない確定値を優先して採用する。
    /// 観測点は (都道府県|地点名|地域フラグ) で重複排除し最大震度を残す。
    /// </summary>
    public static Quake MergeQuakeGroup(List<QuakeTelegram> group)
    {
        var ordered = group
            .OrderByDescending(t => QuakeTypeRank(t.IssueType))
            .ThenByDescending(t => t.IssueTime)
            .ToList();
        var head = ordered[0];

        string hypo = ordered.Select(t => t.HypoName).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
        double? mag = ordered.Select(t => t.Mag).FirstOrDefault(m => m is not null);
        int? depth = ordered.Select(t => t.DepthKm).FirstOrDefault(d => d is not null);
        var coord = ordered.FirstOrDefault(t => t.Lat != 0 || t.Lon != 0);
        int maxScale = ordered.Max(t => t.MaxScale);
        var tsunami = ordered.FirstOrDefault(t => IsDecidedTsunami(t.TsunamiKind)) ?? head;

        // 🗺️ 観測点の統合 (キーは 都道府県|地点名|地域フラグ)
        var pointMap = new Dictionary<string, QuakePoint>();
        foreach (var t in ordered)
        {
            foreach (var p in t.Points)
            {
                string key = $"{p.Pref}|{p.Addr}|{p.IsArea}";
                if (!pointMap.TryGetValue(key, out var cur) || p.Scale > cur.Scale)
                    pointMap[key] = p;
            }
        }
        var points = pointMap.Values.ToList();

        // 都道府県別最大震度 (明示値と観測点からの集計の最大)
        var prefMax = new Dictionary<string, int>();
        foreach (var t in ordered)
            foreach (var (pref, scale) in t.PrefScales)
                prefMax[pref] = Math.Max(prefMax.GetValueOrDefault(pref), scale);
        foreach (var p in points)
            prefMax[p.Pref] = Math.Max(prefMax.GetValueOrDefault(p.Pref), p.Scale);

        // 📳 長周期地震動の観測情報は粘着保持する (ハブの統合規則と
        // 同じく、持たない続報で消さない)。優先順位の高い電文から
        // 最初に値が入ったものを採る
        var lg = ordered.Select(t => t.Lg).FirstOrDefault(l => l is not null);

        // 📡 出典は統合された全電文の経路の和集合から決める
        var sources = ordered.SelectMany(t => t.Sources).Distinct().ToList();
        string detail = BuildQuakeDetail(head, hypo, mag, depth, maxScale,
            tsunami.TsunamiKind, tsunami.TsunamiText, points, prefMax, sources, lg);
        string observation = BuildObservationSummary(points, maxScale);
        return new Quake(hypo, detail, SeverityOf(maxScale, mag), maxScale,
            coord?.Lat ?? 0, coord?.Lon ?? 0, head.Time, observation);
    }

    private static string BuildQuakeDetail(QuakeTelegram head, string hypo, double? mag, int? depth,
        int maxScale, string? tsunamiKind, string? tsunamiText,
        List<QuakePoint> points, Dictionary<string, int> prefMax, List<string> sources,
        QuakeLg? lg = null)
    {
        var parts = new List<string>();

        // 発生時刻と電文ラベル
        string when = TryParseJstTime(head.Time, out var t)
            ? t.ToString("MM/dd HH:mm") : head.Time;
        parts.Add($"{when}発生");
        // 🕐 発表時刻の併記 (Aegis 系全体統一・段階 2): IssueTime
        // (= A.A.S の announcedTime) は従来、統合の並び替えにだけ
        // 使って画面に出していなかった。ハブ側で発生/発表の明示
        // ペアが必須化されたことに合わせ、詳細にも併記する。
        // 未設定 (旧形式の材料) では併記しない
        if (head.IssueTime != default)
            parts.Add($"発表: {head.IssueTime:MM/dd HH:mm}");
        parts.Add(QuakeIssueLabel(head.IssueType, head.IssueCorrect));
        parts.Add(mag is { } m ? $"M{NumStr(m)}" : "M不明");
        parts.Add(depth switch
        {
            null => "深さ不明",
            0 => "深さごく浅い",
            { } d => $"深さ約{d}km",
        });

        // 🌊 津波の見通しの表示文 (ラベル表から取る。Bot の正典文言)
        parts.Add(TsunamiKindLabel(tsunamiKind, head.Foreign));
        if (head.Foreign && !string.IsNullOrEmpty(tsunamiText)) parts.Add(tsunamiText);

        // 最大震度観測点 (地域でない観測点を優先し、残りは件数で示す)
        var tops = points.Where(p => p.Scale == maxScale).ToList();
        if (tops.Count > 0)
        {
            var top = tops.FirstOrDefault(p => !p.IsArea) ?? tops[0];
            string s = $"最大震度観測 {top.Addr}";
            if (top.IsArea) s += "（地域）";
            if (tops.Count > 1) s += $" ほか{tops.Count - 1}地点";
            parts.Add(s);
        }

        // 📍 地点別: 実測震度と都道府県内の最大震度
        var seenPrefs = new HashSet<string>();
        foreach (var loc in Locations)
        {
            parts.Add(LocationIntensityText(loc, points));
            string? prefName = PrefNameByCode(loc.PrefCode);
            if (prefName is not null && seenPrefs.Add(prefName)
                && prefMax.TryGetValue(prefName, out int ps))
                parts.Add($"{prefName}内の最大震度 {ScaleToStr(ps)}");
        }

        // 📳 長周期地震動の観測 (VXSE62 由来がある場合のみ)。
        // 最大階級は本文行へ、区域別は Bot と同じく階級降順の
        // 先頭10区域 + 「ほかN区域」で別行にする
        string? lgLine = null;
        if (lg is not null)
        {
            parts.Add($"最大長周期地震動 {LgClassLabel(lg.MaxLgInt)}");
            if (lg.Areas.Count > 0)
            {
                var lgAreas = lg.Areas.OrderByDescending(a => a.MaxLgInt).Take(10).ToList();
                int rest = lg.Areas.Count - lgAreas.Count;
                lgLine = "各地の長周期地震動: " + string.Join(" / ",
                    lgAreas.Select(a => $"{a.Name} {LgClassLabel(a.MaxLgInt)}"))
                    + (rest > 0 ? $" ほか{rest}区域" : "");
            }
        }

        // 📡 出典行: 汎用種別と同じくイベントごとの出典を末尾に
        // 付ける (段階 5 追補 G-2)。国外地震は経路から実際の
        // 提供機関を名指しする (Data.Attribution)
        string detail = string.Join(" / ", parts);
        if (lgLine is not null) detail += "\n" + lgLine;
        return detail + "\n" + QuakeAttributionLine(head.Foreign, sources);
    }

    /// <summary>地点に対応する市区町村名。固定地点は決め打ちし、追加地点は
    /// 名前が市区町村で終わるときだけ採用する (一致判定に使えるため)</summary>
    public static string? LocationCity(Location loc)
    {
        if (loc.Name == Takasaki.Name) return "高崎市";
        if (loc.Name == Omiya.Name) return "さいたま市";
        if (loc.Name.EndsWith("市") || loc.Name.EndsWith("区")
            || loc.Name.EndsWith("町") || loc.Name.EndsWith("村"))
            return loc.Name;
        return null;
    }

    /// <summary>地点の実測震度テキスト。観測点名が市区町村で始まるものを
    /// 実測として採用し、無ければ「不明（観測点の実測なし）」とする</summary>
    public static string LocationIntensityText(Location loc, List<QuakePoint> points)
    {
        string? city = LocationCity(loc);
        if (city is not null)
        {
            var hit = points.Where(p => !p.IsArea && p.Addr.StartsWith(city))
                .OrderByDescending(p => p.Scale).FirstOrDefault();
            if (hit is not null)
                return $"{city}の震度 {ScaleToStr(hit.Scale)}（実測／観測点「{hit.Addr}」の実測震度 {ScaleToStr(hit.Scale)}）";
        }
        return $"{loc.Name}の震度 不明（観測点の実測なし）";
    }

    /// <summary>観測点情報の要約 (最大震度観測点 + 主要観測点 上位5件)</summary>
    public static string BuildObservationSummary(List<QuakePoint> points, int maxScale)
    {
        if (points.Count == 0) return "観測点情報（実測）\n観測点の情報はありません";
        var lines = new List<string> { "観測点情報（実測）" };
        var tops = points.Where(p => p.Scale == maxScale)
            .OrderBy(p => p.IsArea).ThenBy(p => p.Addr).ToList();
        if (tops.Count > 0)
        {
            var top = tops[0];
            lines.Add($"最大震度観測点: {top.Addr} 震度{ScaleToStr(top.Scale)}" + (top.IsArea ? "（地域）" : ""));
        }
        var majors = points.OrderByDescending(p => p.Scale).ThenBy(p => p.Addr).Take(5).ToList();
        lines.Add("主要観測点: " + string.Join("、",
            majors.Select(p => $"{p.Addr} 震度{ScaleToStr(p.Scale)}" + (p.IsArea ? "（地域）" : ""))));
        return string.Join("\n", lines);
    }

    // ----------------------------------------
    // 🌊 津波情報の整形
    // ----------------------------------------
    /// <summary>津波の対象区域1件</summary>
    public sealed record TsunamiArea(string Name, string Grade, string? HeightLabel,
        string? ArrivalLabel, string? Condition);

    /// <summary>津波の観測値1件 (沿岸の験潮所・港 / 沖合の GPS 波浪計。
    /// Height は m、数値が読めなければ null で HeightLabel が原文)</summary>
    public sealed record TsunamiObservation(string Station, string ObservedAt,
        double? Height, string HeightLabel, bool Offshore);

    /// <summary>津波情報1件ぶん (解除は Cancelled = true)</summary>
    public sealed class TsunamiInfo
    {
        public bool Cancelled { get; set; }
        public string Time { get; set; } = "";
        public List<TsunamiArea> Areas { get; } = new();
        public List<TsunamiObservation> Observations { get; } = new();
    }

    /// <summary>一度に表示する津波区域の上限 (超過分は「ほかN区域」)</summary>
    public const int TsunamiMaxAreas = 12;

    /// <summary>一度に表示する津波観測値の上限 (Bot と同じ15件、
    /// 超過分は「ほかN地点」)</summary>
    public const int TsunamiMaxObservations = 15;

    /// <summary>津波グレードの優先順位</summary>
    public static int TsunamiGradeRank(string? grade) => grade switch
    {
        "MajorWarning" => 3,
        "Warning" => 2,
        "Watch" => 1,
        _ => 0,
    };

    /// <summary>津波グレードの表示名。文言の正は Aegis Bot の表
    /// (Aegis 系全体統一・段階 1)。Unknown・表に無い値は生の英語を
    /// 出さず中立な「津波情報」に倒す</summary>
    public static string TsunamiGradeLabel(string? grade) => grade switch
    {
        "MajorWarning" => "大津波警報",
        "Warning" => "津波警報",
        "Watch" => "津波注意報",
        "Forecast" => "津波予報",
        _ => "津波情報",
    };

    /// <summary>津波の見通し (tsunamiKind) の表示文。Bot の文の形と
    /// 同一。国外イベントの Unknown は「情報が無い」の意味のため
    /// 「情報なし」へ振り替える。Checking・Unknown・表に無い値は
    /// 「調査中」</summary>
    public static string TsunamiKindLabel(string? kind, bool foreign = false)
    {
        if (foreign && kind == "Unknown") return "情報なし";
        return kind switch
        {
            "None" => "津波の心配はありません",
            "NonEffective" => "若干の海面変動が予想されますが、津波被害の心配はありません",
            "Forecast" => "若干の海面変動の可能性があります",
            "Advisory" => "津波注意報が発表されています",
            "Warning" => "津波警報が発表されています",
            _ => "調査中",
        };
    }

    /// <summary>津波情報を表示セクションに整形する</summary>
    public static Section BuildTsunamiSection(TsunamiInfo? info)
    {
        const string title = "🌊 津波情報";
        if (info is null)
            return new Section(title, "現在、津波警報・注意報は発表されていません。", "ok");
        if (info.Cancelled)
            return new Section(title,
                "津波警報・注意報はすべて解除されました。" + AnnouncedSuffix(info.Time)
                + "\n" + TsunamiAttributionLine, "ok");
        if (info.Areas.Count == 0 && info.Observations.Count == 0)
            return new Section(title, "現在、津波警報・注意報は発表されていません。", "ok");

        int topRank = info.Areas.Count > 0 ? info.Areas.Max(a => TsunamiGradeRank(a.Grade)) : 0;
        string level = topRank >= 2 ? "danger" : topRank == 1 ? "warn" : "info";
        var lines = new List<string>();
        if (info.Areas.Count == 0)
        {
            // 🌊 観測情報だけのイベント (予報区域なし) でも観測値を
            // 落とさず出す。行動喚起は区域のグレードがあるときだけ
            lines.Add("🔵 津波の観測情報が発表されています。");
        }
        else if (topRank >= 2)
            lines.Add("🔴 津波警報が発表されています。今すぐ高台や避難ビルなど安全な場所へ避難してください。");
        else if (topRank == 1)
            lines.Add("🟠 津波注意報が発表されています。海から上がって、岸から離れてください。");
        // 📝 予報のみ (rank 0) のときは注意報の行動喚起を出さない
        // (Aegis Bot の Embed は予報級では喚起文を出さず「津波情報」
        // として扱う。従来は rank < 2 一律で注意報の文を出しており、
        // 予報のみの電文でも注意報が発表されたかのように読めた。
        // 全体統一・段階 5 で Bot に合わせて是正)
        else
            lines.Add("🔵 津波予報が発表されています。若干の海面変動の可能性があります。");

        // グレード別にまとめ、優先順位の高い順に並べる
        int shown = 0;
        foreach (var gradeGroup in info.Areas.GroupBy(a => a.Grade)
                     .OrderByDescending(g => TsunamiGradeRank(g.Key)))
        {
            var names = new List<string>();
            foreach (var area in gradeGroup)
            {
                if (shown >= TsunamiMaxAreas) break;
                names.Add(FormatTsunamiArea(area));
                shown++;
            }
            if (names.Count > 0)
                lines.Add($"{TsunamiGradeLabel(gradeGroup.Key)}: " + string.Join("、", names));
        }
        int rest = info.Areas.Count - shown;
        if (rest > 0) lines.Add($"ほか{rest}区域");

        // 🌊 観測値 (沿岸・沖合の観測情報がある場合のみ)。地点・
        // 高さ・観測時刻を出し、沖合観測はその旨を明示する (Bot の作法)
        if (info.Observations.Count > 0)
        {
            lines.Add("観測値:");
            foreach (var obs in info.Observations.Take(TsunamiMaxObservations))
            {
                string place = obs.Offshore ? $"{obs.Station}（沖合）" : $"{obs.Station}（沿岸）";
                lines.Add($"{place}: {obs.HeightLabel} / {obs.ObservedAt}");
            }
            int obsRest = info.Observations.Count - TsunamiMaxObservations;
            if (obsRest > 0) lines.Add($"ほか{obsRest}地点");
        }

        // 📡 出典行: 汎用種別と同じくイベントごとの出典を末尾に
        // 付ける (段階 5 追補 G-2)。発表なしのセクションには付けない
        return new Section(title, string.Join("\n", lines) + AnnouncedSuffix(info.Time)
            + "\n" + TsunamiAttributionLine, level);
    }

    private static string FormatTsunamiArea(TsunamiArea area)
    {
        var notes = new List<string>();
        if (!string.IsNullOrEmpty(area.HeightLabel)) notes.Add($"予想 {area.HeightLabel}");
        if (!string.IsNullOrEmpty(area.ArrivalLabel)) notes.Add($"第1波到達予想 {area.ArrivalLabel}");
        else if (!string.IsNullOrEmpty(area.Condition)) notes.Add(area.Condition);
        return notes.Count == 0 ? area.Name : $"{area.Name}（{string.Join("、", notes)}）";
    }

    private static string AnnouncedSuffix(string time)
        => string.IsNullOrEmpty(time) ? "" : $"\n発表: {time}";
}
