using System.ComponentModel.DataAnnotations;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MediClinicTrack.Areas.Identity.Pages.Account.Manage
{
    // Replaces ASP.NET Identity's built-in Change password page so it matches the other
    // sign-in screens. MustChangePasswordMiddleware sends people here when they still have a
    // temporary password (the seeded Admin, and patients registered by Reception).
    // Signed-in users only: the built-in [Authorize] on the Manage folder still applies.
    public class ChangePasswordModel : PageModel
    {
        private readonly UserManager<ApplicationUser> _users;
        private readonly SignInManager<ApplicationUser> _signIn;

        public ChangePasswordModel(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn)
        {
            _users = users;
            _signIn = signIn;
        }

        [BindProperty]
        public InputModel Input { get; set; } = new();

        // e.g. "You must change your password before you can continue." (set by the middleware)
        [TempData]
        public string? StatusMessage { get; set; }

        public bool MustChange { get; private set; }

        public class InputModel
        {
            [Required(ErrorMessage = "Enter your current password.")]
            [DataType(DataType.Password)]
            [Display(Name = "Current password")]
            public string OldPassword { get; set; } = "";

            [Required(ErrorMessage = "Enter a new password.")]
            [DataType(DataType.Password)]
            [Display(Name = "New password")]
            public string NewPassword { get; set; } = "";

            [Required(ErrorMessage = "Type the new password again.")]
            [DataType(DataType.Password)]
            [Compare(nameof(NewPassword), ErrorMessage = "The two passwords do not match.")]
            [Display(Name = "Confirm new password")]
            public string ConfirmPassword { get; set; } = "";
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var user = await _users.GetUserAsync(User);
            if (user is null)
                return Challenge();

            MustChange = user.MustChangePassword;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var user = await _users.GetUserAsync(User);
            if (user is null)
                return Challenge();
            MustChange = user.MustChangePassword;

            if (ModelState.IsValid)
            {
                // AppUserManager clears MustChangePassword when this succeeds.
                var result = await _users.ChangePasswordAsync(user, Input.OldPassword, Input.NewPassword);
                if (result.Succeeded)
                {
                    await _signIn.RefreshSignInAsync(user);
                    return LocalRedirect("~/Dashboard");
                }

                foreach (var error in result.Errors)
                {
                    var field = error.Code == "PasswordMismatch" ? "Input.OldPassword" : "Input.NewPassword";
                    var message = error.Code == "PasswordMismatch" ? "Your current password is not correct." : error.Description;
                    ModelState.AddModelError(field, message);
                }
            }

            // Never send passwords back to the browser.
            Input = new InputModel();
            return Page();
        }
    }
}
