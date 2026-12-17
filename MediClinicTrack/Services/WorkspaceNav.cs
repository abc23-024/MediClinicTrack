using System.Security.Claims;

namespace MediClinicTrack.Services;

// The sidebar menu for each role ("Role workspace" in the wireframes).
// This only decides which links to SHOW. Every page still checks the role on the server
// with [Authorize(Roles = ...)], so hiding a link is never the protection.
// Only pages that exist are listed: no links to features that aren't built yet.
public static class WorkspaceNav
{
    public record NavItem(string Label, string Controller, string Action, string Icon);

    public static string WorkspaceName(ClaimsPrincipal user) => RoleOf(user) switch
    {
        "Admin" => "Administration",
        "Manager" => "Clinic management",
        "Clinician" => "Clinical workspace",
        "Receptionist" => "Front desk",
        "Patient" => "My appointments",
        _ => "Workspace"
    };

    public static IReadOnlyList<NavItem> For(ClaimsPrincipal user) => RoleOf(user) switch
    {
        "Admin" => new NavItem[]
        {
            new("Dashboard", "Admin", "Index", "grid"),
            new("Create staff account", "Admin", "CreateStaff", "user-plus"),
            new("Roles and access", "Admin", "Roles", "shield")
        },
        "Receptionist" => new NavItem[]
        {
            new("Dashboard", "Reception", "Index", "grid"),
            new("Find patient", "Reception", "Patients", "users"),
            new("Daily schedule", "Schedule", "Index", "calendar"),
            new("Appointment requests", "Triage", "Index", "activity"),
            new("Follow-ups", "FollowUps", "Index", "clock"),
            new("Patient registration", "Reception", "Register", "user-plus")
        },
        "Clinician" => new NavItem[] { new("Dashboard", "Clinician", "Index", "grid") },
        "Manager" => new NavItem[]
        {
            new("Dashboard", "Manager", "Index", "grid"),
            new("Reports", "ManagerReports", "Index", "activity"),
            new("Facilities", "Facility", "Index", "activity"),
            new("Practitioners", "Practitioner", "Index", "users")
        },
        "Patient" => new NavItem[]
        {
            new("Dashboard", "Patient", "Index", "grid"),
            new("Request an appointment", "AppointmentRequests", "Create", "calendar"),
            new("My requests", "AppointmentRequests", "Index", "clock")
        },
        _ => Array.Empty<NavItem>()
    };

    // One role per account (see CLAUDE.md), so the first role claim is the role.
    public static string RoleOf(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) ?? "";

    // "DK" for Dr Kagiso Micheals; first letter of the email when no name is stored.
    public static string Initials(string displayName)
    {
        var words = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !StaffNames.Titles.Contains(w))
            .ToList();
        if (words.Count == 0)
            return "?";
        return words.Count == 1 || words[0].Contains('@')
            ? char.ToUpperInvariant(words[0][0]).ToString()
            : string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[^1][0]));
    }
}
