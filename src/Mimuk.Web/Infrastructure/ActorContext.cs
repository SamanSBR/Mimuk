using System.Security.Claims;

namespace Mimuk.Web.Infrastructure;

public interface IActorContext
{
    Guid UserId { get; }
    bool IsAdministrator { get; }
}

public sealed class HttpActorContext(IHttpContextAccessor accessor) : IActorContext
{
    public Guid UserId => Guid.TryParse(accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : throw new UnauthorizedAccessException("A signed-in account is required.");

    public bool IsAdministrator => accessor.HttpContext?.User.IsInRole("Administrator") == true;
}
