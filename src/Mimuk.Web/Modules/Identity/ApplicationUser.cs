using Microsoft.AspNetCore.Identity;

namespace Mimuk.Web.Modules.Identity;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsSuspended { get; set; }
    public string? UiPreferencesJson { get; set; }
}
