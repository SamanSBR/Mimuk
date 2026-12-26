namespace Mimuk.Web.Modules.Cms;

public sealed class CmsBanner
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Locale { get; set; } = "en";
    public string Eyebrow { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string ActionLabel { get; set; } = "";
    public string ActionUrl { get; set; } = "/search";
    public bool IsPublished { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
