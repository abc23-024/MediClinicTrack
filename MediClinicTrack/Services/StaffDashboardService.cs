using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Numbers and lists for the Receptionist, Clinician and Manager dashboards. Read-only.
// A patient's registration date is their account's CreatedAt (Patient has no date of its own).
public class StaffDashboardService
{
    public static readonly string[] ClinicStaffRoles = { "Receptionist", "Clinician", "Manager" };

    private readonly ApplicationDbContext _db;
    private readonly ClinicTime _clinicTime;

    public StaffDashboardService(ApplicationDbContext db, ClinicTime clinicTime)
    {
        _db = db;
        _clinicTime = clinicTime;
    }

    public async Task<ReceptionDashboardViewModel> GetReceptionAsync()
    {
        var today = DateTime.UtcNow.Date;
        var weekStart = today.AddDays(-6);

        var patients = _db.Patients.Select(p => new
        {
            p.FullName,
            p.IdType,
            p.IdNumber,
            p.DateOfBirth,
            p.ApplicationUser.CreatedAt
        });

        var recent = await patients
            .OrderByDescending(p => p.CreatedAt)
            .Take(10)
            .ToListAsync();

        // Task C3: due-by dates are clinic dates.
        var clinicToday = DateOnly.FromDateTime(_clinicTime.GetLocalNow());
        var openFollowUps = _db.FollowUps.Where(f => f.Status == FollowUpStatuses.Open);

        return new ReceptionDashboardViewModel
        {
            OpenFollowUps = await openFollowUps.CountAsync(),
            OverdueFollowUps = await openFollowUps.CountAsync(f => f.DueBy < clinicToday),
            TotalPatients = await patients.CountAsync(),
            RegisteredToday = await patients.CountAsync(p => p.CreatedAt >= today),
            RegisteredLast7Days = await patients.CountAsync(p => p.CreatedAt >= weekStart),
            RecentPatients = recent
                .Select(p => new RecentPatientRow(p.FullName, p.IdType, MaskIdNumber(p.IdNumber), p.DateOfBirth, p.CreatedAt))
                .ToList()
        };
    }

    public async Task<ClinicianDashboardViewModel> GetClinicianAsync()
    {
        return new ClinicianDashboardViewModel
        {
            // Clinic local time, so the header chip matches "My day" (task B3).
            Today = DateOnly.FromDateTime(_clinicTime.GetLocalNow()),
            ActivePatients = await _db.Patients.CountAsync(p => p.ApplicationUser.IsActive)
        };
    }

    public async Task<ManagerDashboardViewModel> GetManagerAsync()
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var sixMonthsStart = monthStart.AddMonths(-5);

        var recentRegistrations = await _db.Patients
            .Where(p => p.ApplicationUser.CreatedAt >= sixMonthsStart)
            .Select(p => p.ApplicationUser.CreatedAt)
            .ToListAsync();

        var byMonth = Enumerable.Range(0, 6)
            .Select(i => sixMonthsStart.AddMonths(i))
            .Select(m => new MonthCount(
                m.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                recentRegistrations.Count(d => d.Year == m.Year && d.Month == m.Month)))
            .ToList();

        // Active staff accounts with their role name (one role per account).
        var activeStaffRoles = await (
            from userRole in _db.UserRoles
            join role in _db.Roles on userRole.RoleId equals role.Id
            join user in _db.Users on userRole.UserId equals user.Id
            where user.IsActive && ClinicStaffRoles.Contains(role.Name)
            select role.Name).ToListAsync();

        return new ManagerDashboardViewModel
        {
            TotalPatients = await _db.Patients.CountAsync(),
            NewPatientsThisMonth = recentRegistrations.Count(d => d >= monthStart),
            ActiveStaff = activeStaffRoles.Count,
            DeactivatedPatientAccounts = await _db.Patients.CountAsync(p => !p.ApplicationUser.IsActive),
            StaffByRole = ClinicStaffRoles
                .Select(r => new RoleCount(r, activeStaffRoles.Count(n => n == r)))
                .ToList(),
            RegistrationsByMonth = byMonth
        };
    }

    // Only the last 4 characters are shown on screen; the full number stays in the database.
    public static string MaskIdNumber(string idNumber) =>
        idNumber.Length <= 4 ? "••••" : "•••• " + idNumber[^4..];
}
