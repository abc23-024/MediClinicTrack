using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models;

// The form a Receptionist fills in to register a patient. Never a database entity.
public class RegisterPatientViewModel
{
    [Required(ErrorMessage = "Enter the patient's full name.")]
    [StringLength(200, ErrorMessage = "Full name must be 200 characters or fewer.")]
    [Display(Name = "Full name")]
    public string FullName { get; set; } = "";

    [Required(ErrorMessage = "Choose an ID type.")]
    [Display(Name = "ID type")]
    public string IdType { get; set; } = "";

    [Required(ErrorMessage = "Enter the ID number.")]
    [StringLength(50, ErrorMessage = "ID number must be 50 characters or fewer.")]
    [Display(Name = "ID number")]
    public string IdNumber { get; set; } = "";

    [Required(ErrorMessage = "Enter the date of birth.")]
    [DataType(DataType.Date)]
    [Display(Name = "Date of birth")]
    public DateOnly? DateOfBirth { get; set; }

    // Optional + then 7-15 digits or spaces (rule brought over from main's Register page).
    [RegularExpression(@"^\+?[0-9\s]{7,15}$",
        ErrorMessage = "Enter a valid mobile number, for example 71234567 or +267 71234567.")]
    [StringLength(20, ErrorMessage = "Mobile number must be 20 characters or fewer.")]
    [Display(Name = "Mobile number (optional)")]
    public string? MobileNumber { get; set; }

    [Required(ErrorMessage = "Enter the patient's email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [Display(Name = "Email (used to log in)")]
    public string Email { get; set; } = "";

    // No password fields: the patient sets their own password through a one-time link.
}
