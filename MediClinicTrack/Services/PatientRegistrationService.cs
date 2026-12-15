using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MediClinicTrack.Services;

// Rules for a Receptionist registering a patient:
// - a National ID number is exactly 9 digits (spaces are ignored); passports are free text
// - IdType + IdNumber must not already be registered (no duplicate patients)
// - the email must not already have an account
// - the new account gets the Patient role (never a staff role) and MustChangePassword = true
// - the account has NO password: the patient sets their own through a one-time link
//   (the same 15-minute, one-use link staff get), so the Receptionist never knows it
// - the account and the Patient record are saved together, or not at all
public class PatientRegistrationService
{
    public const string NationalId = "National ID";
    public const int NationalIdLength = 9;
    public static readonly string[] IdTypes = { NationalId, "Passport" };

    // True for exactly 9 digits 0-9, after spaces are removed. char.IsAsciiDigit, not
    // char.IsDigit: IsDigit also accepts digits from other alphabets (e.g. Arabic-Indic).
    public static bool IsValidNationalId(string normalisedIdNumber) =>
        normalisedIdNumber.Length == NationalIdLength && normalisedIdNumber.All(char.IsAsciiDigit);

    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly SetPasswordTokenProviderOptions _linkOptions;

    public PatientRegistrationService(
        ApplicationDbContext db,
        UserManager<ApplicationUser> users,
        IOptions<SetPasswordTokenProviderOptions> linkOptions)
    {
        _db = db;
        _users = users;
        _linkOptions = linkOptions.Value;
    }

    // Same number typed with spaces or lower case still counts as a duplicate.
    public static string NormaliseIdNumber(string idNumber) =>
        string.Concat(idNumber.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    public async Task<RegistrationResult> RegisterAsync(RegisterPatientViewModel input)
    {
        var result = new RegistrationResult();
        var idNumber = NormaliseIdNumber(input.IdNumber);
        var email = input.Email.Trim();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // --- Checks that need no database ---
        if (!IdTypes.Contains(input.IdType))
            result.AddError(nameof(input.IdType), "Choose an ID type from the list.");

        if (input.IdType == NationalId && idNumber.Length > 0 && !IsValidNationalId(idNumber))
            result.AddError(nameof(input.IdNumber), $"A National ID number is exactly {NationalIdLength} digits, numbers only.");

        if (input.DateOfBirth is { } dob && (dob > today || dob < today.AddYears(-130)))
            result.AddError(nameof(input.DateOfBirth), "Date of birth must be a real date, not in the future.");

        // --- Duplicate checks ---
        if (await _db.Patients.AnyAsync(p => p.IdType == input.IdType && p.IdNumber == idNumber))
            result.AddError(nameof(input.IdNumber), "A patient with this ID type and number is already registered.");

        if (await _users.FindByEmailAsync(email) is not null)
            result.AddError(nameof(input.Email), "An account with this email already exists.");

        if (!result.Succeeded)
            return result;

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            MustChangePassword = true      // no password yet: they set it through their link
        };

        // --- Save account + role + patient record together ---
        // The in-memory test database has no transactions, so only use one on MySQL.
        await using var transaction = _db.Database.IsRelational()
            ? await _db.Database.BeginTransactionAsync()
            : null;

        var created = await _users.CreateAsync(user);   // no password
        if (!created.Succeeded)
        {
            foreach (var error in created.Errors)
                result.AddError(nameof(input.Email), error.Description);
            return result;
        }

        var role = await _users.AddToRoleAsync(user, "Patient");
        if (!role.Succeeded)
            throw new InvalidOperationException("Could not give the new account the Patient role.");

        _db.Patients.Add(new Patient
        {
            FullName = input.FullName.Trim(),
            IdType = input.IdType,
            IdNumber = idNumber,
            DateOfBirth = input.DateOfBirth!.Value,
            MobileNumber = string.IsNullOrWhiteSpace(input.MobileNumber) ? null : input.MobileNumber.Trim(),
            ApplicationUserId = user.Id
        });

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // E.g. another desk saved the same ID a moment earlier (the unique index catches it).
            // Don't leave a login with no patient record behind (check brought over from main).
            // Not committing the transaction rolls back the new login as well when it is disposed.
            _db.ChangeTracker.Clear();
            result.AddError(nameof(input.IdNumber), "We could not save this patient. Check the details and try again.");
            return result;
        }

        if (transaction is not null)
            await transaction.CommitAsync();

        result.UserId = user.Id;
        result.Email = email;
        return result;
    }

    // ---------------- Set-password link ----------------

    // A new one-time link token for a patient who hasn't set their password yet.
    // Changing the security stamp first cancels any older link. Null for anyone else
    // (staff, deactivated accounts, patients who already have a password).
    public async Task<(string Token, DateTimeOffset ExpiresAt)?> CreateSetPasswordTokenAsync(string userId)
    {
        var user = await FindPatientAsync(userId);
        if (user is null || !user.IsActive || !user.MustChangePassword)
            return null;

        await _users.UpdateSecurityStampAsync(user);
        var token = await _users.GenerateUserTokenAsync(user, SetPasswordTokenProvider.ProviderName, SetPasswordTokenProvider.Purpose);
        return (token, DateTimeOffset.UtcNow.Add(_linkOptions.TokenLifespan));
    }

    // What the Receptionist sees on the link page. Never the ID number.
    public async Task<SetupLinkViewModel?> GetLinkViewAsync(string userId, string? link, DateTimeOffset? expiresAt)
    {
        var user = await FindPatientAsync(userId);
        if (user is null)
            return null;

        var patient = await _db.Patients.Where(p => p.ApplicationUserId == user.Id)
            .Select(p => new { p.Id, p.FullName }).FirstOrDefaultAsync();
        return new SetupLinkViewModel
        {
            UserId = user.Id,
            DisplayName = patient?.FullName ?? user.Email!,
            Email = user.Email!,
            Role = "Patient",
            Link = link,
            ExpiresAt = expiresAt,
            CanMakeNewLink = user.IsActive && user.MustChangePassword,
            BookForPatientId = user.IsActive ? patient?.Id : null
        };
    }

    // Only Patient-role accounts: a Receptionist must never make a link for a staff account.
    private async Task<ApplicationUser?> FindPatientAsync(string userId)
    {
        var user = await _users.FindByIdAsync(userId);
        return user is not null && await _users.IsInRoleAsync(user, "Patient") ? user : null;
    }
}

public class RegistrationResult
{
    private readonly List<(string Field, string Message)> _errors = new();

    public bool Succeeded => _errors.Count == 0;

    // Set when an account was created.
    public string? UserId { get; set; }
    public string? Email { get; set; }
    public IReadOnlyList<(string Field, string Message)> Errors => _errors;

    public void AddError(string field, string message) => _errors.Add((field, message));
}
