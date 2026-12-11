using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Api.Data;
using TaskTracker.Api.Domain;

namespace TaskTracker.Api.Auth;

public sealed class CurrentRoleRequirement(params UserRole[] allowedRoles) : IAuthorizationRequirement
{
    public IReadOnlyCollection<UserRole> AllowedRoles { get; } = allowedRoles;
}

public sealed class CurrentRoleAuthorizationHandler(TaskTrackerDbContext db) : AuthorizationHandler<CurrentRoleRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CurrentRoleRequirement requirement)
    {
        var userIdValue = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdValue, out var userId)) return;

        var role = await db.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => (UserRole?)user.Role)
            .FirstOrDefaultAsync();
        if (role.HasValue && requirement.AllowedRoles.Contains(role.Value))
            context.Succeed(requirement);
    }
}
