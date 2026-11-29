using System.Security.Claims;

namespace NileShop.Services;

/// <summary>
/// Store staff roles. Administrators run the whole store; content managers only manage the product catalog.
/// Keep these names in sync with <see cref="Data.DbInitializer"/>, which creates the roles on startup.
/// </summary>
public static class StaffRoles
{
    public const string Admin = "Admin";
    public const string ContentManager = "ContentManager";

    /// <summary>Value for <c>[Authorize(Roles = ...)]</c> that admits any staff member.</summary>
    public const string Any = Admin + "," + ContentManager;

    public static bool IsAdmin(this ClaimsPrincipal? principal) => principal?.IsInRole(Admin) == true;

    public static bool IsStaff(this ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true && (principal.IsInRole(Admin) || principal.IsInRole(ContentManager));
}
