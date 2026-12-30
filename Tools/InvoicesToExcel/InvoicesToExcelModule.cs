using Tooliko.Core;
using Tooliko.InvoiceFiles;

namespace Tooliko.Tools.InvoicesToExcel;

public sealed class InvoicesToExcelModule : InvoiceModule
{
    public InvoicesToExcelModule() => Tools = [ToTool("Invoices to Excel", "Check XML invoices and add them up in Excel", "\uE9F9", () => new ReportView(), "xuất xuat bảng kê bang ke VAT thuế thue")];

    public override IReadOnlyList<Tool> Tools { get; }
    protected override IReadOnlyDictionary<string, string> OwnVietnamese => InvoicesToExcel.Vietnamese.Texts;
    protected override bool Remembers => true;
    protected override void Take(InvoiceSettings own, InvoiceSettings backup) => (own.InvoiceColumns, own.InvoiceDefaultColumns, own.SheetPerInvoice, own.OwnTaxCode)
        = (backup.InvoiceColumns, backup.InvoiceDefaultColumns, backup.SheetPerInvoice, backup.OwnTaxCode);
}
