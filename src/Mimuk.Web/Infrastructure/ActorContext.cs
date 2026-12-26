using Microsoft.AspNetCore.Components.Authorization;

namespace Mimuk.Web.Infrastructure;

public interface IActorContext
{
    Task<Guid> GetUserIdAsync();
    Task<bool> IsAdministratorAsync();
}

public sealed class BlazorActorContext(AuthenticationStateProvider authenticationStateProvider) : IActorContext
{
    public async Task<Guid> GetUserIdAsync()
    {
        var user = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        return Guid.TryParse(user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id)
            ? id
            : throw new UnauthorizedAccessException("A signed-in account is required.");
    }

    public async Task<bool> IsAdministratorAsync() =>
        (await authenticationStateProvider.GetAuthenticationStateAsync()).User.IsInRole("Administrator");
}
