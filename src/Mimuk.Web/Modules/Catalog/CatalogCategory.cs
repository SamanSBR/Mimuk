namespace Mimuk.Web.Modules.Catalog;

public sealed class CatalogCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ParentId { get; set; }
    public CatalogCategory? Parent { get; set; }
    public List<CatalogCategory> Children { get; set; } = [];
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}
