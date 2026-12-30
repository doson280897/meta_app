using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>A group as the main page shows it: made by itself from the type of the tools, or by the user.</summary>
public sealed class HomeGroup
{
    /// <summary>What the user made. Null for a type, and for tools without a group.</summary>
    public OwnGroup? Own { get; init; }
    /// <summary>The English name of the type. Empty for tools that the user hasn't put into a group.</summary>
    public string Type { get; init; } = "";
    public required string Icon { get; init; }
    public required IReadOnlyList<Tool> Tools { get; init; }

    /// <summary>A name that is also a type, because the group began as one, follows the language.</summary>
    public string Title => Own is not null ? T(Own.Name) : Type.Length > 0 ? T(Type) : T("Not in a group");

    public bool Closed
    {
        get => Own?.Closed ?? AppSettings.Current.ClosedGroups.Contains(Type);
        set
        {
            if (Own is not null) Own.Closed = value;
            else if (value) AppSettings.Current.ClosedGroups.Add(Type);
            else AppSettings.Current.ClosedGroups.Remove(Type);
            AppSettings.Current.SaveSoon();
        }
    }
}

/// <summary>Which tools are together on the main page. Every change is saved.</summary>
public static class HomeGroups
{
    public static readonly IReadOnlyList<string> Icons = ["\uE8B7", "\uE735", "\uE821", "\uE8EF", "\uE8B9", "\uE714", "\uE8D6", "\uE716", "\uE774", "\uE7FC", "\uE80F", "\uE8A5", "\uE90F", "\uE943", "\uEB51", "\uE7BE"];

    public static bool AreOwn => AppSettings.Current.UseOwnGroups && AppSettings.Current.OwnGroups is not null;

    /// <summary>Raised after the user changed something.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<HomeGroup> Read()
    {
        if (!AreOwn) return [.. ToolCatalog.Tools.GroupBy(t => t.Group!).Select(g => new HomeGroup { Type = g.Key.Title, Icon = g.Key.Icon, Tools = [.. g] })];
        var free = ToolCatalog.Tools.ToDictionary(t => t.Title);
        List<HomeGroup> groups = [];
        foreach (var own in AppSettings.Current.OwnGroups!)
        {
            List<Tool> tools = [];
            foreach (var title in own.Tools) if (free.Remove(title, out var tool)) tools.Add(tool);
            groups.Add(new() { Own = own, Icon = own.Icon, Tools = tools });
        }
        // Such as a tool that was just downloaded.
        if (free.Count > 0) groups.Add(new() { Icon = "\uE71D", Tools = [.. ToolCatalog.Tools.Where(t => free.ContainsKey(t.Title))] });
        return groups;
    }

    /// <summary>The tools in the order the main page shows them.</summary>
    public static IReadOnlyList<Tool> InOrder => [.. Read().SelectMany(g => g.Tools)];

    /// <summary>Changes between groups by type and the user's own ones. These begin as a copy of the types, so there is something to move.</summary>
    public static void UseOwn(bool own)
    {
        var settings = AppSettings.Current;
        if (own && settings.OwnGroups is not { Count: > 0 })
        {
            settings.UseOwnGroups = false;
            settings.OwnGroups = [.. Read().Select(g => new OwnGroup { Name = g.Type, Icon = g.Icon, Closed = g.Closed, Tools = [.. g.Tools.Select(t => t.Title)] })];
        }
        settings.UseOwnGroups = own;
        Save();
    }

    /// <param name="index">The place among the tools that the group shows, without the one that moves.</param>
    /// <param name="to">Null takes it out of its group.</param>
    public static void Move(Tool tool, OwnGroup? to, int index = int.MaxValue)
    {
        if (AppSettings.Current.OwnGroups is not { } groups) return;
        var shown = to is null ? [] : Read().First(g => g.Own == to).Tools.Where(t => t != tool).ToList();
        foreach (var group in groups) group.Tools.Remove(tool.Title);
        // Tools that aren't on this PC now are still in the list, between the others.
        to?.Tools.Insert(index < shown.Count ? to.Tools.IndexOf(shown[Math.Max(0, index)].Title) : to.Tools.Count, tool.Title);
        Save();
    }

    /// <param name="index">The place among the other groups.</param>
    public static void Move(OwnGroup group, int index)
    {
        if (AppSettings.Current.OwnGroups is not { } groups || !groups.Remove(group)) return;
        groups.Insert(Math.Clamp(index, 0, groups.Count), group);
        Save();
    }

    public static OwnGroup Add(string name, string icon, Tool? first = null)
    {
        var group = new OwnGroup { Name = name, Icon = icon };
        (AppSettings.Current.OwnGroups ??= []).Add(group);
        if (first is null) Save();
        else Move(first, group);
        return group;
    }

    public static void Rename(OwnGroup group, string name, string icon)
    {
        (group.Name, group.Icon) = (name, icon);
        Save();
    }

    /// <summary>The tools stay on the main page, without a group.</summary>
    public static void Delete(OwnGroup group)
    {
        AppSettings.Current.OwnGroups?.Remove(group);
        Save();
    }

    private static void Save()
    {
        AppSettings.Current.SaveSoon();
        Changed?.Invoke();
    }
}
