using Microsoft.AspNetCore.Authorization;
using ValuPro.Domain.Security;

namespace ValuPro.Api.Security;

/// <summary>
/// Any member of the firm's own team: a signed-in user holding at least one permission besides the bank portal.
/// Bank staff, and admins who haven't set up two-factor sign-in yet, are not.
/// </summary>
public static class StaffPolicy
{
    public const string Name = "staff";

    public static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireAssertion(ctx => ctx.User.FindAll(Permissions.ClaimType).Any(c => c.Value != Permissions.Portal.Use))
        .Build();
}
