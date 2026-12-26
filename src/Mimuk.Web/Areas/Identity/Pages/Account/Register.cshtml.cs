using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Mimuk.Web.Modules.Identity;

namespace Mimuk.Web.Areas.Identity.Pages.Account;

[AllowAnonymous]
public sealed class RegisterModel(UserManager<ApplicationUser> users, RoleManager<IdentityRole<Guid>> roles, SignInManager<ApplicationUser> signInManager) : PageModel
{
    [BindProperty] public RegisterInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string ReturnUrl { get; set; } = "/";

    public void OnGet(string? returnUrl = null) => ReturnUrl = SafeLocal(returnUrl);

    public async Task<IActionResult> OnPostAsync()
    {
        ReturnUrl = SafeLocal(ReturnUrl);
        if (!ModelState.IsValid) return Page();
        var user = new ApplicationUser
        {
            UserName = Input.Email.Trim(), Email = Input.Email.Trim(), DisplayName = Input.DisplayName.Trim(),
            EmailConfirmed = false
        };
        var result = await users.CreateAsync(user, Input.Password);
        if (result.Succeeded)
        {
            if (await roles.RoleExistsAsync("Buyer")) await users.AddToRoleAsync(user, "Buyer");
            await signInManager.SignInAsync(user, isPersistent: false);
            return LocalRedirect(ReturnUrl);
        }
        foreach (var error in result.Errors)
            ModelState.AddModelError(error.Code == "DuplicateUserName" ? "Input.Email" : string.Empty, error.Description);
        return Page();
    }

    private string SafeLocal(string? url) => !string.IsNullOrWhiteSpace(url) && Url.IsLocalUrl(url) ? url : "/";

    public sealed class RegisterInput
    {
        [Required, StringLength(100, MinimumLength = 2)] public string DisplayName { get; set; } = "";
        [Required, EmailAddress] public string Email { get; set; } = "";
        [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
        [Required, DataType(DataType.Password), Compare(nameof(Password))] public string ConfirmPassword { get; set; } = "";
    }
}
