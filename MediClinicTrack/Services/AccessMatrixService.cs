using System.Reflection;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Services;

// Builds the "Roles and access" table for the Admin by reading the real [Authorize] attributes
// on every controller. Because it reads the code that the server actually enforces, the table
// can never say something different from what really happens.
public class AccessMatrixService
{
    // Plain-English description of each area. Anything new still appears, just without one.
    private static readonly Dictionary<string, string> Descriptions = new()
    {
        ["Home"] = "Home and privacy pages",
        ["Dashboard"] = "Sends each person to their own dashboard after login",
        ["Admin"] = "Admin dashboard, staff accounts, roles, deactivation",
        ["Reception"] = "Reception dashboard and patient registration",
        ["Clinician"] = "Clinician dashboard",
        ["Manager"] = "Manager dashboard (totals only, no patient details)",
        ["Patient"] = "Patient dashboard (own appointments and requests only)"
    };

    public AccessMatrixViewModel Build()
    {
        var rows = typeof(AccessMatrixService).Assembly.GetTypes()
            .Where(t => typeof(Controller).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(BuildRow)
            .OrderBy(r => r.Rule == AccessRule.Roles ? 1 : 0)
            .ThenBy(r => r.Path)
            .ToList();

        return new AccessMatrixViewModel { Roles = SeedData.Roles, Rows = rows };
    }

    private static AccessRow BuildRow(Type controller)
    {
        var name = controller.Name.EndsWith("Controller") ? controller.Name[..^"Controller".Length] : controller.Name;
        var authorize = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
        var anonymous = controller.GetCustomAttribute<AllowAnonymousAttribute>(inherit: true) is not null;

        AccessRule rule;
        IReadOnlyCollection<string> allowed;
        if (anonymous || authorize.Count == 0)
        {
            rule = AccessRule.Everyone;
            allowed = SeedData.Roles;
        }
        else
        {
            var roleLists = authorize.Where(a => !string.IsNullOrWhiteSpace(a.Roles)).ToList();
            if (roleLists.Count == 0)
            {
                rule = AccessRule.AnySignedIn;
                allowed = SeedData.Roles;
            }
            else
            {
                // Several [Authorize(Roles=...)] attributes must ALL pass, so take what they share.
                rule = AccessRule.Roles;
                allowed = roleLists
                    .Select(a => a.Roles!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .Aggregate((IEnumerable<string>)SeedData.Roles, (acc, next) => acc.Intersect(next))
                    .ToList();
            }
        }

        return new AccessRow("/" + name, Descriptions.GetValueOrDefault(name, ""), rule, allowed);
    }
}
