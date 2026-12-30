using Tooliko.Core;

namespace Tooliko.InvoiceFiles;

/// <summary>The options of the invoice tools. They are together under the name that the tools had as one package, so nobody lost theirs.</summary>
public sealed class InvoiceSettings
{
    internal const string Name = "Invoices";
    public static InvoiceSettings Current => AppSettings.Current.Of<InvoiceSettings>(Name);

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
}
