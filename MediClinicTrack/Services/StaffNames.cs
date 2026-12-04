using System.Globalization;
using System.Security.Claims;
using System.Text;

namespace MediClinicTrack.Services;

// Staff names and work emails.
//
// Names are stored as Identity claims (AspNetUserClaims table), because ApplicationUser has
// no name columns and this prototype adds no columns. ASP.NET Identity copies a user's claims
// into their login, so User.FindFirst(ClaimTypes.GivenName) works on every page.
public static class StaffNames
{
    public const string TitleClaim = "mct:title";
    public const string EmailDomain = "mediclinictrack.co.bw";

    public static readonly string[] Titles = { "Dr", "Prof", "Mr", "Ms", "Mrs", "Mx" };

    // "Dr Kagiso Micheals", or the fallback (usually the email) when no name is stored.
    public static string DisplayName(string? title, string? firstName, string? surname, string fallback)
    {
        var name = string.Join(" ", new[] { title, firstName, surname }.Where(p => !string.IsNullOrWhiteSpace(p)));
        return string.IsNullOrWhiteSpace(firstName) && string.IsNullOrWhiteSpace(surname) ? fallback : name;
    }

    // For the signed-in user (navbar etc.).
    public static string DisplayName(ClaimsPrincipal user) =>
        DisplayName(user.FindFirstValue(TitleClaim), user.FindFirstValue(ClaimTypes.GivenName),
                    user.FindFirstValue(ClaimTypes.Surname), user.Identity?.Name ?? "");

    // Agreed format (before any number added for a clash):
    //   Clinician:   "dr" + surname           e.g. Kagiso Micheals -> drmicheals
    //   Other staff: first initial + surname  e.g. Kagiso Micheals -> kmicheals
    public static string EmailLocalPart(string role, string firstName, string surname)
    {
        var last = LettersOnly(surname);
        return role == "Clinician" ? "dr" + last : LettersOnly(firstName)[..1] + last;
    }

    // Lower-case a-z only: accents removed (é -> e), spaces, hyphens and apostrophes dropped.
    public static string LettersOnly(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z')
                sb.Append(lower);
        }
        return sb.ToString();
    }
}
