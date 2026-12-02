using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MediClinicTrack.Services;

// Rules for staff accounts (Admin only):
// - the role must be one of the four staff roles (never Patient: Reception registers patients)
// - the work email is generated from the name (see StaffNames) and made unique with a number
// - the account starts with NO password and MustChangePassword = true; the staff member sets
//   their own password through a one-time link that lasts 15 minutes
// - accounts are deactivated, never deleted
// - every change is written to the audit log (AuditService) in the same transaction
public class StaffAccountService
{
    public static IReadOnlyList<string> StaffRoles => AdminDashboardService.StaffRoles;

    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly SetPasswordTokenProviderOptions _linkOptions;
    private readonly AuditService _audit;

    public StaffAccountService(
        ApplicationDbContext db,
        UserManager<ApplicationUser> users,
        IOptions<SetPasswordTokenProviderOptions> linkOptions,
        AuditService audit)
    {
        _db = db;
        _users = users;
        _linkOptions = linkOptions.Value;
        _audit = audit;
    }

    // The in-memory test database has no transactions, so only use one on MySQL.
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginAsync() =>
        _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;

    public TimeSpan LinkLifetime => _linkOptions.TokenLifespan;

    // ---------------- Create ----------------

    public async Task<RegistrationResult> CreateAsync(CreateStaffViewModel input, string actorUserId)
    {
        var result = new RegistrationResult();
        var firstName = input.FirstName.Trim();
        var surname = input.Surname.Trim();
        var title = string.IsNullOrWhiteSpace(input.Title) ? null : input.Title.Trim();

        // Checked here, not just in the dropdown: a hand-made request could send anything.
        if (!StaffRoles.Contains(input.Role))
            result.AddError(nameof(input.Role), "Choose a staff role from the list.");
        if (title is not null && !StaffNames.Titles.Contains(title))
            result.AddError(nameof(input.Title), "Choose a title from the list.");
        if (StaffNames.LettersOnly(firstName).Length == 0)
            result.AddError(nameof(input.FirstName), "The first name must contain at least one letter A to Z.");
        if (StaffNames.LettersOnly(surname).Length == 0)
            result.AddError(nameof(input.Surname), "The surname must contain at least one letter A to Z.");

        if (!result.Succeeded)
            return result;

        var email = await UniqueEmailAsync(StaffNames.EmailLocalPart(input.Role, firstName, surname));
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            MustChangePassword = true
        };

        await using var transaction = await BeginAsync();

        ThrowIfFailed(await _users.CreateAsync(user), "create the account");   // no password yet
        ThrowIfFailed(await _users.AddToRoleAsync(user, input.Role), "add the role");

        var claims = new List<Claim>
        {
            new(ClaimTypes.GivenName, firstName),
            new(ClaimTypes.Surname, surname)
        };
        if (title is not null)
            claims.Add(new Claim(StaffNames.TitleClaim, title));
        ThrowIfFailed(await _users.AddClaimsAsync(user, claims), "save the name");

        await _audit.RecordAsync(actorUserId, AuditAction.AccountCreated, user.Id,
            $"Created {input.Role} account for {DisplayName(claims, email)} ({email}).");

        if (transaction is not null)
            await transaction.CommitAsync();

        result.UserId = user.Id;
        result.Email = email;
        return result;
    }

    // drmicheals@..., then drmicheals2@..., drmicheals3@... if taken (deactivated accounts count too).
    private async Task<string> UniqueEmailAsync(string localPart)
    {
        for (var n = 1; ; n++)
        {
            var candidate = $"{localPart}{(n == 1 ? "" : n.ToString())}@{StaffNames.EmailDomain}";
            if (await _users.FindByEmailAsync(candidate) is null)
                return candidate;
        }
    }

    // ---------------- Set-password link ----------------

    // Makes a new one-time link token. Changing the security stamp first cancels any older link.
    // Only for active staff who have not yet set their own password.
    // The audit log records THAT a link was made, never the link itself.
    public async Task<(string Token, DateTimeOffset ExpiresAt)?> CreateSetPasswordTokenAsync(string userId, string actorUserId)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !user.IsActive || !user.MustChangePassword || !await IsStaffAsync(user))
            return null;

        await using (var transaction = await BeginAsync())
        {
            await _users.UpdateSecurityStampAsync(user);
            await _audit.RecordAsync(actorUserId, AuditAction.SetPasswordLinkMade, user.Id,
                $"Made a {LinkLifetime.TotalMinutes:0}-minute set-password link for {user.Email}. Any older link stopped working.");
            if (transaction is not null)
                await transaction.CommitAsync();
        }
        var token = await _users.GenerateUserTokenAsync(user, SetPasswordTokenProvider.ProviderName, SetPasswordTokenProvider.Purpose);
        return (token, DateTimeOffset.UtcNow.Add(LinkLifetime));
    }

    // Null when the link is wrong, expired, already used, or the account is deactivated.
    public async Task<ApplicationUser?> CheckSetPasswordTokenAsync(string? userId, string? token)
    {
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token))
            return null;

        var user = await _users.FindByIdAsync(userId);
        if (user is null || !user.IsActive)
            return null;

        var valid = await _users.VerifyUserTokenAsync(user, SetPasswordTokenProvider.ProviderName, SetPasswordTokenProvider.Purpose, token);
        return valid ? user : null;
    }

    // Checks the link again, then sets the password. Setting it changes the security stamp,
    // so the link cannot be used a second time. AppUserManager clears MustChangePassword.
    public async Task<IdentityResult> SetPasswordWithTokenAsync(string? userId, string? token, string password)
    {
        var user = await CheckSetPasswordTokenAsync(userId, token);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Code = "InvalidLink", Description = "This link has expired or has already been used." });

        if (await _users.HasPasswordAsync(user))
        {
            // e.g. the seeded Admin, who has a temporary password from user secrets
            var removed = await _users.RemovePasswordAsync(user);
            if (!removed.Succeeded)
                return removed;
        }
        return await _users.AddPasswordAsync(user, password);
    }

    // ---------------- Read ----------------

    public async Task<SetupLinkViewModel?> GetSetupLinkViewAsync(string userId, string? link, DateTimeOffset? expiresAt)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !await IsStaffAsync(user))
            return null;

        var claims = await _users.GetClaimsAsync(user);
        var roles = await _users.GetRolesAsync(user);
        return new SetupLinkViewModel
        {
            UserId = user.Id,
            DisplayName = DisplayName(claims, user.Email!),
            Email = user.Email!,
            Role = roles.FirstOrDefault() ?? "",
            Link = link,
            ExpiresAt = expiresAt,
            CanMakeNewLink = user.IsActive && user.MustChangePassword
        };
    }

    public static string DisplayName(IEnumerable<Claim> claims, string fallback)
    {
        var list = claims.ToList();
        return StaffNames.DisplayName(
            list.FirstOrDefault(c => c.Type == StaffNames.TitleClaim)?.Value,
            list.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value,
            list.FirstOrDefault(c => c.Type == ClaimTypes.Surname)?.Value,
            fallback);
    }

    private async Task<bool> IsStaffAsync(ApplicationUser user) =>
        (await _users.GetRolesAsync(user)).Any(r => StaffRoles.Contains(r));

    // ---------------- Deactivate / reactivate ----------------

    // Deactivate (isActive = false) or reactivate (true) an account. Accounts are never deleted.
    // Rules:
    // - an Admin cannot deactivate their own account
    // - the last active Admin cannot be deactivated (someone must be able to manage accounts)
    // A deactivated user is signed out at their next request: AppSignInManager rejects
    // inactive users on every request, and the security stamp change kills old cookies.
    public async Task<AccountStatusResult> SetActiveAsync(string userId, bool isActive, string currentAdminId)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null)
            return AccountStatusResult.Fail("That account no longer exists.");

        if (user.IsActive == isActive)
            return AccountStatusResult.Ok(user.Email!, isActive);   // nothing to change

        if (!isActive)
        {
            if (user.Id == currentAdminId)
                return AccountStatusResult.Fail("You cannot deactivate your own account.");

            if (await _users.IsInRoleAsync(user, "Admin"))
            {
                var activeAdmins = (await _users.GetUsersInRoleAsync("Admin")).Count(u => u.IsActive);
                if (activeAdmins <= 1)
                    return AccountStatusResult.Fail("You cannot deactivate the last active Admin.");
            }
        }

        await using var transaction = await BeginAsync();

        user.IsActive = isActive;
        var updated = await _users.UpdateAsync(user);
        if (!updated.Succeeded)
            return AccountStatusResult.Fail("The account could not be updated. Try again.");

        if (!isActive)
            await _users.UpdateSecurityStampAsync(user);

        await _audit.RecordAsync(currentAdminId, isActive ? AuditAction.Reactivated : AuditAction.Deactivated, user.Id,
            isActive ? $"Reactivated {user.Email}: they can log in again."
                     : $"Deactivated {user.Email}: signed out and can no longer log in.");

        if (transaction is not null)
            await transaction.CommitAsync();

        return AccountStatusResult.Ok(user.Email!, isActive);
    }

    // ---------------- Change role (RBAC is assigned by the Admin) ----------------

    // Moves a staff member to another staff role. Rules:
    // - only between the four staff roles (patients are never turned into staff, or back)
    // - an Admin cannot change their own role
    // - the last active Admin cannot be moved out of Admin
    // The change applies on the user's next click: the login is rebuilt from the database on
    // every request (ValidationInterval is zero in Program.cs), so they don't need to log out.
    // Their work email stays the same, because it is what they log in with.
    public async Task<AccountStatusResult> ChangeRoleAsync(string userId, string newRole, string currentAdminId)
    {
        if (!StaffRoles.Contains(newRole))
            return AccountStatusResult.Fail("Choose a staff role from the list.");

        var user = await _users.FindByIdAsync(userId);
        if (user is null || !await IsStaffAsync(user))
            return AccountStatusResult.Fail("That staff account no longer exists.");

        if (user.Id == currentAdminId)
            return AccountStatusResult.Fail("You cannot change your own role. Ask another Admin.");

        var currentRoles = await _users.GetRolesAsync(user);
        if (currentRoles.Count == 1 && currentRoles[0] == newRole)
            return new AccountStatusResult(true, $"{user.Email} is already a {newRole}.");

        if (currentRoles.Contains("Admin") && newRole != "Admin" && user.IsActive)
        {
            var activeAdmins = (await _users.GetUsersInRoleAsync("Admin")).Count(u => u.IsActive);
            if (activeAdmins <= 1)
                return AccountStatusResult.Fail("You cannot move the last active Admin to another role.");
        }

        await using var transaction = await BeginAsync();

        // One role per account: remove whatever they had, then add the new one.
        ThrowIfFailed(await _users.RemoveFromRolesAsync(user, currentRoles), "remove the old role");
        ThrowIfFailed(await _users.AddToRoleAsync(user, newRole), "add the new role");

        var from = string.Join(", ", currentRoles);
        await _audit.RecordAsync(currentAdminId, AuditAction.RoleChanged, user.Id,
            $"Role of {user.Email}: {(from.Length == 0 ? "none" : from)} → {newRole}.");

        if (transaction is not null)
            await transaction.CommitAsync();
        return new AccountStatusResult(true, $"{user.Email} changed from {from} to {newRole}. It applies on their next click.");
    }

    public async Task<ChangeRoleViewModel?> GetChangeRoleViewAsync(string userId, string currentAdminId)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !await IsStaffAsync(user))
            return null;

        var role = (await _users.GetRolesAsync(user)).FirstOrDefault() ?? "";
        return new ChangeRoleViewModel
        {
            UserId = user.Id,
            DisplayName = DisplayName(await _users.GetClaimsAsync(user), user.Email!),
            Email = user.Email!,
            CurrentRole = role,
            NewRole = role,
            IsSelf = user.Id == currentAdminId
        };
    }

    // ---------------- Edit details (title, first name, surname) ----------------

    // Only staff accounts: patient details belong to Reception.
    public async Task<EditStaffDetailsViewModel?> GetEditDetailsViewAsync(string userId)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !await IsStaffAsync(user))
            return null;

        var claims = await _users.GetClaimsAsync(user);
        return new EditStaffDetailsViewModel
        {
            UserId = user.Id,
            Email = user.Email!,
            Role = (await _users.GetRolesAsync(user)).FirstOrDefault() ?? "",
            Title = claims.FirstOrDefault(c => c.Type == StaffNames.TitleClaim)?.Value,
            FirstName = claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value ?? "",
            Surname = claims.FirstOrDefault(c => c.Type == ClaimTypes.Surname)?.Value ?? ""
        };
    }

    // Saves a new title / first name / surname. Rules:
    // - staff accounts only (a patient id gives "no longer exists")
    // - same name checks as Create staff (checked here too, not only in the form)
    // - the work email does NOT change: it is what they log in with, so changing it quietly
    //   would lock them out, and a new email could clash with someone else's
    // The new name shows on their next click (the login is rebuilt every request, see Program.cs).
    public async Task<(RegistrationResult Result, string Message)> UpdateDetailsAsync(string userId, EditStaffDetailsViewModel input, string actorUserId)
    {
        var result = new RegistrationResult();
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !await IsStaffAsync(user))
        {
            result.AddError("", "That staff account no longer exists.");
            return (result, "");
        }

        var firstName = (input.FirstName ?? "").Trim();
        var surname = (input.Surname ?? "").Trim();
        var title = string.IsNullOrWhiteSpace(input.Title) ? null : input.Title.Trim();

        if (title is not null && !StaffNames.Titles.Contains(title))
            result.AddError(nameof(input.Title), "Choose a title from the list.");
        if (StaffNames.LettersOnly(firstName).Length == 0)
            result.AddError(nameof(input.FirstName), "The first name must contain at least one letter A to Z.");
        if (StaffNames.LettersOnly(surname).Length == 0)
            result.AddError(nameof(input.Surname), "The surname must contain at least one letter A to Z.");
        if (!result.Succeeded)
            return (result, "");

        var claims = await _users.GetClaimsAsync(user);
        var oldName = DisplayName(claims, user.Email!);
        var nameClaims = claims.Where(c => c.Type is ClaimTypes.GivenName or ClaimTypes.Surname or StaffNames.TitleClaim).ToList();

        var newClaims = new List<Claim> { new(ClaimTypes.GivenName, firstName), new(ClaimTypes.Surname, surname) };
        if (title is not null)
            newClaims.Add(new Claim(StaffNames.TitleClaim, title));
        var newName = DisplayName(newClaims, user.Email!);

        bool Same(string type) =>
            nameClaims.FirstOrDefault(c => c.Type == type)?.Value == newClaims.FirstOrDefault(c => c.Type == type)?.Value;
        if (Same(ClaimTypes.GivenName) && Same(ClaimTypes.Surname) && Same(StaffNames.TitleClaim))
            return (result, $"No changes to {user.Email}'s details.");

        await using var transaction = await BeginAsync();

        // Swap the old name claims for the new ones.
        if (nameClaims.Count > 0)
            ThrowIfFailed(await _users.RemoveClaimsAsync(user, nameClaims), "remove the old name");
        ThrowIfFailed(await _users.AddClaimsAsync(user, newClaims), "save the new name");

        await _audit.RecordAsync(actorUserId, AuditAction.DetailsEdited, user.Id,
            $"Name of {user.Email}: \"{oldName}\" → \"{newName}\".");

        if (transaction is not null)
            await transaction.CommitAsync();

        return (result, $"{user.Email}'s name changed from \"{oldName}\" to \"{newName}\". Their work email stays the same.");
    }

    private static void ThrowIfFailed(IdentityResult result, string action)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"Could not {action}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
    }
}

public record AccountStatusResult(bool Succeeded, string Message)
{
    public static AccountStatusResult Ok(string email, bool isActive) =>
        new(true, isActive ? $"{email} has been reactivated and can log in again."
                           : $"{email} has been deactivated and can no longer log in.");

    public static AccountStatusResult Fail(string message) => new(false, message);
}
