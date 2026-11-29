using System.ComponentModel.DataAnnotations;
using NileShop.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
namespace NileShop.Areas.Identity.Pages.Account;
public class LoginModel(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users, AuditService audit, EmailOtp otp, IStringLocalizer<SharedResource> localizer) : PageModel
{
    [BindProperty, Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
    [BindProperty, Required, DataType(DataType.Password), StringLength(128)] public string Password { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var user = await users.FindByEmailAsync(Email.Trim());
        var isAdmin = user is not null && await users.IsInRoleAsync(user, StaffRoles.Admin);
        var isStaff = isAdmin || (user is not null && await users.IsInRoleAsync(user, StaffRoles.ContentManager));
        if(user is not null && isStaff) {
            // Content managers use the same password + one-time-code flow, then land on the catalog.
            var staffHome = isAdmin ? "/Admin/Dashboard" : "/Admin/Products";
            var result = otp.Enabled
                ? await signIn.CheckPasswordSignInAsync(user, Password, lockoutOnFailure: true)
                : await signIn.PasswordSignInAsync(user, Password, isPersistent: true, lockoutOnFailure: true);
            if (otp.Enabled && result.Succeeded)
            {
                var destination = Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : staffHome;
                if (await otp.SendAsync(HttpContext, user, destination, admin: true))
                    return RedirectToAction("Index", "EmailVerification", new { area = "" });
                ModelState.AddModelError("", localizer["Otp_Send_Failed"]);
                return Page();
            }
            if(result.Succeeded){AuthSession.ClearCheckout(HttpContext);HttpContext.User = await signIn.CreateUserPrincipalAsync(user);await audit.LogAsync("STAFF_LOGIN","Identity",$"Staff {user.Email} signed in");return LocalRedirect(!string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)? ReturnUrl! : staffHome);}
        }
        ModelState.AddModelError("",localizer["InvalidLogin"]);return Page();
    }
}
