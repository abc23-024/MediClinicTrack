using System.ComponentModel.DataAnnotations;
using System.Text;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace MediClinicTrack.Areas.Identity.Pages.Account
{
    // /Identity/Account/SetPassword?userId=...&code=...
    // Opened from the one-time link an Admin sends a new staff member, or Reception sends a
    // newly registered patient. Anyone with a valid
    // link may open it (they are not signed in yet); the link itself is the proof.
    [AllowAnonymous]
    public class SetPasswordModel : PageModel
    {
        private readonly StaffAccountService _staff;
        private readonly UserManager<Data.ApplicationUser> _users;

        public SetPasswordModel(StaffAccountService staff, UserManager<Data.ApplicationUser> users)
        {
            _staff = staff;
            _users = users;
        }

        [BindProperty(SupportsGet = true)]
        public string? UserId { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? Code { get; set; }

        [BindProperty]
        public InputModel Input { get; set; } = new();

        // Filled when the link is valid.
        public bool LinkIsValid { get; private set; }
        public string DisplayName { get; private set; } = "";
        public string Email { get; private set; } = "";
        public string Role { get; private set; } = "";
        public bool IsPatient => Role == "Patient";

        [TempData]
        public string? LoginStatusMessage { get; set; }

        public class InputModel
        {
            [Required(ErrorMessage = "Enter a new password.")]
            [DataType(DataType.Password)]
            [Display(Name = "New password")]
            public string Password { get; set; } = "";

            [Required(ErrorMessage = "Type the new password again.")]
            [DataType(DataType.Password)]
            [Compare(nameof(Password), ErrorMessage = "The two passwords do not match.")]
            [Display(Name = "Confirm new password")]
            public string ConfirmPassword { get; set; } = "";
        }

        public async Task<IActionResult> OnGetAsync()
        {
            await LoadAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            await LoadAsync();
            if (!LinkIsValid)
                return Page();

            if (ModelState.IsValid)
            {
                var result = await _staff.SetPasswordWithTokenAsync(UserId, Token(), Input.Password);
                if (result.Succeeded)
                {
                    LoginStatusMessage = IsPatient
                        ? "Your password is set. Log in with your email and new password."
                        : "Your password is set. Log in with your work email and new password.";
                    return RedirectToPage("./Login");
                }

                foreach (var error in result.Errors)
                    ModelState.AddModelError("Input.Password", error.Description);
            }

            // Never send the password back to the browser.
            Input = new InputModel();
            return Page();
        }

        private async Task LoadAsync()
        {
            var user = await _staff.CheckSetPasswordTokenAsync(UserId, Token());
            if (user is null)
                return;

            LinkIsValid = true;
            Email = user.Email!;
            DisplayName = StaffAccountService.DisplayName(await _users.GetClaimsAsync(user), user.Email!);
            Role = (await _users.GetRolesAsync(user)).FirstOrDefault() ?? "";
        }

        // The link carries the token Base64Url-encoded so it is safe inside a URL.
        private string? Token()
        {
            if (string.IsNullOrEmpty(Code))
                return null;
            try
            {
                return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(Code));
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
