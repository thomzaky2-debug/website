using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace NileShop.Services;

public static class AuthCookieEvents
{
    // Staff (admin and content managers) stay signed in for 30 days per renewal window with
    // sliding expiration and a persistent cookie, instead of the previous 8-hour absolute cap
    // that forced a password + email code several times a day. The security stamp check below
    // still drops every session within 5 minutes of a password, role or sign-out change.
    public static readonly TimeSpan StaffSessionLifetime = TimeSpan.FromDays(30);

    public static Task OnSigningInAsync(CookieSigningInContext context, TimeProvider? clock = null)
    {
        if (context.Principal.IsStaff())
        {
            var now = (clock ?? context.HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
            context.Properties.IsPersistent = true;
            context.Properties.ExpiresUtc = now.Add(StaffSessionLifetime);
        }
        return Task.CompletedTask;
    }

    public static async Task OnValidatePrincipalAsync(CookieValidatePrincipalContext context, TimeProvider? clock = null)
    {
        await SecurityStampValidator.ValidatePrincipalAsync(context);
    }
}
