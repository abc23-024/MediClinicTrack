using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// US02 rules for a patient requesting an appointment (original rules by Munashe, PR #23):
// - the preferred date is not in the past, and no more than 90 days ahead (clinic time)
// - only an active facility can be chosen
// - the request belongs to the signed-in user's own Patient record
// - every request gets a unique tracking reference and starts as Pending
// - a patient only ever sees their own requests
public class AppointmentRequestService
{
    public const int MaxDaysAhead = 90;

    // Letters that look alike (O/0, I/1) are left out so references are easy to read out.
    private const string ReferenceChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly ApplicationDbContext _db;
    private readonly ClinicTime _clinicTime;
    private readonly AuditService _audit;

    public AppointmentRequestService(ApplicationDbContext db, ClinicTime clinicTime, AuditService audit)
    {
        _db = db;
        _clinicTime = clinicTime;
        _audit = audit;
    }

    // "Today" in Botswana, not on the server's clock.
    public DateOnly Today => DateOnly.FromDateTime(_clinicTime.GetLocalNow());

    public async Task<List<SelectListItem>> ActiveFacilitiesAsync() =>
        await _db.Facilities
            .Where(f => f.IsActive)
            .OrderBy(f => f.Name)
            .Select(f => new SelectListItem(f.Name, f.Id.ToString()))
            .ToListAsync();

    public async Task<AppointmentRequestResult> SubmitAsync(string userId, AppointmentRequestInput input)
    {
        var result = new AppointmentRequestResult();
        await CheckInputAsync(input, result);

        // Ownership comes from the signed-in account, never from the form.
        var patient = await _db.Patients.FirstOrDefaultAsync(p => p.ApplicationUserId == userId);
        if (patient is null)
            result.AddError(string.Empty,
                "We could not find a patient record for your account, so the request was not sent. Please contact your clinic's reception.");

        if (!result.Succeeded)
            return result;

        var request = await NewRequestAsync(patient!.Id, input);
        await _db.SaveChangesAsync();

        result.TrackingReference = request.TrackingReference;
        result.RequestId = request.Id;
        return result;
    }

    // ---------------- Reception books for a patient (phone or walk-in) ----------------

    public const string DeactivatedPatientMessage =
        "This patient's account is deactivated, so an appointment request can't be made for them. " +
        "An Admin can reactivate the account first.";

    // Who the receptionist is booking for. Null when there is no such patient (404).
    public async Task<DeskPatientSummary?> FindPatientForDeskAsync(int patientId) =>
        await _db.Patients
            .AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => new DeskPatientSummary(p.Id, p.FullName, p.DateOfBirth, p.ApplicationUser.IsActive))
            .FirstOrDefaultAsync();

    // The receptionist opens the book-for-patient form. Same lookup as above, plus one audit row
    // (also for a deactivated patient: the page still shows their name). Ids only in the summary,
    // never the name, date of birth or ID number. Null (and no row) when there is no such patient.
    public async Task<DeskPatientSummary?> OpenFormForPatientAsync(int patientId, string actorUserId)
    {
        var found = await _db.Patients
            .AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => new
            {
                Summary = new DeskPatientSummary(p.Id, p.FullName, p.DateOfBirth, p.ApplicationUser.IsActive),
                p.ApplicationUserId
            })
            .FirstOrDefaultAsync();
        if (found is null) return null;

        await _audit.RecordAsync(actorUserId, AuditAction.BookForPatientViewed, found.ApplicationUserId,
            $"Patient {patientId} request form opened");
        return found.Summary;
    }

    // Same rules, same tracking reference and same encrypted reason as the patient's own
    // request (SubmitAsync). The only differences: the patient comes from the page, not the
    // signed-in account, and an audit row records which receptionist made it.
    public async Task<AppointmentRequestResult> SubmitForPatientAsync(int patientId, AppointmentRequestInput input, string actorUserId)
    {
        var result = new AppointmentRequestResult();

        var patient = await _db.Patients
            .Where(p => p.Id == patientId)
            .Select(p => new { p.Id, p.ApplicationUserId, p.ApplicationUser.IsActive })
            .FirstOrDefaultAsync();
        if (patient is null)
        {
            result.PatientNotFound = true;
            return result;
        }
        if (!patient.IsActive)
        {
            result.AddError(string.Empty, DeactivatedPatientMessage);
            return result;
        }

        await CheckInputAsync(input, result);
        if (!result.Succeeded)
            return result;

        // The request and its audit row are saved together on MySQL (the in-memory test
        // database has no transactions).
        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;

        var request = await NewRequestAsync(patient.Id, input);
        await _db.SaveChangesAsync();

        // The tracking reference only: never the reason for visit or the patient's name.
        await _audit.RecordAsync(actorUserId, AuditAction.RequestCreatedForPatient, patient.ApplicationUserId,
            $"Created request {request.TrackingReference}");

        if (tx is not null) await tx.CommitAsync();

        result.TrackingReference = request.TrackingReference;
        result.RequestId = request.Id;
        return result;
    }

    // ---------------- Shared by both paths ----------------

    // The date and facility rules. The [Required]/[StringLength] rules are on AppointmentRequestInput.
    private async Task CheckInputAsync(AppointmentRequestInput input, AppointmentRequestResult result)
    {
        var today = Today;

        if (input.TargetDate is { } date)
        {
            if (date < today)
                result.AddError(nameof(input.TargetDate), "The date cannot be in the past.");
            else if (date > today.AddDays(MaxDaysAhead))
                result.AddError(nameof(input.TargetDate), $"Please choose a date within the next {MaxDaysAhead} days.");
        }

        // Covers unknown ids and deactivated facilities alike.
        if (input.FacilityId is { } facilityId &&
            !await _db.Facilities.AnyAsync(f => f.Id == facilityId && f.IsActive))
            result.AddError(nameof(input.FacilityId), "Please choose a facility from the list.");
    }

    // A new Pending request, added but not saved yet. Reason goes through the entity property,
    // so the ProtectedTextConverter encrypts it exactly as for every other request.
    private async Task<AppointmentRequest> NewRequestAsync(int patientId, AppointmentRequestInput input)
    {
        var request = new AppointmentRequest
        {
            TrackingReference = await NewReferenceAsync(Today),
            Status = AppointmentRequestStatuses.Pending,
            FacilityId = input.FacilityId!.Value,
            TargetDate = input.TargetDate!.Value,
            Reason = input.Reason.Trim(),
            PatientId = patientId,
            CreatedAt = _clinicTime.GetUtcNow()
        };
        _db.AppointmentRequests.Add(request);
        return request;
    }

    // The signed-in patient's requests, newest first.
    public async Task<List<AppointmentRequestListItem>> ListForUserAsync(string userId) =>
        await _db.AppointmentRequests
            .AsNoTracking()
            .Where(r => r.Patient.ApplicationUserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new AppointmentRequestListItem(
                r.TrackingReference, r.Facility.Name, r.TargetDate, r.Status, r.CreatedAt,
                r.Status == AppointmentRequestStatuses.Declined ? r.DeclineReason : null))
            .ToListAsync();

    // Null when the reference doesn't exist OR belongs to someone else: the page shows
    // 404 either way, so nobody can learn whether another patient's reference exists.
    public async Task<AppointmentRequestSubmittedViewModel?> FindForUserAsync(string userId, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        return await _db.AppointmentRequests
            .AsNoTracking()
            .Where(r => r.TrackingReference == reference && r.Patient.ApplicationUserId == userId)
            .Select(r => new AppointmentRequestSubmittedViewModel(
                r.TrackingReference, r.Facility.Name, r.TargetDate, r.Status))
            .FirstOrDefaultAsync();
    }

    // A2: the request to confirm. Null unless it is this patient's own and still Pending.
    public async Task<AppointmentRequestSubmittedViewModel?> FindCancellableForUserAsync(string userId, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        return await _db.AppointmentRequests
            .AsNoTracking()
            .Where(r => r.TrackingReference == reference
                        && r.Patient.ApplicationUserId == userId
                        && r.Status == AppointmentRequestStatuses.Pending)
            .Select(r => new AppointmentRequestSubmittedViewModel(
                r.TrackingReference, r.Facility.Name, r.TargetDate, r.Status))
            .FirstOrDefaultAsync();
    }

    // A2: cancels it and writes the audit row.
    public async Task<CancelRequestResult> CancelAsync(string userId, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return CancelRequestResult.NotFound;

        var request = await _db.AppointmentRequests
            .FirstOrDefaultAsync(r => r.TrackingReference == reference
                                      && r.Patient.ApplicationUserId == userId);
        if (request is null)
            return CancelRequestResult.NotFound;
        if (request.Status != AppointmentRequestStatuses.Pending)
            return CancelRequestResult.Changed;

        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;

        request.Status = AppointmentRequestStatuses.Cancelled;
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return CancelRequestResult.Changed;
        }

        await _audit.RecordAsync(userId, AuditAction.RequestCancelled, null,
            $"Patient cancelled request {request.TrackingReference}");

        if (tx is not null) await tx.CommitAsync();
        return CancelRequestResult.Cancelled;
    }

    // Example: MCT-20261204-K7P2QX (date = clinic date the request was made).
    private async Task<string> NewReferenceAsync(DateOnly today)
    {
        while (true)
        {
            var suffix = new string(Enumerable.Range(0, 6)
                .Select(_ => ReferenceChars[Random.Shared.Next(ReferenceChars.Length)]).ToArray());
            var reference = $"MCT-{today:yyyyMMdd}-{suffix}";
            if (!await _db.AppointmentRequests.AnyAsync(r => r.TrackingReference == reference))
                return reference;
        }
    }
}

public enum CancelRequestResult
{
    Cancelled,
    NotFound,
    Changed
}

public class AppointmentRequestResult
{
    private readonly List<(string Field, string Message)> _errors = new();

    public bool Succeeded => _errors.Count == 0;

    // Set when the request was saved.
    public string? TrackingReference { get; set; }
    public int? RequestId { get; set; }

    // Reception path only: the patient id on the page does not exist (the page shows 404).
    public bool PatientNotFound { get; set; }
    public IReadOnlyList<(string Field, string Message)> Errors => _errors;

    public void AddError(string field, string message) => _errors.Add((field, message));
}