using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Mimuk.Web.Modules.Identity;

namespace Mimuk.Web.Areas.Identity.Pages.Account;

[AllowAnonymous]
public sealed class LoginModel(SignInManager<ApplicationUser> signInManager) : PageModel
{
    [BindProperty] public LoginInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string ReturnUrl { get; set; } = "/";

    public void OnGet(string? returnUrl = null) => ReturnUrl = SafeLocal(returnUrl);

    public async Task<IActionResult> OnPostAsync()
    {
        ReturnUrl = SafeLocal(ReturnUrl);
        if (!ModelState.IsValid) return Page();
        var result = await signInManager.PasswordSignInAsync(Input.Email, Input.Password, Input.RememberMe, lockoutOnFailure: true);
        if (result.Succeeded) return LocalRedirect(ReturnUrl);
        if (result.IsLockedOut) ModelState.AddModelError(string.Empty, "This account is temporarily locked. Try again in a few minutes.");
        else ModelState.AddModelError(string.Empty, "We couldn’t sign you in with those details.");
        return Page();
    }

    private string SafeLocal(string? url) => !string.IsNullOrWhiteSpace(url) && Url.IsLocalUrl(url) ? url : "/";

    public sealed class LoginInput
    {
        [Required, EmailAddress] public string Email { get; set; } = "";
        [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
        public bool RememberMe { get; set; }
    }
}
