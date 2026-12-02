using Microsoft.AspNetCore.Http;

namespace CloudMart.BuildingBlocks.Security;

public sealed class CurrentUser(IHttpContextAccessor accessor)
{
    private readonly ClaimsPrincipalAccessor _principal = new(accessor);

    public bool IsAuthenticated => _principal.Value?.Identity?.IsAuthenticated == true;

    public string? Id => _principal.Value?.GetUserId();

    public string? Email => _principal.Value?.GetEmail();

    public string? Name => _principal.Value?.GetDisplayName();

    public string? Role => _principal.Value?.GetRole();

    public bool IsAdmin => string.Equals(Role, "Admin", StringComparison.OrdinalIgnoreCase);

    public string RequireId() =>
        Id ?? throw new UnauthorizedAccessException("Authenticated user id was not found in the token.");

    private sealed class ClaimsPrincipalAccessor(IHttpContextAccessor accessor)
    {
        public System.Security.Claims.ClaimsPrincipal? Value => accessor.HttpContext?.User;
    }
}
