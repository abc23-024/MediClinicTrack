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
public class PractitionerService
{
    private readonly ApplicationDbContext _db;

    public PractitionerService(ApplicationDbContext db) => _db = db;

    // ---- Practitioners ----

    public async Task<IReadOnlyList<PractitionerRow>> ListAsync() =>
        await _db.Practitioners
            .OrderBy(p => p.FullName)
            .Select(p => new PractitionerRow(
                p.Id,
                p.FullName,
                p.Specialty,
                p.Facility != null ? p.Facility.Name : "",
                p.IsActive))
            .ToListAsync();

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
