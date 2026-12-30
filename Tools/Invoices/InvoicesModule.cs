using System.Windows.Controls;
using Tooliko.Core;

namespace Tooliko.Tools.Invoices;

/// <summary>Three tools that read the same files, so they are one package.</summary>
public sealed class InvoicesModule : ToolModule
{
    internal static readonly string[] Titles = ["Rename Invoices", "Invoices to Excel", "Invoice Products"];

    public override string Title => "Invoices";

    public override IReadOnlyList<Tool> Tools { get; } =
    [
        ToTool("Rename Invoices", "Name XML, HTML and PDF invoices by date and number", "\uE8AC", () => new RenameView(), "đổi tên doi ten"),
        ToTool("Invoices to Excel", "Check XML invoices and add them up in Excel", "\uE9F9", () => new ReportView(), "xuất xuat bảng kê bang ke VAT thuế thue"),
        ToTool("Invoice Products", "All products of your PDF and XML invoices in one list", "\uE7BF", () => new ProductsView(), "hàng hóa hang hoa sản phẩm san pham items goods line items PDF PO"),
    ];

    private static Tool ToTool(string title, string description, string icon, Func<UserControl> create, string keywords) => new()
    {
        Title = title, Description = description, Icon = icon, Group = ToolGroup.Accounting, FillsWindow = true, Create = create,
        Keywords = "hóa đơn hoa don accountant ke toan kế toán " + keywords, Work = () => Task.FromResult(InvoiceSession.Work(title)),
    };

    public override IReadOnlyDictionary<string, string> Vietnamese => Invoices.Vietnamese.Texts;

    public override UserControl CreateSettings() => new MemoryCard();

    public override void AddToBackup(IDictionary<string, byte[]> files) => InvoiceMemory.AddTo(files);

    public override async Task<int> RestoreAsync(Dictionary<string, byte[]> files)
    {
        await InvoiceMemory.MergeAsync(files);
        return 0;
    }

    public override void TakeSettings(AppSettings backup) => InvoiceSettings.Current.Take(backup.Of<InvoiceSettings>("Invoices"));
}
