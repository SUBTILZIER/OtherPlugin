using System.Text.Json;

namespace AutomationStudioWpf.Runtime;

internal sealed record ImageHit(int X, int Y, int Width, int Height, int CenterX, int CenterY, double Score, double Scale);

internal sealed record ImageRecognitionReport(
    bool Found, double Score, ImageHit[] Hits, int OriginX, int OriginY, int SourceWidth, int SourceHeight,
    string Method, bool Flat, bool Masked, string Reason, double ElapsedMs)
{
    internal string SourceHash { get; init; } = "";
    internal static string Similarity(double score) =>
        score is >= 0.9995 and < 1 ? ">99.9%（非满分）" : $"{score * 100:0.0}%";

    public bool TooLarge => Reason == "template_larger_than_region";
    public string MethodLabel => Flat ? "低纹理 · 颜色" : Masked ? "透明蒙版 · 颜色" :
        Method == "color" ? "颜色" : "结构";
    public string Summary
    {
        get
        {
            if (TooLarge) return "模板大于查找范围，请扩大选区或缩小模板。";
            var score = "相似度 " + Similarity(Score);
            if (!Found) return $"未命中 · {score} · {MethodLabel}";
            var hit = Hits[0];
            var count = Hits.Length > 1 ? $" {Hits.Length} 处" : "";
            var scale = hit.Scale != 1 ? $" · {hit.Scale * 100:0}%" : "";
            return $"已命中{count} · 中心 ({hit.CenterX}, {hit.CenterY}) · {score} · {MethodLabel}{scale}";
        }
    }

    public static ImageRecognitionReport Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var error)) throw new JsonException(error.GetString());
        if (!root.TryGetProperty("found", out var match)) throw new JsonException("缺少命中状态。");
        bool found = match.GetBoolean();
        ImageHit[] hits = [];
        if (found)
        {
            hits = root.TryGetProperty("matches", out var list)
                ? list.EnumerateArray().Take(20).Select(Read).ToArray()
                : [Read(root)];
            if (hits.Length == 0) throw new JsonException("缺少命中位置。");
        }
        return new(found, Number(root, "score"), hits,
            Int(root, "originX"), Int(root, "originY"), Int(root, "sourceWidth"), Int(root, "sourceHeight"),
            Text("method"), Flag("flat"), Flag("masked"), Text("reason"), Number(root, "elapsedMs"))
            { SourceHash = Text("sourceHash") };

        string Text(string key) => root.TryGetProperty(key, out var p) ? p.GetString() ?? "" : "";
        bool Flag(string key) => root.TryGetProperty(key, out var p) && p.GetBoolean();
        static int Int(JsonElement e, string key) => e.TryGetProperty(key, out var p) ? p.GetInt32() : 0;
        static double Number(JsonElement e, string key, double fallback = 0) =>
            e.TryGetProperty(key, out var p) && p.TryGetDouble(out double n) && double.IsFinite(n) ? n : fallback;

        static ImageHit Read(JsonElement e)
        {
            if (!e.TryGetProperty("centerX", out var x) || !e.TryGetProperty("centerY", out var y))
                throw new JsonException("缺少中心坐标。");
            return new(Int(e, "x"), Int(e, "y"), Int(e, "width"), Int(e, "height"),
                x.GetInt32(), y.GetInt32(), Number(e, "score"), Number(e, "scale", 1));
        }
    }
}
