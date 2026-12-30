using Tooliko.Core;
using Tooliko.Tables;

namespace Tooliko.Tools.CoupaFast;

public sealed class CoupaFastModule : TableModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new()
        {
            Title = "Compare Coupa and Fast", Description = "Find invoices that are missing or different", Icon = "\uE9D5", Group = ToolGroup.Accounting, FillsWindow = true,
            Keywords = "đối chiếu doi chieu so sánh so sanh hóa đơn hoa don kế toán ke toan accountant reconcile check missing mismatch thiếu lệch Excel", Create = () => new CompareView(),
        },
    ];

    protected override IReadOnlyDictionary<string, string> OwnVietnamese => CoupaFast.Vietnamese.Texts;
}

/// <summary>The options of this tool. They belong to one PC, so a backup doesn't bring them.</summary>
internal sealed class CompareSettings
{
    public static CompareSettings Current => AppSettings.Current.Of<CompareSettings>("CoupaFast");

    /// <summary>The customer list rarely changes, so it is opened again by itself.</summary>
    public string CustomerList { get; set; } = "";
}
