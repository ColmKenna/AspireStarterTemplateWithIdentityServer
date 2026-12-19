namespace Sales.Web.Pages.Shared;

public sealed record DataTableModel(
    string Caption,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string CssClass = "table",
    bool VisuallyHiddenCaption = true,
    string? AriaLabelledBy = null,
    IReadOnlySet<int>? WrapColumnIndexes = null);
