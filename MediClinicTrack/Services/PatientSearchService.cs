using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Reception: find a patient who phoned or walked in.
// - matches part of the full name (any case), the exact ID number, or the exact login email
// - fewer than 2 characters: no search at all (and no audit row)
// - at most 20 results, by name; the ID number is shown masked to its last 4 characters
// - every search that runs writes ONE audit row with the number shown, never the search
//   text (it can be a name, an ID number or an email)
public class PatientSearchService
{
    private readonly ApplicationDbContext _db;
    private readonly ILookupNormalizer _normalizer;
    private readonly AuditService _audit;

    public PatientSearchService(ApplicationDbContext db, ILookupNormalizer normalizer, AuditService audit)
    {
        _db = db;
        _normalizer = normalizer;
        _audit = audit;
    }

    public async Task<PatientSearchViewModel> SearchAsync(string? query, string actorUserId)
    {
        var text = (query ?? string.Empty).Trim();
        if (text.Length < PatientSearchViewModel.MinQueryLength)
            return new PatientSearchViewModel { Query = text, Searched = false };

        var namePart = text.ToLower();
        // Same normalising as registration, so "123 456 789" finds 123456789.
        var idNumber = PatientRegistrationService.NormaliseIdNumber(text);
        // Identity stores a normalised copy of every email; compare against that.
        var email = _normalizer.NormalizeEmail(text);

        var matches = await _db.Patients
            .AsNoTracking()
            .Where(p => p.FullName.ToLower().Contains(namePart)
                        || p.IdNumber == idNumber
                        || p.ApplicationUser.NormalizedEmail == email)
            .OrderBy(p => p.FullName).ThenBy(p => p.Id)
            .Take(PatientSearchViewModel.MaxResults + 1)   // one extra, to know there are more
            .Select(p => new { p.Id, p.FullName, p.DateOfBirth, p.IdType, p.IdNumber, p.ApplicationUser.IsActive })
            .ToListAsync();

        // The full ID number is only used to match; the page gets the masked form,
        // exactly as on the reception dashboard.
        var shown = matches.Take(PatientSearchViewModel.MaxResults)
            .Select(p => new PatientSearchRow(p.Id, p.FullName, p.DateOfBirth, p.IdType,
                StaffDashboardService.MaskIdNumber(p.IdNumber), p.IsActive))
            .ToList();

        // The count only. Never the search text.
        await _audit.RecordAsync(actorUserId, AuditAction.PatientSearched, null,
            $"Searched patients ({shown.Count} shown)");

        return new PatientSearchViewModel
        {
            Query = text,
            Searched = true,
            Results = shown,
            MoreThanShown = matches.Count > PatientSearchViewModel.MaxResults
        };
    }
}
