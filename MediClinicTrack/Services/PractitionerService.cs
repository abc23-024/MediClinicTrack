using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// US03 Task 3.2: rules for practitioners and their working hours.
// - a practitioner can only be attached to a facility that exists AND is active
// - practitioners are deactivated (IsActive = false), never deleted
// - a working-hours row: end after start; slot length 10-120 minutes and divides the
//   period evenly (no half slot at the end); no overlap with another row for the same
//   practitioner on the same day (back-to-back rows, e.g. 08:00-12:00 then 12:00-16:00, are fine)
// - no new hours for a deactivated practitioner
// Task B1 (page part): a Manager links one clinician account to one practitioner.
// - only ACTIVE accounts in the Clinician role can be linked
// - an account can be linked to one practitioner at most (also a unique index in the database)
// - every link / unlink writes an audit row in the same save as the change
public class PractitionerService
{
    public const string ClinicianRole = "Clinician";

    private readonly ApplicationDbContext _db;
    private readonly AuditService _audit;

    public PractitionerService(ApplicationDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    // ---- Practitioners ----

    public async Task<IReadOnlyList<PractitionerRow>> ListAsync()
    {
        var rows = await _db.Practitioners
            .OrderBy(p => p.FullName)
            .Select(p => new
            {
                p.Id,
                p.FullName,
                p.Specialty,
                FacilityName = p.Facility != null ? p.Facility.Name : "",
                p.IsActive,
                p.ApplicationUserId
            })
            .ToListAsync();

        var labels = await AccountLabelsAsync(rows.Where(r => r.ApplicationUserId != null).Select(r => r.ApplicationUserId!));
        return rows.Select(r => new PractitionerRow(
            r.Id, r.FullName, r.Specialty, r.FacilityName, r.IsActive,
            r.ApplicationUserId,
            r.ApplicationUserId == null ? null : labels.GetValueOrDefault(r.ApplicationUserId, "(unknown account)")))
            .ToList();
    }

    public async Task<IReadOnlyList<FacilityOption>> ActiveFacilitiesAsync() =>
        await _db.Facilities
            .Where(f => f.IsActive)
            .OrderBy(f => f.Name)
            .Select(f => new FacilityOption(f.Id, f.Name))
            .ToListAsync();

    public async Task<ServiceResult> CreateAsync(CreatePractitionerViewModel input)
    {
        var result = new ServiceResult();

        // Checked here, not only by the dropdown: a hand-made POST could send any id.
        var facilityIsActive = await _db.Facilities.AnyAsync(f => f.Id == input.FacilityId && f.IsActive);
        if (!facilityIsActive)
            result.AddError(nameof(input.FacilityId), "Choose an active facility from the list.");

        if (!result.Succeeded)
            return result;

        _db.Practitioners.Add(new Practitioner
        {
            FullName = input.FullName.Trim(),
            Specialty = (input.Specialty ?? string.Empty).Trim(),
            FacilityId = input.FacilityId!.Value,
            IsActive = true
        });
        await _db.SaveChangesAsync();
        return result;
    }

    // False when there is no practitioner with this id (the controller turns that into a 404).
    public async Task<bool> DeactivateAsync(int id)
    {
        var practitioner = await _db.Practitioners.FindAsync(id);
        if (practitioner == null)
            return false;

        practitioner.IsActive = false;
        await _db.SaveChangesAsync();
        return true;
    }

    // ---- Linking a clinician account (task B1) ----

    // Active Clinician-role accounts that are not linked to any practitioner yet (the dropdown).
    public async Task<IReadOnlyList<ClinicianOption>> AvailableCliniciansAsync()
    {
        var linkedIds = _db.Practitioners
            .Where(p => p.ApplicationUserId != null)
            .Select(p => p.ApplicationUserId!);
        var ids = await ClinicianAccounts()
            .Where(u => u.IsActive && !linkedIds.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync();

        var labels = await AccountLabelsAsync(ids);
        return ids.Select(id => new ClinicianOption(id, labels[id]))
            .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Null when there is no practitioner with this id (the controller turns that into a 404).
    // If the practitioner was linked to a different account, that link is replaced (and both
    // the unlink and the link are audited).
    public async Task<ServiceResult?> LinkClinicianAsync(int practitionerId, string clinicianUserId, string actorUserId)
    {
        var practitioner = await _db.Practitioners.FindAsync(practitionerId);
        if (practitioner == null)
            return null;

        var result = new ServiceResult();
        if (!practitioner.IsActive)
        {
            result.AddError(LinkField, "This practitioner is deactivated, so no account can be linked.");
            return result;
        }

        // Checked here, not only by the dropdown: a hand-made POST could send any id.
        var account = await ClinicianAccounts()
            .Where(u => u.Id == clinicianUserId)
            .Select(u => new { u.Id, u.IsActive })
            .SingleOrDefaultAsync();
        if (account == null)
        {
            result.AddError(LinkField, "Choose a clinician account from the list.");
            return result;
        }
        if (!account.IsActive)
        {
            result.AddError(LinkField, "That clinician account is deactivated, so it can't be linked.");
            return result;
        }
        if (practitioner.ApplicationUserId == account.Id)
            return result; // already linked here: nothing to change

        var linkedElsewhere = await _db.Practitioners
            .AnyAsync(p => p.ApplicationUserId == account.Id && p.Id != practitionerId);
        if (linkedElsewhere)
        {
            result.AddError(LinkField, AlreadyLinkedMessage);
            return result;
        }

        var previousUserId = practitioner.ApplicationUserId;
        try
        {
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;
            practitioner.ApplicationUserId = account.Id;
            if (previousUserId != null)
                await _audit.RecordAsync(actorUserId, AuditAction.ClinicianUnlinked, previousUserId, practitioner.FullName);
            // RecordAsync saves, so the link and its audit row are saved together.
            await _audit.RecordAsync(actorUserId, AuditAction.ClinicianLinked, account.Id, practitioner.FullName);
            if (tx != null)
                await tx.CommitAsync();
        }
        catch (DbUpdateException)
        {
            // Two managers linked the same account at the same moment: the unique index stopped
            // the second one.
            _db.ChangeTracker.Clear();
            result.AddError(LinkField, AlreadyLinkedMessage);
        }
        return result;
    }

    // Null when there is no practitioner with this id. Unlinking a practitioner that has no
    // linked account changes nothing and is not an error.
    public async Task<ServiceResult?> UnlinkClinicianAsync(int practitionerId, string actorUserId)
    {
        var practitioner = await _db.Practitioners.FindAsync(practitionerId);
        if (practitioner == null)
            return null;

        var result = new ServiceResult();
        var previousUserId = practitioner.ApplicationUserId;
        if (previousUserId == null)
            return result;

        practitioner.ApplicationUserId = null;
        await _audit.RecordAsync(actorUserId, AuditAction.ClinicianUnlinked, previousUserId, practitioner.FullName);
        return result;
    }

    public const string LinkField = "ClinicianUserId";
    public const string AlreadyLinkedMessage = "That clinician account is already linked to another practitioner.";

    private IQueryable<ApplicationUser> ClinicianAccounts() =>
        from user in _db.Users
        join userRole in _db.UserRoles on user.Id equals userRole.UserId
        join role in _db.Roles on userRole.RoleId equals role.Id
        where role.Name == ClinicianRole
        select user;

    // "Dr Kagiso Micheals (drmicheals@...)", or just the email when no name is stored.
    private async Task<Dictionary<string, string>> AccountLabelsAsync(IEnumerable<string> userIds)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<string, string>();

        var emails = await _db.Users.Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "");
        var nameClaimTypes = new[] { ClaimTypes.GivenName, ClaimTypes.Surname, StaffNames.TitleClaim };
        var claims = (await _db.UserClaims
                .Where(c => ids.Contains(c.UserId) && nameClaimTypes.Contains(c.ClaimType))
                .Select(c => new { c.UserId, c.ClaimType, c.ClaimValue })
                .ToListAsync())
            .ToLookup(c => c.UserId, c => new Claim(c.ClaimType!, c.ClaimValue ?? ""));

        return ids.ToDictionary(id => id, id =>
        {
            var email = emails.GetValueOrDefault(id, "(unknown account)");
            var name = StaffAccountService.DisplayName(claims[id], email);
            return name == email ? email : $"{name} ({email})";
        });
    }

    // ---- Working hours ----

    // Null when there is no practitioner with this id (the controller turns that into a 404).
    public async Task<WorkingHoursPageViewModel?> HoursPageAsync(int practitionerId, AddWorkingHoursViewModel form)
    {
        var practitioner = await _db.Practitioners
            .Where(p => p.Id == practitionerId)
            .Select(p => new { p.Id, p.FullName, p.IsActive, FacilityName = p.Facility != null ? p.Facility.Name : "" })
            .SingleOrDefaultAsync();
        if (practitioner == null)
            return null;

        var rows = await _db.WorkingHours
            .Where(w => w.PractitionerId == practitionerId)
            .Select(w => new WorkingHoursRow(w.Id, w.DayOfWeek, w.StartTime, w.EndTime, w.SlotLengthMinutes))
            .ToListAsync();

        return new WorkingHoursPageViewModel
        {
            PractitionerId = practitioner.Id,
            PractitionerName = practitioner.FullName,
            FacilityName = practitioner.FacilityName,
            PractitionerIsActive = practitioner.IsActive,
            // Monday first, then by start time (sorted here: the list is a handful of rows).
            Rows = rows.OrderBy(r => DaySortKey(r.Day)).ThenBy(r => r.Start).ToList(),
            Form = form
        };
    }

    // Call only for a practitioner that exists (the controller checks first).
    public async Task<ServiceResult> AddHoursAsync(int practitionerId, AddWorkingHoursViewModel input)
    {
        var result = new ServiceResult();

        var practitioner = await _db.Practitioners.FindAsync(practitionerId);
        if (practitioner is { IsActive: false })
        {
            result.AddError("", "This practitioner is deactivated, so no new working hours can be added.");
            return result;
        }

        // The view model's [Required] / [Range] already ran; check again so the service is
        // safe on its own.
        if (input.DayOfWeek == null || !Enum.IsDefined(input.DayOfWeek.Value))
            result.AddError(nameof(input.DayOfWeek), "Choose a day.");
        if (input.StartTime == null)
            result.AddError(nameof(input.StartTime), "Enter a start time.");
        if (input.EndTime == null)
            result.AddError(nameof(input.EndTime), "Enter an end time.");
        if (input.SlotLengthMinutes == null)
            result.AddError(nameof(input.SlotLengthMinutes), "Enter the slot length.");
        if (!result.Succeeded)
            return result;

        var day = input.DayOfWeek!.Value;
        var start = input.StartTime!.Value;
        var end = input.EndTime!.Value;
        var slot = input.SlotLengthMinutes!.Value;

        if (start < TimeSpan.Zero || start >= TimeSpan.FromDays(1))
            result.AddError(nameof(input.StartTime), "Enter a time of day, for example 08:00.");
        if (end < TimeSpan.Zero || end >= TimeSpan.FromDays(1))
            result.AddError(nameof(input.EndTime), "Enter a time of day, for example 16:00.");
        else if (end <= start)
            result.AddError(nameof(input.EndTime), "End time must be after the start time.");

        if (slot < AddWorkingHoursViewModel.MinSlotMinutes || slot > AddWorkingHoursViewModel.MaxSlotMinutes)
        {
            result.AddError(nameof(input.SlotLengthMinutes),
                $"Slot length must be between {AddWorkingHoursViewModel.MinSlotMinutes} and {AddWorkingHoursViewModel.MaxSlotMinutes} minutes.");
        }
        else if (end > start)
        {
            var periodMinutes = (end - start).TotalMinutes;
            if (periodMinutes % slot != 0)
            {
                result.AddError(nameof(input.SlotLengthMinutes),
                    $"{slot}-minute slots don't fit evenly into {periodMinutes:0} minutes. Change the slot length or the times.");
            }
        }

        if (!result.Succeeded)
            return result;

        // Two periods overlap when each one starts before the other ends.
        var clash = await _db.WorkingHours
            .Where(w => w.PractitionerId == practitionerId && w.DayOfWeek == day)
            .Where(w => w.StartTime < end && start < w.EndTime)
            .Select(w => new { w.StartTime, w.EndTime })
            .FirstOrDefaultAsync();
        if (clash != null)
        {
            result.AddError(nameof(input.StartTime),
                $"These hours overlap {clash.StartTime:hh\\:mm}–{clash.EndTime:hh\\:mm} already set for {day}.");
            return result;
        }

        _db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = practitionerId,
            DayOfWeek = day,
            StartTime = start,
            EndTime = end,
            SlotLengthMinutes = slot
        });
        await _db.SaveChangesAsync();
        return result;
    }

    // ---- Removing a working-hours row ----
    // A working-hours row is a schedule setting, not a record of something that happened, and
    // nothing else points at it, so removing it is a real delete (WorkingHours has no IsActive
    // column, and this prototype adds no columns). Practitioners and facilities are still only
    // ever deactivated.

    // The confirm page's data. Null when the row doesn't exist OR belongs to another
    // practitioner (the controller turns both into a 404, so the URL can't reach other rows).
    public async Task<RemoveHoursViewModel?> RemoveHoursPageAsync(int practitionerId, int hoursId) =>
        await _db.WorkingHours
            .Where(w => w.Id == hoursId && w.PractitionerId == practitionerId)
            .Select(w => new RemoveHoursViewModel
            {
                PractitionerId = w.PractitionerId,
                PractitionerName = w.Practitioner != null ? w.Practitioner.FullName : "",
                HoursId = w.Id,
                Day = w.DayOfWeek,
                Start = w.StartTime,
                End = w.EndTime,
                SlotLengthMinutes = w.SlotLengthMinutes
            })
            .SingleOrDefaultAsync();

    // False when the row doesn't exist or belongs to another practitioner (nothing is deleted).
    public async Task<bool> RemoveHoursAsync(int practitionerId, int hoursId)
    {
        // TODO (after PR #24 adds the Appointments table): before deleting, refuse the removal
        // if any FUTURE appointment for this practitioner falls on this day of the week inside
        // StartTime-EndTime, and tell the manager to move or cancel those appointments first.
        // Otherwise removing hours would leave booked patients with no slot.
        var row = await _db.WorkingHours
            .SingleOrDefaultAsync(w => w.Id == hoursId && w.PractitionerId == practitionerId);
        if (row == null)
            return false;

        _db.WorkingHours.Remove(row);
        await _db.SaveChangesAsync();
        return true;
    }

    // Monday = 0 ... Sunday = 6 (DayOfWeek itself starts at Sunday = 0).
    public static int DaySortKey(DayOfWeek day) => ((int)day + 6) % 7;

    public static IReadOnlyList<DayOfWeek> DaysMondayFirst { get; } =
        Enum.GetValues<DayOfWeek>().OrderBy(DaySortKey).ToArray();
}

// Pass / fail plus the error for each form field ("" = a message for the whole form).
public class ServiceResult
{
    private readonly List<(string Field, string Message)> _errors = new();

    public bool Succeeded => _errors.Count == 0;
    public IReadOnlyList<(string Field, string Message)> Errors => _errors;

    public void AddError(string field, string message) => _errors.Add((field, message));
}
