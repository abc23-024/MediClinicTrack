using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Collects the numbers, the staff list and the tile drill-through lists for the Admin dashboard.
// Read-only: it never changes an account.
public class AdminDashboardService
{
    public const string NoRole = "No role";
    public static readonly string[] StaffRoles = { "Receptionist", "Clinician", "Manager", "Admin" };

    // How many audit log rows the dashboard shows; the full list is on /Admin/AuditLog.
    public const int RecentChangesShown = 8;

    private readonly ApplicationDbContext _db;
    private readonly AuditService _audit;

    public AdminDashboardService(ApplicationDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<AdminDashboardViewModel> GetAsync()
    {
        var accounts = await LoadAccountsAsync();

        var roleCounts = SeedData.Roles
            .Select(r => new RoleCount(r, accounts.Count(a => a.Role == r)))
            .ToList();
        var withoutRole = accounts.Count(a => a.Role == NoRole);
        if (withoutRole > 0)
            roleCounts.Add(new RoleCount(NoRole, withoutRole));

        // The tiles use the same rules (Matches) as the lists they open, so the number on a
        // tile is always the number of rows on its page.
        return new AdminDashboardViewModel
        {
            TotalAccounts = accounts.Count(a => Matches(AccountFilter.All, a)),
            ActiveStaff = accounts.Count(a => Matches(AccountFilter.ActiveStaff, a)),
            DeactivatedAccounts = accounts.Count(a => Matches(AccountFilter.Deactivated, a)),
            WaitingToSetPassword = accounts.Count(a => Matches(AccountFilter.WaitingToSetPassword, a)),
            PatientRecords = await _db.Patients.CountAsync(),
            RoleCounts = roleCounts,
            Staff = accounts.Where(a => IsStaffRole(a.Role)).ToList(),
            RecentChanges = await _audit.RecentAsync(RecentChangesShown)
        };
    }

    // The drill-through list behind one of the dashboard tiles (/Admin/Accounts?show=...).
    public async Task<AccountListViewModel> GetAccountsAsync(AccountFilter filter)
    {
        var accounts = await LoadAccountsAsync();
        return new AccountListViewModel
        {
            Filter = filter,
            Accounts = accounts.Where(a => Matches(filter, a)).ToList(),
            Counts = Enum.GetValues<AccountFilter>().ToDictionary(f => f, f => accounts.Count(a => Matches(f, a)))
        };
    }

    // What each tile counts. One place, used by both the tiles and the lists.
    public static bool Matches(AccountFilter filter, StaffAccountRow a) => filter switch
    {
        AccountFilter.All => true,
        AccountFilter.ActiveStaff => IsStaffRole(a.Role) && a.IsActive,
        AccountFilter.WaitingToSetPassword => IsStaffRole(a.Role) && a.IsActive && a.MustChangePassword,
        AccountFilter.Deactivated => !a.IsActive,
        _ => false
    };

    public static bool IsStaffRole(string role) => StaffRoles.Contains(role);

    // Every account with its role and display name. Order: staff roles, then Patient,
    // then accounts with no role; by email inside each group.
    // Patients have no name claims, so they are shown by email: an Admin manages accounts,
    // not patient records, and never sees ID numbers or dates of birth here.
    private async Task<List<StaffAccountRow>> LoadAccountsAsync()
    {
        // One row per account with its role name. Each account has at most one role;
        // accounts with none (old self-registrations) come back with Role = null.
        var accounts = await (
            from user in _db.Users
            join userRole in _db.UserRoles on user.Id equals userRole.UserId into userRoles
            from userRole in userRoles.DefaultIfEmpty()
            join role in _db.Roles on userRole.RoleId equals role.Id into roles
            from role in roles.DefaultIfEmpty()
            select new
            {
                user.Id,
                user.Email,
                Role = role == null ? null : role.Name,
                user.IsActive,
                user.MustChangePassword,
                user.CreatedAt
            }).ToListAsync();

        // Staff names are stored as claims (see StaffNames).
        var nameClaimTypes = new[] { ClaimTypes.GivenName, ClaimTypes.Surname, StaffNames.TitleClaim };
        var nameClaims = (await _db.UserClaims
                .Where(c => nameClaimTypes.Contains(c.ClaimType))
                .Select(c => new { c.UserId, c.ClaimType, c.ClaimValue })
                .ToListAsync())
            .ToLookup(c => c.UserId, c => new Claim(c.ClaimType!, c.ClaimValue ?? ""));

        int Order(string? role) => role is null ? StaffRoles.Length + 1
            : IsStaffRole(role) ? Array.IndexOf(StaffRoles, role)
            : StaffRoles.Length;

        return accounts
            .OrderBy(a => Order(a.Role))
            .ThenBy(a => a.Email)
            .Select(a => new StaffAccountRow(
                a.Id,
                StaffAccountService.DisplayName(nameClaims[a.Id], a.Email ?? ""),
                a.Email ?? "", a.Role ?? NoRole, a.IsActive, a.MustChangePassword, a.CreatedAt))
            .ToList();
    }
}
