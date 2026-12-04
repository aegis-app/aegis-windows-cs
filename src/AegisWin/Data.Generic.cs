using System.Globalization;
using System.Text.Json.Nodes;

namespace AegisWin;

// ========================================
// 📢 汎用種別 (洪水・土砂・竜巻・記録的短時間大雨・線状降水帯・
// 火山・河川・ダム・熱中症・避難情報・地震関連の臨時/解説情報・
// 気象情報・停電情報・通信障害情報・道路規制情報) の表示モデル
// ========================================
// 📌 Aegis 系全体統一・段階 4。専用表示を持つ 5 種別 (地震・EEW・
// 津波・警報・台風) 以外の種別は、Android 版の汎用表示と
// bosai の AdvisoryItem と同じ考え方で扱う: 種別ごとのラベル・色の
// 表 + 1 つの汎用イベント (タイトル / メタ行 / 本文行 / 時刻 /
// 出典) への変換。種別ごとの変換は表引きと項目の組み立てだけに
// 薄く保ち、描画・通知は既存の Section / NotifyCandidate の流れに
// そのまま乗せる。
// 📌 時刻のラベルは種別の性質で決める: 発表のみの種別は
// 「発表時刻」、河川・ダムは観測値なので「観測時刻」とし、
// 発生時刻とは決して呼ばない (共通仕様 §2)。
// 📌 色と文言の正は Aegis Bot の embeds (aegis-bot/src/embeds/*.ts)。

public static partial class Data
{
    // ----------------------------------------
    // 🏷️ 種別ラベル・色の表
    // ----------------------------------------
    /// <summary>全 20 種別の表示名 (ハブの種別カノン)</summary>
    public static readonly IReadOnlyDictionary<string, string> A2sKindLabels =
        new Dictionary<string, string>
        {
            ["quake"] = "地震情報",
            ["eew"] = "緊急地震速報",
            ["tsunami"] = "津波情報",
            ["warning"] = "気象警報・注意報",
            ["typhoon"] = "台風情報",
            ["flood"] = "指定河川洪水予報",
            ["sediment"] = "土砂災害警戒情報",
            ["tornado"] = "竜巻注意情報",
            ["record-rain"] = "記録的短時間大雨情報",
            ["linear-rain"] = "顕著な大雨に関する情報",
            ["volcano"] = "火山情報",
            ["river"] = "河川情報",
            ["dam"] = "ダム情報",
            ["heat"] = "熱中症警戒アラート",
            ["evacuation"] = "避難情報",
            ["quake-advisory"] = "地震関連の臨時・解説情報",
            ["weather-info"] = "気象情報",
            ["power-outage"] = "停電情報",
            ["telecom-outage"] = "通信障害情報",
            ["road-closure"] = "道路規制情報",
        };

    /// <summary>本クライアントが扱う全 20 種別 (検証・SSE の受け口で
    /// 共有する単一の定義。ハブの 27 種別のうち未対応の 7 種別
    /// (tide / lightning / fdma-report / marine-warning /
    /// marine-forecast / forecast / outlook) は含まない)</summary>
    public static readonly IReadOnlyList<string> A2sEventKinds = new[]
    {
        "quake", "eew", "tsunami", "warning", "typhoon",
        "flood", "sediment", "tornado", "record-rain", "linear-rain",
        "volcano", "river", "dam", "heat", "evacuation",
        "quake-advisory", "weather-info", "power-outage", "telecom-outage",
        "road-closure",
    };

    private static readonly HashSet<string> A2sKindSet = new(A2sEventKinds);

    /// <summary>ハブの種別かどうか</summary>
    public static bool IsA2sKind(string? kind) => kind is not null && A2sKindSet.Contains(kind);

    /// <summary>汎用モデルで扱う 15 種別かどうか (専用表示の 5 種別以外)</summary>
    public static bool IsGenericKind(string? kind) => kind switch
    {
        "flood" or "sediment" or "tornado" or "record-rain" or "linear-rain"
            or "volcano" or "river" or "dam" or "heat" or "evacuation"
            or "quake-advisory" or "weather-info" or "power-outage"
            or "telecom-outage" or "road-closure" => true,
        _ => false,
    };

    /// <summary>種別の表示名。表に無い値は種別名そのままではなく中立名に倒す</summary>
    public static string A2sKindLabel(string? kind)
        => kind is not null && A2sKindLabels.TryGetValue(kind, out var label) ? label : "防災情報";

    // 🎨 固定色の種別 (Bot の embeds の固定値)
    public const string SedimentColorHex = "#d32f2f";
    public const string TornadoColorHex = "#e64a19";
    public const string RecordRainColorHex = "#5e35b1";
    public const string LinearRainColorHex = "#5e35b1";

    /// <summary>洪水予報の色 (Bot floodColor: 解除・ severity 0 は緑、
    /// 5=紫 / 4=赤 / 3=橙 / 2以下=黄)</summary>
    public static string FloodColorHex(int severity, bool cancelled)
    {
        if (cancelled || severity <= 0) return "#43a047";
        if (severity >= 5) return "#8e24aa";
        if (severity == 4) return "#d32f2f";
        if (severity == 3) return "#ef6c00";
        return "#f9a825";
    }

    /// <summary>火山の色 (Bot volcanoColor)</summary>
    public static string VolcanoColorHex(string? category, int? level)
    {
        if (category == "噴火速報") return "#d32f2f";
        if (level is >= 4) return "#d32f2f";
        if (level is >= 3) return "#ef6c00";
        if (category == "噴火警報・予報") return "#ef6c00";
        return "#607d8b";
    }

    /// <summary>河川の状態色 (Bot riverColor)</summary>
    public static string RiverColorHex(int stateSeverity)
    {
        if (stateSeverity >= 5) return "#8e24aa";
        if (stateSeverity == 4) return "#d32f2f";
        if (stateSeverity == 3) return "#e64a19";
        if (stateSeverity == 2) return "#ef6c00";
        if (stateSeverity == 1) return "#f9a825";
        if (stateSeverity < 0) return "#757575";
        return "#42a5f5";
    }

    /// <summary>ダムの色 (Bot dam: 放流中は橙、停止は青)</summary>
    public static string DamColorHex(bool discharging) => discharging ? "#ef6c00" : "#42a5f5";

    /// <summary>熱中症の色 (Bot heatColor)</summary>
    public static string HeatColorHex(int level)
    {
        if (level >= 3) return "#8e24aa";
        if (level == 2) return "#d32f2f";
        if (level == 1) return "#ef6c00";
        return "#757575";
    }

    /// <summary>避難情報の色 (Bot evacuationColor: 警戒レベルの公式色
    /// L3 赤 / L4 紫 / L5 黒、レベル不明は橙、解除は灰)</summary>
    public static string EvacuationColorHex(string? status, int? maxLevel)
    {
        if (status == "lifted") return "#78909c";
        return maxLevel switch
        {
            5 => "#212121",
            4 => "#8e24aa",
            3 => "#d32f2f",
            _ => "#ef6c00",
        };
    }

    /// <summary>避難情報の警戒レベル名 (Bot evacuationLevelLabel)</summary>
    public static string EvacuationLevelLabel(int level) => level switch
    {
        3 => "レベル3 高齢者等避難",
        4 => "レベル4 避難指示",
        5 => "レベル5 緊急安全確保",
        _ => $"レベル{level}",
    };

    /// <summary>避難情報の出典ラベル (Bot の規則: 公式ポータル由来は
    /// 「<都道府県>防災ポータル」、非公式フォールバックは媒体名そのもの)</summary>
    public static string EvacuationSourceLabel(bool official, string prefName)
        => official ? $"{prefName}防災ポータル" : "Yahoo!天気・災害";

    /// <summary>対象地区の表示上限 (Bot EVACUATION_DISTRICT_LIMIT)</summary>
    public const int EvacuationDistrictLimit = 10;

    /// <summary>地震関連の臨時・解説情報の系統名 (Bot quakeAdvisoryCategoryLabel)</summary>
    public static string QuakeAdvisoryCategoryLabel(string? category) => category switch
    {
        "nankai-temporary" => "南海トラフ地震臨時情報",
        "nankai-commentary" => "南海トラフ地震関連解説情報",
        "hokkaido-sanriku" => "北海道・三陸沖後発地震注意情報",
        _ => "地震関連情報",
    };

    /// <summary>地震関連の臨時・解説情報の色 (Bot quakeAdvisoryColor:
    /// 巨大地震警戒は赤、巨大地震注意と後発地震注意は橙、
    /// 調査中・解説は青、調査終了は緑)</summary>
    public static string QuakeAdvisoryColorHex(string? category, string? keyword)
    {
        if (keyword == "巨大地震警戒") return "#d32f2f";
        if (keyword == "巨大地震注意") return "#ef6c00";
        if (keyword == "調査終了") return "#43a047";
        if (category == "hokkaido-sanriku") return "#ef6c00";
        return "#42a5f5";
    }

    /// <summary>気象情報の分類ごとの色 (Bot weatherInfoColor)</summary>
    public static string WeatherInfoColorHex(string? category) => category switch
    {
        "大雨" => "#5e35b1",
        "大雪・暴風雪" => "#42a5f5",
        "台風" => "#d32f2f",
        "高温" => "#ef6c00",
        "低温" => "#42a5f5",
        _ => "#78909c",
    };

    /// <summary>停電情報の色 (Bot powerOutageColor: 発生中は橙、
    /// 1万戸以上は赤、復旧は緑)</summary>
    public static string PowerOutageColorHex(string? status, int? totalHouseholds)
    {
        if (status == "recovered") return "#43a047";
        return totalHouseholds is >= 10000 ? "#d32f2f" : "#ef6c00";
    }

    /// <summary>停電市区町村の表示上限 (Bot POWER_OUTAGE_MUNICIPALITY_LIMIT)</summary>
    public const int PowerOutageMunicipalityLimit = 15;

    /// <summary>停電情報の遷移注記の表示名 (ハブが配信時にだけ付ける)</summary>
    public static string PowerOutageTransitionLabel(string? transition) => transition switch
    {
        "occurred" => "新規発生",
        "grew" => "停電戸数が増加",
        "shrank" => "停電戸数が減少（一部復旧）",
        "changed" => "内訳が変化",
        "recovered" => "全復旧",
        _ => "",
    };

    /// <summary>通信障害の状態の表示名 (degraded = 利用しづらい、
    /// down = 利用不可、recovered = 復旧)</summary>
    public static string TelecomOutageStatusLabel(string? status) => status switch
    {
        "degraded" => "利用しづらい",
        "down" => "利用不可",
        "recovered" => "復旧",
        _ => "",
    };

    /// <summary>通信障害の色。Bot 側の telecom-outage embed が本作業
    /// 時点で参照できないため、停電情報 (powerOutageColor) の階段に
    /// 倣って本クライアントで定めた: 利用不可は赤、利用しづらいは橙、
    /// 復旧は緑 (DESIGN.md の判断記録に記録)</summary>
    public static string TelecomOutageColorHex(string? status)
    {
        if (status == "recovered") return "#43a047";
        if (status == "down") return "#d32f2f";
        return "#ef6c00";
    }

    /// <summary>通信障害の影響エリアの表示上限 (停電情報の市区町村
    /// 上限と同じ 15 件)</summary>
    public const int TelecomOutageAreaLimit = 15;

    /// <summary>道路規制の原因分類の表示名 (ハブの分類語彙。
    /// 元表記は causeText が担う)</summary>
    public static string RoadClosureCategoryLabel(string? category) => category switch
    {
        "accident" => "事故",
        "debris" => "落下物",
        "vehicle" => "故障車",
        "emergency-work" => "緊急工事",
        "weather-disaster" => "気象・災害",
        "planned-work" => "計画工事",
        _ => "その他",
    };

    /// <summary>道路規制の道路種別の表示名</summary>
    public static string RoadClosureClassLabel(string? roadClass) => roadClass switch
    {
        "expressway" => "高速道路",
        "national" => "国道",
        "prefectural" => "都道府県道",
        _ => "",
    };

    /// <summary>道路規制の色。Bot・bosai は本作業時点で本種別を
    /// 扱っておらず正典が無いため、本クライアントで定めた:
    /// 規制中は橙 (warn)、解除は灰 (避難情報の解除と同じ)</summary>
    public const string RoadClosureColorHex = "#ef6c00";
    public const string RoadClosureLiftedColorHex = "#78909c";

    /// <summary>色から表示レベル (Section.Level) を導く。紫・黒・赤・
    /// 深橙は danger、橙・黄・紫 (電文系) は warn、それ以外は info</summary>
    private static string LevelForColor(string colorHex) => colorHex switch
    {
        "#8e24aa" or "#212121" or "#d32f2f" or "#e64a19" => "danger",
        "#ef6c00" or "#f9a825" or "#5e35b1" => "warn",
        _ => "info",
    };

    // ----------------------------------------
    // 📢 汎用イベント (タイトル + メタ + 本文行 + 時刻 + 出典)
    // ----------------------------------------
    /// <summary>汎用種別1件の表示モデル。TimeText はラベル込みの
    /// 時刻行 (「発表時刻: …」/「観測時刻: …」。無ければ空)、
    /// SourceText は出典行 (「出典: …｜A.A.S 編集電文」)</summary>
    public sealed record GenericEvent(string Kind, string Key, string Title,
        string ColorHex, string Level, string Meta, List<string> Lines,
        string TimeText, string SourceText);

    private static string MetaLine(params string?[] parts)
        => string.Join(" ／ ", parts.Where(p => !string.IsNullOrEmpty(p)));

    private static List<string> TextLines(string? headline, string? text)
    {
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(headline)) lines.Add(headline);
        if (!string.IsNullOrEmpty(text) && text != headline) lines.Add(text);
        return lines;
    }

    private static string NumText(double v)
        => v == Math.Floor(v) && Math.Abs(v) < 1e15
            ? ((long)v).ToString(CultureInfo.InvariantCulture)
            : v.ToString(CultureInfo.InvariantCulture);

    private static string NumOrMissing(double? v, string unit)
        => v is { } n ? NumText(n) + unit : "欠測";

    /// <summary>発表時刻の行。発表のみの種別は必ずこのラベルで出す</summary>
    private static string AnnouncedText(string? reportDatetime)
        => string.IsNullOrEmpty(reportDatetime) ? "" : $"発表時刻: {reportDatetime}";

    /// <summary>観測時刻の行 (河川・ダム専用)。発生・発表とは呼ばない</summary>
    private static string ObservedText(string? observedAt)
        => string.IsNullOrEmpty(observedAt) ? "" : $"観測時刻: {observedAt}";

    /// <summary>種別ごとの一次情報源。避難情報だけは公式/非公式で
    /// 出典が変わるため変換側で組み立てる (ここはそれ以外)</summary>
    private static string SourceTextFor(string kind) => kind switch
    {
        "river" or "dam" => "出典: 国土交通省 川の防災情報｜A.A.S 編集電文",
        "heat" => "出典: 環境省熱中症予防情報サイト｜A.A.S 編集電文",
        _ => "出典: 気象庁｜A.A.S 編集電文",
    };

    /// <summary>
    /// A.A.S の汎用種別イベントを表示モデルへ変換する。専用種別・
    /// 形の崩れたイベントは null。欠落した任意項目 (地区・観測所・
    /// 地点別値などの空配列を含む) は落とさず、項目ごとに出さない
    /// だけで変換自体は成功させる。
    /// </summary>
    public static GenericEvent? A2sGenericEvent(A2sEvent ev)
    {
        if (!IsGenericKind(ev.Kind)) return null;
        var o = ev.Raw;
        return ev.Kind switch
        {
            "flood" => FloodGeneric(o, ev),
            "sediment" => SedimentGeneric(o, ev),
            "tornado" => TornadoGeneric(o, ev),
            "record-rain" => RecordRainGeneric(o, ev),
            "linear-rain" => LinearRainGeneric(o, ev),
            "volcano" => VolcanoGeneric(o, ev),
            "river" => RiverGeneric(o, ev),
            "dam" => DamGeneric(o, ev),
            "heat" => HeatGeneric(o, ev),
            "evacuation" => EvacuationGeneric(o, ev),
            "quake-advisory" => QuakeAdvisoryGeneric(o, ev),
            "weather-info" => WeatherInfoGeneric(o, ev),
            "power-outage" => PowerOutageGeneric(o, ev),
            "telecom-outage" => TelecomOutageGeneric(o, ev),
            "road-closure" => RoadClosureGeneric(o, ev),
            _ => null,
        };
    }

    private static GenericEvent FloodGeneric(JsonNode o, A2sEvent ev)
    {
        int severity = IntOf(o, "severity") ?? 0;
        bool cancelled = BoolOf(o, "cancelled") == true;
        string color = FloodColorHex(severity, cancelled);
        string title = StrOf(o, "title") ?? "";
        if (title.Length == 0)
            title = $"{StrOf(o, "river") ?? ""} {StrOf(o, "category") ?? ""}".Trim();
        if (cancelled) title += "（解除）";
        var lines = TextLines(StrOf(o, "headline"), StrOf(o, "text"));
        var stations = new List<string>();
        if (ArrOf(o, "stations") is { } arr)
        {
            foreach (var s in arr)
            {
                string name = StrOf(s, "name") ?? "";
                if (name.Length == 0) continue;
                var parts = new List<string> { name };
                if (StrOf(s, "waterLevel") is { } wl) parts.Add($"水位 {wl}m");
                if (StrOf(s, "condition") is { } cond) parts.Add(cond);
                stations.Add(string.Join(" / ", parts));
            }
        }
        if (stations.Count > 0)
        {
            var shown = stations.Take(8).ToList();
            int rest = stations.Count - shown.Count;
            lines.Add($"対象観測所の現況: {string.Join("、", shown)}"
                + (rest > 0 ? $" ほか{rest}観測所" : ""));
        }
        var rivers = ArrOf(o, "rivers") is { } rv
            ? rv.Select(r => StrOf(r)).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList()
            : new List<string>();
        string meta = MetaLine(
            rivers.Count > 0 ? $"対象河川: {string.Join("、", rivers)}" : null,
            StrOf(o, "area") is { } area && area.Length > 0 ? $"予報区域: {area}" : null,
            StrOf(o, "category") is { } cat && cat.Length > 0 ? $"種別: {cat}" : null,
            StrOf(o, "office") is { } office && office.Length > 0 ? $"発表官署: {office}" : null);
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, lines, AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent SedimentGeneric(JsonNode o, A2sEvent ev)
    {
        var lines = new List<string>();
        if (StrOf(o, "headline") is { } h && h.Length > 0) lines.Add(h);
        string title = $"土砂災害警戒情報 {StrOf(o, "prefName") ?? ""} {StrOf(o, "cityName") ?? ""}".Trim();
        if (BoolOf(o, "released") == true) title += "（解除）";
        return new GenericEvent(ev.Kind, ev.Key, title, SedimentColorHex,
            LevelForColor(SedimentColorHex), "", lines,
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent TornadoGeneric(JsonNode o, A2sEvent ev)
    {
        bool witnessed = BoolOf(o, "witnessed") == true;
        var areas = StrListOf(o, "areas");
        string meta = MetaLine(
            areas.Count > 0 ? $"対象地域: {string.Join("、", areas)}" : null,
            StrOf(o, "office") is { } office && office.Length > 0 ? $"発表官署: {office}" : null,
            StrOf(o, "validUntil") is { } vu && vu.Length > 0 ? $"有効期限: {vu}" : null);
        return new GenericEvent(ev.Kind, ev.Key,
            witnessed ? "竜巻注意情報（目撃情報あり）" : "竜巻注意情報",
            TornadoColorHex, LevelForColor(TornadoColorHex), meta,
            TextLines(StrOf(o, "headline"), StrOf(o, "text")),
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent RecordRainGeneric(JsonNode o, A2sEvent ev)
    {
        string typeLabel = StrOf(o, "rainfallType") switch
        {
            "observed" => "観測",
            "analysis" => "解析雨量",
            _ => "",
        };
        string? rain = StrOf(o, "rainfallLabel") is { } rl && rl.Length > 0
            ? $"雨量（1時間）: {rl}" + (typeLabel.Length > 0 ? $"（{typeLabel}）" : "") : null;
        var areas = StrListOf(o, "areas");
        string meta = MetaLine(
            StrOf(o, "station") is { } st && st.Length > 0 ? $"地点: {st}" : null,
            rain,
            areas.Count > 0 ? $"対象地域: {string.Join("、", areas)}" : null);
        return new GenericEvent(ev.Kind, ev.Key, "記録的短時間大雨情報",
            RecordRainColorHex, LevelForColor(RecordRainColorHex), meta,
            TextLines(StrOf(o, "headline"), StrOf(o, "text")),
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent LinearRainGeneric(JsonNode o, A2sEvent ev)
    {
        var areas = StrListOf(o, "areas");
        string meta = MetaLine(
            areas.Count > 0 ? $"対象地域: {string.Join("、", areas)}" : null,
            StrOf(o, "office") is { } office && office.Length > 0 ? $"発表官署: {office}" : null);
        string title = StrOf(o, "title") ?? "";
        if (title.Length == 0) title = "顕著な大雨に関する情報";
        return new GenericEvent(ev.Kind, ev.Key, title,
            LinearRainColorHex, LevelForColor(LinearRainColorHex), meta,
            TextLines(StrOf(o, "headline"), StrOf(o, "text")),
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent VolcanoGeneric(JsonNode o, A2sEvent ev)
    {
        int? level = IntOf(o, "level");
        string color = VolcanoColorHex(StrOf(o, "category"), level);
        string levelText = "";
        if (level is { } lv)
            levelText = StrOf(o, "levelName") is { } ln && ln.Length > 0
                ? $"レベル{lv}（{ln}）" : $"レベル{lv}";
        var areas = StrListOf(o, "areas");
        string meta = MetaLine(
            levelText.Length > 0 ? $"噴火警戒レベル: {levelText}" : null,
            areas.Count > 0 ? $"対象市町村: {string.Join("、", areas)}" : null);
        string title = $"{StrOf(o, "volcanoName") ?? ""} {StrOf(o, "category") ?? ""}".Trim();
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, TextLines(StrOf(o, "headline"), StrOf(o, "text")),
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent RiverGeneric(JsonNode o, A2sEvent ev)
    {
        int severity = IntOf(o, "stateSeverity") ?? 0;
        string color = RiverColorHex(severity);
        bool isLevel = StrOf(o, "metric") != "rain";
        double? value = NumOf(o, "value");
        string current;
        if (isLevel)
        {
            current = value is { } v ? $"現在水位: {NumText(v)}m" : "現在水位: 欠測";
        }
        else
        {
            var parts = new List<string>();
            if (value is { } v) parts.Add($"時間雨量: {NumText(v)}mm");
            if (NumOf(o, "rain10m") is { } r10) parts.Add($"10分雨量: {NumText(r10)}mm");
            current = parts.Count > 0 ? string.Join(" ／ ", parts) : "雨量: 欠測";
        }
        var lines = new List<string>();
        if (isLevel && Child(o, "thresholds") is { } t)
        {
            var tp = new List<string>();
            if (NumOf(t, "standby") is { } s1) tp.Add($"水防団待機 {NumText(s1)}m");
            if (NumOf(t, "caution") is { } s2) tp.Add($"氾濫注意 {NumText(s2)}m");
            if (NumOf(t, "refuge") is { } s3) tp.Add($"避難判断 {NumText(s3)}m");
            if (NumOf(t, "danger") is { } s4) tp.Add($"氾濫危険 {NumText(s4)}m");
            if (NumOf(t, "flood") is { } s5) tp.Add($"氾濫発生 {NumText(s5)}m");
            if (tp.Count > 0) lines.Add($"基準水位: {string.Join(" / ", tp)}");
        }
        lines.Add("値は速報値（未精査）です。");
        string meta = MetaLine(
            StrOf(o, "systemName") is { } sys && sys.Length > 0 ? $"水系: {sys}" : null,
            current);
        string title = $"{StrOf(o, "riverName") ?? ""} {StrOf(o, "stationName") ?? ""}（{StrOf(o, "levelState") ?? ""}）";
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, lines, ObservedText(StrOf(o, "observedAt")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent DamGeneric(JsonNode o, A2sEvent ev)
    {
        bool discharging = BoolOf(o, "discharging") == true;
        string color = DamColorHex(discharging);
        string meta = MetaLine(
            StrOf(o, "systemName") is { } sys && sys.Length > 0 ? $"水系: {sys}" : null,
            $"貯水率: {NumOrMissing(NumOf(o, "storageRate"), "%")}",
            $"貯水位: {NumOrMissing(NumOf(o, "storageLevel"), "m")}",
            $"全流入量: {NumOrMissing(NumOf(o, "inflow"), "m³/s")}",
            $"全放流量: {NumOrMissing(NumOf(o, "outflow"), "m³/s")}");
        string title = $"{StrOf(o, "name") ?? ""}（{StrOf(o, "riverName") ?? ""}） {(discharging ? "放流中" : "放流停止")}";
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, new List<string> { "値は速報値（未精査）です。" },
            ObservedText(StrOf(o, "observedAt")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent HeatGeneric(JsonNode o, A2sEvent ev)
    {
        int level = IntOf(o, "level") ?? 0;
        string color = HeatColorHex(level);
        var targets = new List<string>();
        if (Child(o, "target1") is { } t1 && (IntOf(t1, "flag") ?? 0) >= 1)
            targets.Add($"当日（{StrOf(t1, "date") ?? ""}）");
        if (Child(o, "target2") is { } t2 && (IntOf(t2, "flag") ?? 0) >= 1)
            targets.Add($"翌日（{StrOf(t2, "date") ?? ""}）");
        string? wbgt = NumOf(o, "maxWbgt") is { } w
            ? $"日最高WBGT: {NumText(w)}"
                + (StrOf(o, "maxWbgtStation") is { } ws && ws.Length > 0 ? $"（{ws}）" : "")
            : null;
        string meta = MetaLine(
            $"都道府県: {StrOf(o, "prefName") ?? ""}",
            targets.Count > 0 ? $"対象日: {string.Join(" / ", targets)}" : null,
            wbgt);
        string title = $"{StrOf(o, "levelName") ?? ""} {StrOf(o, "areaName") ?? ""}".Trim();
        if (BoolOf(o, "released") == true) title += "（解除）";
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, new List<string>(), AnnouncedText(StrOf(o, "reportDatetime")),
            SourceTextFor(ev.Kind));
    }

    private static GenericEvent EvacuationGeneric(JsonNode o, A2sEvent ev)
    {
        string? status = StrOf(o, "status");
        bool lifted = status == "lifted";
        int? maxLevel = IntOf(o, "maxLevel");
        string color = EvacuationColorHex(status, maxLevel);
        string prefName = StrOf(o, "prefName") ?? "";
        string place = $"{prefName}{StrOf(o, "cityName") ?? ""}";
        string title = lifted ? $"避難情報 解除 {place}" : $"避難情報 {place}";
        bool official = BoolOf(o, "official") == true;
        var lines = new List<string>();
        if (!official)
            lines.Add("⚠️ 非公式ソース: この情報は公式ポータル由来ではありません。"
                + "避難の判断は自治体・都道府県の公式発表を確認してください");
        if (StrOf(o, "headline") is { } h && h.Length > 0) lines.Add(h);
        var metaParts = new List<string?>();
        if (!lifted && maxLevel is { } ml) metaParts.Add($"警戒レベル: {EvacuationLevelLabel(ml)}");
        if (IntOf(o, "totalHouseholds") is { } th)
            metaParts.Add($"対象世帯数: {th.ToString("N0", CultureInfo.InvariantCulture)}世帯");
        if (IntOf(o, "totalPeople") is { } tppl)
            metaParts.Add($"対象人数: {tppl.ToString("N0", CultureInfo.InvariantCulture)}人");
        // 📋 対象地区は Bot と同じく先頭10地区 + 「ほかN地区」
        var districts = new List<string>();
        if (ArrOf(o, "districts") is { } arr)
        {
            foreach (var d in arr)
            {
                string name = StrOf(d, "name") ?? "";
                if (name.Length == 0) continue;
                districts.Add(StrOf(d, "category") is { } cat && cat.Length > 0
                    ? $"{name}（{cat}）" : name);
            }
        }
        if (districts.Count > 0)
        {
            var shown = districts.Take(EvacuationDistrictLimit).ToList();
            int rest = districts.Count - shown.Count;
            lines.Add($"対象地区（{districts.Count}地区）: {string.Join("、", shown)}"
                + (rest > 0 ? $" ほか{rest}地区" : ""));
        }
        string sourceLabel = EvacuationSourceLabel(official, prefName);
        string source = StrOf(o, "sourceUrl") is { } url && url.Length > 0
            ? $"出典: {sourceLabel}（{url}）｜A.A.S 編集電文"
            : $"出典: {sourceLabel}｜A.A.S 編集電文";
        string timeText = AnnouncedText(StrOf(o, "announcedAt") ?? StrOf(o, "time"));
        return new GenericEvent(ev.Kind, ev.Key, title, color,
            lifted ? "ok" : LevelForColor(color),
            MetaLine(metaParts.ToArray()), lines, timeText, source);
    }

    private static GenericEvent QuakeAdvisoryGeneric(JsonNode o, A2sEvent ev)
    {
        string? category = StrOf(o, "category");
        string? keyword = StrOf(o, "keyword");
        string color = QuakeAdvisoryColorHex(category, keyword);
        string title = StrOf(o, "title") ?? "";
        if (title.Length == 0) title = QuakeAdvisoryCategoryLabel(category);
        string meta = MetaLine(
            $"種別: {QuakeAdvisoryCategoryLabel(category)}",
            keyword is { Length: > 0 } ? $"キーワード: {keyword}" : null,
            StrOf(o, "office") is { } office && office.Length > 0 ? $"発表官署: {office}" : null);
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, TextLines(StrOf(o, "headline"), StrOf(o, "text")),
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent WeatherInfoGeneric(JsonNode o, A2sEvent ev)
    {
        string? category = StrOf(o, "category");
        string color = WeatherInfoColorHex(category);
        string title = StrOf(o, "title") ?? "";
        if (title.Length == 0) title = "気象情報";
        var areas = StrListOf(o, "areas");
        string meta = MetaLine(
            category is { Length: > 0 } ? $"分類: {category}" : null,
            areas.Count > 0 ? $"対象地域: {string.Join("、", areas)}" : null,
            StrOf(o, "office") is { } office && office.Length > 0 ? $"発表官署: {office}" : null);
        return new GenericEvent(ev.Kind, ev.Key, title, color, LevelForColor(color),
            meta, TextLines(StrOf(o, "headline"), StrOf(o, "text")),
            AnnouncedText(StrOf(o, "reportDatetime")), SourceTextFor(ev.Kind));
    }

    private static GenericEvent PowerOutageGeneric(JsonNode o, A2sEvent ev)
    {
        string? status = StrOf(o, "status");
        bool recovered = status == "recovered";
        string color = PowerOutageColorHex(status, IntOf(o, "totalHouseholds"));
        string prefName = StrOf(o, "prefName") ?? "";
        string utilityName = StrOf(o, "utilityName") ?? "";
        string title = recovered ? $"停電復旧 {prefName}" : $"停電情報 {prefName}";
        var lines = new List<string>();
        if (recovered)
        {
            lines.Add("県内の停電は復旧しました。");
        }
        else
        {
            // 🏙️ 停電中の市区町村は Bot と同じく先頭15件 + 「ほかN市区町村」。
            // 地区別内訳 (districts) がある市区町村は地区名・戸数も落とさず併記する
            var municipalities = new List<string>();
            if (ArrOf(o, "municipalities") is { } arr)
            {
                foreach (var m in arr)
                {
                    string name = StrOf(m, "name") ?? "";
                    if (name.Length == 0) continue;
                    string line = StrOf(m, "householdsLabel") is { } label && label.Length > 0
                        ? $"{name}: {label}" : name;
                    var districts = new List<string>();
                    if (ArrOf(m, "districts") is { } darr)
                    {
                        foreach (var d in darr)
                        {
                            string dname = StrOf(d, "name") ?? "";
                            if (dname.Length == 0) continue;
                            districts.Add(StrOf(d, "householdsLabel") is { } dlabel && dlabel.Length > 0
                                ? $"{dname} {dlabel}" : dname);
                        }
                    }
                    if (districts.Count > 0)
                        line += $"（地区別: {string.Join("、", districts)}）";
                    municipalities.Add(line);
                }
            }
            if (municipalities.Count > 0)
            {
                var shown = municipalities.Take(PowerOutageMunicipalityLimit).ToList();
                int rest = municipalities.Count - shown.Count;
                lines.Add($"停電中の市区町村（{municipalities.Count}件）: "
                    + string.Join("、", shown) + (rest > 0 ? $" ほか{rest}市区町村" : ""));
            }
        }
        string transitionLabel = PowerOutageTransitionLabel(StrOf(o, "transition"));
        string meta = MetaLine(
            utilityName.Length > 0 ? $"事業者: {utilityName}" : null,
            !recovered && StrOf(o, "totalHouseholdsLabel") is { } total && total.Length > 0
                ? $"停電戸数（合計）: {total}" : null,
            transitionLabel.Length > 0 ? $"状況: {transitionLabel}" : null);
        // 📡 出典は事業者の公開ページ (気象庁ではない) のため、
        // 避難情報と同じく変換側で組み立てる
        string source = StrOf(o, "sourceUrl") is { } url && url.Length > 0
            ? $"出典: {utilityName} 停電情報（{url}）｜A.A.S 編集電文"
            : $"出典: {utilityName} 停電情報｜A.A.S 編集電文";
        // 🕐 時刻は出典データの時点であり、発表・発生とは呼ばない
        string timeText = StrOf(o, "reportedAt") is { } reported && reported.Length > 0
            ? $"出典時点: {reported}" : "";
        return new GenericEvent(ev.Kind, ev.Key, title, color,
            recovered ? "ok" : LevelForColor(color), meta, lines, timeText, source);
    }

    private static GenericEvent TelecomOutageGeneric(JsonNode o, A2sEvent ev)
    {
        string? status = StrOf(o, "status");
        bool recovered = status == "recovered";
        string color = TelecomOutageColorHex(status);
        string carrierName = StrOf(o, "carrierName") ?? "";
        string title = recovered ? $"通信障害復旧 {carrierName}" : $"通信障害情報 {carrierName}";
        var lines = new List<string>();
        if (recovered)
        {
            lines.Add("通信障害は復旧しました。");
        }
        else
        {
            if (StrOf(o, "detail") is { } detail && detail.Length > 0) lines.Add(detail);
            // 📍 影響エリアは停電情報の市区町村と同じく先頭15件 +
            // 「ほかN件」。ドコモはエリアごと (都道府県ごと) の状態が
            // あるため、状態ラベルを併記して落とさない
            var areas = new List<string>();
            if (ArrOf(o, "areas") is { } arr)
            {
                foreach (var a in arr)
                {
                    string name = StrOf(a, "name") ?? "";
                    if (name.Length == 0) continue;
                    string areaLabel = TelecomOutageStatusLabel(StrOf(a, "status"));
                    areas.Add(areaLabel.Length > 0 ? $"{name}（{areaLabel}）" : name);
                }
            }
            if (areas.Count > 0)
            {
                var shown = areas.Take(TelecomOutageAreaLimit).ToList();
                int rest = areas.Count - shown.Count;
                lines.Add($"影響エリア（{areas.Count}件）: "
                    + string.Join("、", shown) + (rest > 0 ? $" ほか{rest}件" : ""));
            }
        }
        string statusLabel = TelecomOutageStatusLabel(status);
        string meta = MetaLine(
            carrierName.Length > 0 ? $"事業者: {carrierName}" : null,
            statusLabel.Length > 0 ? $"状態: {statusLabel}" : null,
            StrOf(o, "startedAt") is { } started && started.Length > 0
                ? $"発生時刻: {started}" : null,
            recovered && StrOf(o, "endedAt") is { } ended && ended.Length > 0
                ? $"復旧時刻: {ended}" : null);
        // 📡 出典は事業者の公開ページ (気象庁ではない) のため、
        // 停電情報と同じく変換側で組み立てる
        string source = StrOf(o, "sourceUrl") is { } url && url.Length > 0
            ? $"出典: {carrierName} 通信障害情報（{url}）｜A.A.S 編集電文"
            : $"出典: {carrierName} 通信障害情報｜A.A.S 編集電文";
        // 🕐 時刻は出典データの時点であり、発表・発生とは呼ばない。
        // 出典時点 (reportedAt) が無い事業者 (ドコモ) では代表時刻
        // (time) へ倒す
        string? timeSource = StrOf(o, "reportedAt") ?? StrOf(o, "time");
        string timeText = timeSource is { Length: > 0 } ? $"出典時点: {timeSource}" : "";
        return new GenericEvent(ev.Kind, ev.Key, title, color,
            recovered ? "ok" : LevelForColor(color), meta, lines, timeText, source);
    }

    private static GenericEvent RoadClosureGeneric(JsonNode o, A2sEvent ev)
    {
        string? status = StrOf(o, "status");
        bool lifted = status == "lifted";
        string color = lifted ? RoadClosureLiftedColorHex : RoadClosureColorHex;
        string title = StrOf(o, "title") ?? "";
        if (title.Length == 0)
            title = $"{StrOf(o, "roadName") ?? ""} {StrOf(o, "section") ?? ""} 通行止".Trim();
        if (lifted) title += "（解除）";
        // 🛣️ 路線表記は路線番号 (E5 等) があれば併記する
        string road = StrOf(o, "roadName") ?? "";
        if (StrOf(o, "routeCode") is { } rc && rc.Length > 0) road = $"{road}（{rc}）";
        string causeText = StrOf(o, "causeText") ?? "";
        string categoryLabel = RoadClosureCategoryLabel(StrOf(o, "category"));
        string cause = causeText.Length > 0 && causeText != categoryLabel
            ? $"{causeText}（{categoryLabel}）" : (causeText.Length > 0 ? causeText : categoryLabel);
        string classLabel = RoadClosureClassLabel(StrOf(o, "roadClass"));
        string meta = MetaLine(
            StrOf(o, "prefecture") is { } pref && pref.Length > 0 ? $"都道府県: {pref}" : null,
            road.Length > 0 ? $"路線: {road}" : null,
            StrOf(o, "section") is { } sec && sec.Length > 0 ? $"区間: {sec}" : null,
            StrOf(o, "direction") is { } dir && dir.Length > 0 ? $"方向: {dir}" : null,
            cause.Length > 0 ? $"原因: {cause}" : null,
            classLabel.Length > 0 ? $"道路種別: {classLabel}" : null,
            StrOf(o, "administrator") is { } admin && admin.Length > 0 ? $"管理者: {admin}" : null,
            NumOf(o, "lengthKm") is { } len ? $"規制延長: {NumText(len)}km" : null);
        var lines = new List<string>();
        // 🕐 規制期間は開始〜解除予定 (未定は「未定」と明示する)。
        // RSS 由来は開始日時が無いため期間行自体を出さない
        if (StrOf(o, "startedAt") is { } started && started.Length > 0)
            lines.Add($"規制期間: {started} 〜 "
                + (StrOf(o, "liftPlannedAt") is { } planned && planned.Length > 0 ? planned : "未定"));
        if (BoolOf(o, "winter") == true) lines.Add("冬期通行規制（冬期通行止め）です。");
        if (StrOf(o, "note") is { } note && note.Length > 0) lines.Add($"備考: {note}");
        // 📡 出典は国土交通省の道路情報提供システム / NEXCO東日本の
        // 発表 (気象庁ではない) のため、停電情報と同じく変換側で組み立てる
        string sourceName = StrOf(o, "provider") == "nexco-east-rss"
            ? "NEXCO東日本 発表" : "国土交通省 道路情報提供システム";
        string source = StrOf(o, "sourceUrl") is { } url && url.Length > 0
            ? $"出典: {sourceName}（{url}）｜A.A.S 編集電文"
            : $"出典: {sourceName}｜A.A.S 編集電文";
        // 🕐 時刻ラベルは種別の性質で決める: MLIT 由来は規制開始
        // 日時、RSS 由来は発表時刻。発生時刻とは呼ばない
        string timeText = StrOf(o, "startedAt") is { } st && st.Length > 0
            ? $"規制開始時刻: {st}"
            : StrOf(o, "announcedAt") is { } an && an.Length > 0 ? $"発表時刻: {an}" : "";
        return new GenericEvent(ev.Kind, ev.Key, title, color,
            lifted ? "ok" : LevelForColor(color), meta, lines, timeText, source);
    }

    private static List<string> StrListOf(JsonNode node, string key)
        => ArrOf(node, key) is { } arr
            ? arr.Select(x => StrOf(x)).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList()
            : new List<string>();

    // ----------------------------------------
    // 🖥️ 表示セクション・🔔 通知候補への変換
    // ----------------------------------------
    private static readonly IReadOnlyDictionary<string, string> GenericEmojis =
        new Dictionary<string, string>
        {
            ["flood"] = "🌊", ["sediment"] = "🏔️", ["tornado"] = "🌪️",
            ["record-rain"] = "🌧️", ["linear-rain"] = "🌧️", ["volcano"] = "🌋",
            ["river"] = "🏞️", ["dam"] = "🏞️", ["heat"] = "🌡️", ["evacuation"] = "🏃",
            ["quake-advisory"] = "🌏", ["weather-info"] = "🌦️", ["power-outage"] = "🔌",
            ["telecom-outage"] = "📶", ["road-closure"] = "🛣️",
        };

    /// <summary>汎用イベントを表示セクションにする (本文は
    /// メタ行 → 本文行 → 時刻行 → 出典行の順)</summary>
    public static Section A2sGenericSection(GenericEvent g)
    {
        var parts = new List<string>();
        if (g.Meta.Length > 0) parts.Add(g.Meta);
        parts.AddRange(g.Lines);
        if (g.TimeText.Length > 0) parts.Add(g.TimeText);
        parts.Add(g.SourceText);
        string emoji = GenericEmojis.TryGetValue(g.Kind, out var e) ? e : "📢";
        return new Section($"{emoji} {g.Title}", string.Join("\n", parts), g.Level);
    }

    /// <summary>A.A.S イベントから表示セクションを直接作る (汎用種別以外は null)</summary>
    public static Section? A2sGenericSection(A2sEvent ev)
        => A2sGenericEvent(ev) is { } g ? A2sGenericSection(g) : null;

    /// <summary>保持中の汎用種別セクション (新しい順)</summary>
    public static List<Section> A2sGenericSectionsSnapshot()
        => A2sSnapshotOfKinds(IsGenericKind)
            .Select(A2sGenericSection).Where(s => s is not null).Select(s => s!).ToList();

    /// <summary>汎用種別の通知候補を作る。ID は種別+キーで安定させる</summary>
    public static NotifyCandidate? A2sGenericCandidate(A2sEvent ev)
    {
        var g = A2sGenericEvent(ev);
        if (g is null) return null;
        var section = A2sGenericSection(g);
        return new NotifyCandidate(ev.Kind, $"generic:{ev.Kind}:{ev.Key}",
            section.Title, section.Body, 0, g.Level);
    }

    /// <summary>保持中の汎用種別の通知候補 (新しい順)</summary>
    public static List<NotifyCandidate> A2sGenericCandidatesSnapshot()
        => A2sSnapshotOfKinds(IsGenericKind)
            .Select(A2sGenericCandidate).Where(c => c is not null).Select(c => c!).ToList();
}
