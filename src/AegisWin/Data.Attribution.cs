namespace AegisWin;

// ========================================
// 📝 専用種別 (地震・津波・EEW) の出典行
// ========================================
// 📌 汎用種別 (Data.Generic) には種別ごとの出典行があるのに、
// 専用セクション (地震の詳細・津波・EEW) にはイベントごとの出典が
// 無かった (Aegis 系全体統一・段階 5 追補 G-2)。文言のモデルは
// Bot の src/attribution.ts (地震) と他クライアントの出典行
// (津波・EEW) に合わせ、形式は汎用種別と同じ
// 「出典: <機関>｜A.A.S 編集電文」に統一する

public static partial class Data
{
    // 🌍 国外の提供機関の表示名 (Bot の QUAKE_AGENCY_LABELS と同一。
    // EMSC は CC BY 4.0 のクレジット形式で表示する)
    private static readonly Dictionary<string, string> QuakeAgencyLabels = new()
    {
        ["cwa"] = "台湾中央気象署（CWA）",
        ["usgs"] = "アメリカ地質調査所（USGS）",
        ["emsc"] = "EMSC-CSEM",
        ["bmkg"] = "インドネシア気象気候地球物理庁（BMKG）",
    };

    /// <summary>国内の既定表記 (Bot の DOMESTIC_AGENCY_TEXT と同一)</summary>
    public const string DomesticAgencyText = "気象庁・P2P地震情報";

    /// <summary>
    /// 地震の出典表記 (機関名の列挙)。国内は既定表記。国外は
    /// 統合された全経路 (sources) から国外機関を順に拾い、気象庁
    /// 経路 (p2p / dmdss) が混ざれば「気象庁」も併記する。国外
    /// 機関が 1 つも無ければ発表主体である気象庁の既定表記にする
    /// (Bot の quakeAgencyText と同一規則)
    /// </summary>
    public static string QuakeAgencyText(bool foreign, IEnumerable<string> sources)
    {
        if (!foreign) return DomesticAgencyText;
        var ids = sources.ToList();
        if (!ids.Any(id => QuakeAgencyLabels.ContainsKey(id))) return DomesticAgencyText;
        var parts = new List<string>();
        foreach (var id in ids)
        {
            if (QuakeAgencyLabels.TryGetValue(id, out var agency))
            {
                if (!parts.Contains(agency)) parts.Add(agency);
            }
            else if (id is "p2p" or "dmdss")
            {
                if (!parts.Contains("気象庁")) parts.Add("気象庁");
            }
        }
        return string.Join("・", parts);
    }

    /// <summary>地震の詳細末尾の出典行</summary>
    public static string QuakeAttributionLine(bool foreign, IEnumerable<string> sources)
        => $"出典: {QuakeAgencyText(foreign, sources)}｜A.A.S 編集電文";

    /// <summary>津波セクション末尾の出典行</summary>
    public const string TsunamiAttributionLine = "出典: 気象庁・P2P地震情報（津波情報）｜A.A.S 編集電文";

    /// <summary>EEW セクション末尾の出典行 (警報/予報は発表種別に合わせる)</summary>
    public static string EewAttributionLine(bool isWarn)
        => $"出典: 気象庁 緊急地震速報（{(isWarn ? "警報" : "予報")}）｜A.A.S 編集電文";
}
