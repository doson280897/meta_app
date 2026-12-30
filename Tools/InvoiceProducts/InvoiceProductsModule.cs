using Tooliko.Core;
using Tooliko.InvoiceFiles;

namespace Tooliko.Tools.InvoiceProducts;

public sealed class InvoiceProductsModule : InvoiceModule
{
    public InvoiceProductsModule() => Tools = [ToTool("Invoice Products", "All products of your PDF and XML invoices in one list", "\uE7BF", () => new ProductsView(), "hàng hóa hang hoa sản phẩm san pham items goods line items PDF PO")];

    public override IReadOnlyList<Tool> Tools { get; }
    protected override IReadOnlyDictionary<string, string> OwnVietnamese => InvoiceProducts.Vietnamese.Texts;
    protected override bool Remembers => false;
    protected override void Take(InvoiceSettings own, InvoiceSettings backup) => (own.ProductColumns, own.ProductsInOneList, own.ProductsFolded) = (backup.ProductColumns, backup.ProductsInOneList, backup.ProductsFolded);
}
