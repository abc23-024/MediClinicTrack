using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models;

// The form an Admin fills in to create a staff account. Never a database entity.
// There is no email or password field: the work email is generated from the name and role,
// and the staff member sets their own password through a one-time link.
public class CreateStaffViewModel
{
    [Display(Name = "Title (optional)")]
    public string? Title { get; set; }

    [Required(ErrorMessage = "Enter the first name.")]
    [StringLength(50, ErrorMessage = "First name must be 50 characters or fewer.")]
    [RegularExpression(NamePattern, ErrorMessage = "Use letters, spaces, hyphens or apostrophes only.")]
    [Display(Name = "First name")]
    public string FirstName { get; set; } = "";

    [Required(ErrorMessage = "Enter the surname.")]
    [StringLength(50, ErrorMessage = "Surname must be 50 characters or fewer.")]
    [RegularExpression(NamePattern, ErrorMessage = "Use letters, spaces, hyphens or apostrophes only.")]
    [Display(Name = "Surname")]
    public string Surname { get; set; } = "";

    [Required(ErrorMessage = "Choose a role.")]
    [Display(Name = "Role")]
    public string Role { get; set; } = "";

    // A letter, then letters, spaces, hyphens or apostrophes. Letters = A-Z plus accented
    // Latin letters (é, ñ, ö... U+00C0 to U+024F, minus × and ÷).
    // This pattern runs TWICE: on the server (.NET) and in the browser (jQuery validation,
    // JavaScript). Only use regex features both understand: e.g. \p{L} works in .NET but
    // JavaScript reads it as the letter "p", which rejected every normal name.
    public const string NamePattern = @"^[A-Za-zÀ-ÖØ-öø-ɏ][A-Za-zÀ-ÖØ-öø-ɏ '\-]*$";
}

// Admin's Edit details page: title and name only. The work email (their login),
// password, role and active status are deliberately not editable here.
public class EditStaffDetailsViewModel
{
    // Shown on the page, not posted back (the id comes from the URL).
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";

    [Display(Name = "Title (optional)")]
    public string? Title { get; set; }

    [Required(ErrorMessage = "Enter the first name.")]
    [StringLength(50, ErrorMessage = "First name must be 50 characters or fewer.")]
    [RegularExpression(CreateStaffViewModel.NamePattern, ErrorMessage = "Use letters, spaces, hyphens or apostrophes only.")]
    [Display(Name = "First name")]
    public string FirstName { get; set; } = "";

    [Required(ErrorMessage = "Enter the surname.")]
    [StringLength(50, ErrorMessage = "Surname must be 50 characters or fewer.")]
    [RegularExpression(CreateStaffViewModel.NamePattern, ErrorMessage = "Use letters, spaces, hyphens or apostrophes only.")]
    [Display(Name = "Surname")]
    public string Surname { get; set; } = "";
}

// Admin's Change role page.
public class ChangeRoleViewModel
{
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string CurrentRole { get; set; } = "";
    public bool IsSelf { get; set; }

    [Required(ErrorMessage = "Choose a role.")]
    [Display(Name = "New role")]
    public string NewRole { get; set; } = "";
}

// Shown to the Admin after creating an account, or after making a new link.
public class SetupLinkViewModel
{
    public string UserId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Email { get; init; } = "";
    public string Role { get; init; } = "";

    // Null when the link has already been shown once (it is never stored).
    public string? Link { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }

    // True when the link points at this computer (localhost, 127.0.0.1, ::1). That happens
    // when the Admin is using the app on localhost: the link then works on this computer only.
    public bool LinkWorksOnThisComputerOnly =>
        Link is not null && Uri.TryCreate(Link, UriKind.Absolute, out var uri) && uri.IsLoopback;

    // False once the staff member has set their password.
    public bool CanMakeNewLink { get; init; }

    // Reception only: the patient record, set when the account is active, so the page can offer
    // "Book an appointment for this patient". Null on staff pages.
    public int? BookForPatientId { get; init; }
}
