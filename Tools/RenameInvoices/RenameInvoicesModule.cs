using Tooliko.Core;
using Tooliko.InvoiceFiles;

namespace Tooliko.Tools.RenameInvoices;

public sealed class RenameInvoicesModule : InvoiceModule
{
    public RenameInvoicesModule() => Tools = [ToTool("Rename Invoices", "Name XML, HTML and PDF invoices by date and number", "\uE8AC", () => new RenameView(), "đổi tên doi ten")];

    public override IReadOnlyList<Tool> Tools { get; }
    protected override IReadOnlyDictionary<string, string> OwnVietnamese => RenameInvoices.Vietnamese.Texts;
    protected override bool Remembers => true;
    protected override void Take(InvoiceSettings own, InvoiceSettings backup) => (own.InvoiceNamePattern, own.RenameInvoicesHere) = (backup.InvoiceNamePattern, backup.RenameInvoicesHere);
}
