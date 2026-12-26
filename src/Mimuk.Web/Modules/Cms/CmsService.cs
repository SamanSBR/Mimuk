using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Cms;

public sealed class CmsService(MimukDbContext db, IActorContext actor)
{
    public async Task<CmsBanner?> GetBannerForEditingAsync(string locale, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        var normalized = NormalizeLocale(locale);
        return await db.CmsBanners.AsNoTracking().Where(x => x.Locale == normalized)
            .OrderByDescending(x => x.UpdatedAtUtc).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<CmsBanner?> GetPublishedBannerAsync(string locale, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeLocale(locale);
        return await db.CmsBanners.AsNoTracking().Where(x => x.IsPublished && x.Locale == normalized)
            .OrderByDescending(x => x.UpdatedAtUtc).FirstOrDefaultAsync(cancellationToken)
            ?? await db.CmsBanners.AsNoTracking().Where(x => x.IsPublished && x.Locale == "en")
                .OrderByDescending(x => x.UpdatedAtUtc).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<CmsBanner> SaveBannerAsync(CmsBanner banner, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        banner.Locale = NormalizeLocale(banner.Locale);
        if (string.IsNullOrWhiteSpace(banner.Title) || banner.Title.Length > 180)
            throw new DomainRuleException("Banner title is required and must be 180 characters or fewer.");
        if (string.IsNullOrWhiteSpace(banner.ActionUrl) || !banner.ActionUrl.StartsWith('/') || banner.ActionUrl.StartsWith("//") || banner.ActionUrl.Contains('\\') || banner.ActionUrl.Any(char.IsControl))
            throw new DomainRuleException("Banner action must use an internal path.");
        banner.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var existing = await db.CmsBanners.SingleOrDefaultAsync(x => x.Id == banner.Id, cancellationToken);
        if (existing is null) db.CmsBanners.Add(banner);
        else
        {
            existing.Locale = banner.Locale;
            existing.Eyebrow = banner.Eyebrow;
            existing.Title = banner.Title;
            existing.Body = banner.Body;
            existing.ActionLabel = banner.ActionLabel;
            existing.ActionUrl = banner.ActionUrl;
            existing.IsPublished = banner.IsPublished;
            existing.UpdatedAtUtc = banner.UpdatedAtUtc;
        }
        await db.SaveChangesAsync(cancellationToken);
        return banner;
    }

    private static string NormalizeLocale(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return "en";
        return locale.Trim().ToLowerInvariant() switch
        {
            "en" or "en-us" or "en-gb" => "en",
            "fa" or "fa-ir" => "fa",
            _ => throw new DomainRuleException("Only English and Persian CMS locales are currently supported.")
        };
    }
}
