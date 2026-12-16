using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

/// <summary>文本框、类型选择器与旧版 type: 查询使用同一套解析和排序。</summary>
internal sealed record ContentBrowserQuery(string[] Terms, ContentAssetKind? Kind, bool HasInlineType)
{
    public bool IsFiltered => Kind.HasValue || Terms.Length > 0;

    public static ContentBrowserQuery Parse(string? text, string? selectedType)
    {
        var terms = new List<string>();
        var kind = ReadKind(selectedType);
        bool hasType = false;
        foreach (var word in (text ?? "").Split([' ', '\t', '/', '\\', '\r', '\n'],
                     StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.StartsWith("type:", StringComparison.OrdinalIgnoreCase) && ReadKind(word[5..]) is { } type)
            {
                kind = type;
                hasType = true;
            }
            else terms.Add(word);
        }
        return new(terms.ToArray(), kind, hasType);
    }

    private static ContentAssetKind? ReadKind(string? value) => value?.ToLowerInvariant() switch
    {
        "script" or "脚本" => ContentAssetKind.Script,
        "function" or "functionlibrary" or "函数库" => ContentAssetKind.FunctionLibrary,
        "folder" or "文件夹" => ContentAssetKind.Folder,
        _ => null
    };

    public IEnumerable<ContentAssetViewModel> Find(ContentBrowserIndex index, string? folder)
    {
        if (!IsFiltered)
            return index.ChildrenByParent[folder].OrderByDescending(a => a.IsFolder)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);

        return index.SearchEntries
            .Where(e => (Kind is null || e.Asset.Kind == Kind) && index.IsInScope(e.Asset, folder))
            .Select(e => (Entry: e, Score: Rank(e)))
            .Where(hit => hit.Score >= 0)
            .OrderBy(hit => hit.Score)
            .ThenByDescending(hit => hit.Entry.Asset.IsFolder)
            .ThenBy(hit => hit.Entry.Path, StringComparer.CurrentCultureIgnoreCase)
            .Select(hit => hit.Entry.Asset);
    }

    private int Rank(ContentAssetSearchEntry entry)
    {
        int rank = 0;
        foreach (string term in Terms)
        {
            if (entry.Asset.Name.Equals(term, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Asset.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) rank += 1;
            else if (entry.SearchableText.Contains(term, StringComparison.OrdinalIgnoreCase)) rank += 2;
            else if (IsSubsequence(entry.SearchableText, term)) rank += 3;
            else return -1;
        }
        return rank;
    }

    private static bool IsSubsequence(string text, string term)
    {
        int i = 0;
        foreach (char c in text)
            if (char.ToUpperInvariant(c) == char.ToUpperInvariant(term[i]) && ++i == term.Length)
                return true;
        return false;
    }
}
