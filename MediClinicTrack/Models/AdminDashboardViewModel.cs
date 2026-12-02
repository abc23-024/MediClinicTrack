namespace MediClinicTrack.Models;

// What the Admin dashboard shows. Built by AdminDashboardService; never a database entity.
public class AdminDashboardViewModel
{
    public int TotalAccounts { get; init; }
    public int ActiveStaff { get; init; }
    public int DeactivatedAccounts { get; init; }

    // Staff who have not yet set their own password at first login.
    public int WaitingToSetPassword { get; init; }

    public int PatientRecords { get; init; }

    public IReadOnlyList<RoleCount> RoleCounts { get; init; } = [];
    public IReadOnlyList<StaffAccountRow> Staff { get; init; } = [];

    // Latest audit log rows, newest first.
    public IReadOnlyList<AuditRow> RecentChanges { get; init; } = [];
}

// The four dashboard tiles an Admin can click through. The URL uses the name,
// e.g. /Admin/Accounts?show=Deactivated.
public enum AccountFilter
{
    All,
    ActiveStaff,
    WaitingToSetPassword,
    Deactivated
}

// /Admin/Accounts: the accounts behind one tile.
public class AccountListViewModel
{
    public AccountFilter Filter { get; init; }
    public IReadOnlyList<StaffAccountRow> Accounts { get; init; } = [];

    // How many accounts each filter has, for the tabs at the top.
    public IReadOnlyDictionary<AccountFilter, int> Counts { get; init; } = new Dictionary<AccountFilter, int>();

    public static string Title(AccountFilter f) => f switch
    {
        AccountFilter.All => "All accounts",
        AccountFilter.ActiveStaff => "Active staff",
        AccountFilter.WaitingToSetPassword => "Yet to set password",
        AccountFilter.Deactivated => "Deactivated",
        _ => f.ToString()
    };

    public static string Description(AccountFilter f) => f switch
    {
        AccountFilter.All => "Every account: staff, patients, and old accounts with no role.",
        AccountFilter.ActiveStaff => "Staff who can log in now.",
        AccountFilter.WaitingToSetPassword => "Active staff who haven't used their set-password link yet. Send them a new link if theirs expired.",
        AccountFilter.Deactivated => "Accounts that can no longer log in. Accounts are never deleted.",
        _ => ""
    };
}

// One audit log row ready to show. OccurredAtUtc is UTC.
public record AuditRow(int Id, DateTime OccurredAtUtc, string Action, string ByName, string TargetEmail, string Summary);

public record RoleCount(string Role, int Count);

public record StaffAccountRow(string Id, string DisplayName, string Email, string Role, bool IsActive, bool MustChangePassword, DateTime CreatedAt);
