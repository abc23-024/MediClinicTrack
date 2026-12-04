namespace MediClinicTrack.Models;

// "Roles and access" page: one row per part of the system, one column per role.
public class AccessMatrixViewModel
{
    public IReadOnlyList<string> Roles { get; init; } = [];
    public IReadOnlyList<AccessRow> Rows { get; init; } = [];
}

public enum AccessRule
{
    Everyone,      // no login needed
    AnySignedIn,   // any logged-in user, whatever their role
    Roles          // only the listed roles
}

public record AccessRow(string Path, string Description, AccessRule Rule, IReadOnlyCollection<string> AllowedRoles)
{
    public bool Allows(string role) => AllowedRoles.Contains(role);
}
