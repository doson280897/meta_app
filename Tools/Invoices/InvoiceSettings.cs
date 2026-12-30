using Tooliko.Core;

namespace Tooliko.Tools.Invoices;

/// <summary>The options of the three invoice tools.</summary>
public sealed class InvoiceSettings
{
    public static InvoiceSettings Current => AppSettings.Current.Of<InvoiceSettings>("Invoices");

    /// <summary>How renamed invoices are called, such as {date}_{number}.</summary>
    public string InvoiceNamePattern { get; set; } = "{date}_{number}";
    /// <summary>Rename invoices in their folder instead of saving copies.</summary>
    public bool RenameInvoicesHere { get; set; }
    /// <summary>The user's own default columns. Null means the original ones.</summary>
    public List<string>? InvoiceDefaultColumns { get; set; }
    /// <summary>Columns of the item list in Excel. Null means the default ones.</summary>
    public List<string>? InvoiceColumns { get; set; }
    public bool SheetPerInvoice { get; set; }
    /// <summary>Columns of the list of products. Null: the original ones.</summary>
    public List<string>? ProductColumns { get; set; }
    /// <summary>All products in one list instead of below their invoices.</summary>
    public bool ProductsInOneList { get; set; }
    /// <summary>Show only the invoices until one is clicked.</summary>
    public bool ProductsFolded { get; set; }
    /// <summary>The tax code of the user's company, for telling purchases from sales. Empty finds it by itself.</summary>
    public string OwnTaxCode { get; set; } = "";

    /// <summary>Takes the options from a backup, except what belongs to one PC.</summary>
    public void Take(InvoiceSettings other)
    {
        (InvoiceNamePattern, RenameInvoicesHere) = (other.InvoiceNamePattern, other.RenameInvoicesHere);
        (InvoiceColumns, InvoiceDefaultColumns) = (other.InvoiceColumns, other.InvoiceDefaultColumns);
        (SheetPerInvoice, OwnTaxCode) = (other.SheetPerInvoice, other.OwnTaxCode);
        (ProductColumns, ProductsInOneList, ProductsFolded) = (other.ProductColumns, other.ProductsInOneList, other.ProductsFolded);
    }
}
