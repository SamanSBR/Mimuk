using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Catalog;

public sealed class CatalogService(MimukDbContext db, IActorContext actor)
{
    public async Task<CatalogCategory> CreateCategoryAsync(string name, string slug, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        name = name.Trim();
        slug = slug.Trim().ToLowerInvariant();
        if (name.Length is < 2 or > 120 || slug.Length > 140 || !System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$"))
            throw new DomainRuleException("Enter a category name and a lowercase URL-safe slug.");
        if (await db.Categories.AnyAsync(x => x.Slug == slug, cancellationToken))
            throw new DomainRuleException("That category slug already exists.");
        var category = new CatalogCategory { Name = name, Slug = slug };
        db.Categories.Add(category);
        await db.SaveChangesAsync(cancellationToken);
        return category;
    }
}
