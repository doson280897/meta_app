using Tooliko.Core;

namespace Tooliko.Tables;

/// <summary>What the tools for lists have in common. Each of them is a package of its own.</summary>
public abstract class TableModule : ToolModule
{
    /// <summary>The Vietnamese texts of the tool itself.</summary>
    protected abstract IReadOnlyDictionary<string, string> OwnVietnamese { get; }

    public sealed override IReadOnlyDictionary<string, string> Vietnamese => all ??= Tables.Vietnamese.Texts.Concat(OwnVietnamese).DistinctBy(t => t.Key).ToDictionary();
    private Dictionary<string, string>? all;
}
