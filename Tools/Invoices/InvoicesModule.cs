using MetaApp.Core;

namespace MetaApp.Tools.Invoices;

/// <summary>Two tools that read the same files, so they share one DLL.</summary>
public sealed class InvoicesModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new("Rename Invoices", "Name XML, HTML and PDF invoices by date and number", "\uE8AC", () => new RenameView(), ToolGroup.Accounting, FillsWindow: true,
            Keywords: "hóa đơn hoa don đổi tên doi ten accountant ke toan kế toán", Work: () => Task.FromResult(InvoiceSession.Work("Rename Invoices", "Invoices to Excel"))),
        new("Invoices to Excel", "Check XML invoices and add them up in Excel", "\uE9F9", () => new ReportView(), ToolGroup.Accounting, FillsWindow: true,
            Keywords: "hóa đơn hoa don xuất xuat bảng kê bang ke accountant ke toan kế toán VAT thuế thue", Work: () => Task.FromResult(InvoiceSession.Work("Invoices to Excel", "Rename Invoices"))),
    ];

    public override IReadOnlyDictionary<string, string> Vietnamese => Invoices.Vietnamese.Texts;

    public override void AddToBackup(IDictionary<string, byte[]> files) => InvoiceMemory.AddTo(files);

    public override async Task<int> RestoreAsync(Dictionary<string, byte[]> files)
    {
        await InvoiceMemory.MergeAsync(files);
        return 0;
    }
}
