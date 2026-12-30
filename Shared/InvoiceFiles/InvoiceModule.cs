using System.Windows.Controls;
using Tooliko.Core;

namespace Tooliko.InvoiceFiles;

/// <summary>What the invoice tools have in common. Each of them is a package of its own.</summary>
public abstract class InvoiceModule : ToolModule
{
    protected Tool ToTool(string title, string description, string icon, Func<UserControl> create, string keywords) => new()
    {
        Title = title, Description = description, Icon = icon, Group = ToolGroup.Accounting, FillsWindow = true, Create = create,
        Keywords = "hóa đơn hoa don accountant ke toan kế toán " + keywords, Work = () => Task.FromResult(InvoiceSession.Work(title)),
    };

    /// <summary>The Vietnamese texts of the tool itself.</summary>
    protected abstract IReadOnlyDictionary<string, string> OwnVietnamese { get; }

    public sealed override IReadOnlyDictionary<string, string> Vietnamese => all ??= InvoiceFiles.Vietnamese.Texts.Concat(OwnVietnamese).DistinctBy(t => t.Key).ToDictionary();
    private Dictionary<string, string>? all;

    /// <summary>It uses <see cref="InvoiceMemory"/>, so that belongs to its backup and settings.</summary>
    protected abstract bool Remembers { get; }

    /// <summary>Until 0.4.0, the invoice tools were one package.</summary>
    public sealed override string? Replaces => "Invoices";

    public override UserControl? CreateSettings() => Remembers ? new MemoryCard() : null;

    public override void AddToBackup(IDictionary<string, byte[]> files)
    {
        if (Remembers) InvoiceMemory.AddTo(files);
    }

    public override async Task<int> RestoreAsync(Dictionary<string, byte[]> files)
    {
        if (Remembers) await InvoiceMemory.MergeAsync(files);
        return 0;
    }

    /// <summary>Takes only the options of this tool, because the others may have changed theirs since.</summary>
    protected abstract void Take(InvoiceSettings own, InvoiceSettings backup);

    public sealed override void TakeSettings(AppSettings backup) => Take(InvoiceSettings.Current, backup.Of<InvoiceSettings>(InvoiceSettings.Name));
}
