using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BolaDetector.Infrastructure;

internal sealed class IdentityEmailCollisionValidator(BolaDbContext context) : IUserValidator<IdentityUser>
{
    public async Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user)
    {
        var normalizedEmail = manager.NormalizeEmail(user.Email);
        if (normalizedEmail is not null && await context.Users.AnyAsync(row =>
            row.Id != user.Id && row.NormalizedEmail == normalizedEmail))
        {
            return IdentityResult.Failed(manager.ErrorDescriber.DuplicateEmail(user.Email!));
        }

        return IdentityResult.Success;
    }
}
