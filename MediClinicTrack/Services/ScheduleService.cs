using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services
{
    public class ScheduleService
    {
        private readonly ApplicationDbContext _context;
        private readonly SlotService _slots;
        private readonly ClinicTime _clinicTime;

        public ScheduleService(ApplicationDbContext context, SlotService slots, ClinicTime clinicTime)
        {
            _context = context;
            _slots = slots;
            _clinicTime = clinicTime;
        }

        public DateOnly Today() => DateOnly.FromDateTime(_clinicTime.GetLocalNow());

        // Anything that isn't a valid yyyy-MM-dd date falls back to today (clinic time).
        public DateOnly ParseDateOrToday(string? value)
        {
            if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) && date.Year is >= 2000 and <= 2100)
            {
                return date;
            }
            return Today();
        }

        private record SlotInfo(DateTime Start, DateTime End, SlotStatus Status, int? AppointmentId);

        // The ONLY place that touches ScheduleSlot's properties.
        private static SlotInfo Read(ScheduleSlot s) =>
            new(s.StartTime, s.EndTime, s.Status, s.AppointmentId);

        // A2/A4: Retrieve actual historical appointments independently
        // of current working hours and generated appointment slots, and mark
        // cancelled originals released by a reschedule using reliable audit evidence.
        public async Task<List<HistoricalAppointmentViewModel>>
            GetHistoricalAppointmentsAsync(
                DateOnly date,
                int? facilityId = null)
        {
            var start = date.ToDateTime(TimeOnly.MinValue);
            var end = start.AddDays(1);

            var query = _context.Appointments
                .AsNoTracking()
                .Where(a =>
                    a.StartTime >= start &&
                    a.StartTime < end);

            // Optional facility filtering.
            if (facilityId.HasValue)
            {
                query = query.Where(a =>
                    a.Practitioner.FacilityId == facilityId.Value);
            }

            var rows = await query
                .OrderBy(a => a.StartTime)
                .ThenBy(a => a.Practitioner.FullName)
                .ThenBy(a => a.Id)
                .Select(a => new
                {
                    a.Id,
                    a.Practitioner.FacilityId,
                    FacilityName =
                        a.Practitioner.Facility != null
                            ? a.Practitioner.Facility.Name
                            : "Facility unavailable",
                    a.PractitionerId,
                    PractitionerName = a.Practitioner.FullName,
                    PractitionerIsActive = a.Practitioner.IsActive,
                    PatientName = a.Patient.FullName,
                    a.StartTime,
                    a.EndTime,
                    a.Status
                })
                .ToListAsync();

            var rescheduledIds = await GetRescheduledAppointmentIdsAsync(
                date,
                rows.Where(r => r.Status == AppointmentStatuses.Cancelled).Select(r => r.Id));

            return rows.Select(a => new HistoricalAppointmentViewModel
            {
                AppointmentId = a.Id,
                FacilityId = a.FacilityId,
                FacilityName = a.FacilityName,
                PractitionerId = a.PractitionerId,
                PractitionerName = a.PractitionerName,
                PractitionerIsActive = a.PractitionerIsActive,
                PatientName = a.PatientName,
                StartTime = a.StartTime,
                EndTime = a.EndTime,
                Status = a.Status,
                IsRescheduled =
                    a.Status == AppointmentStatuses.Cancelled &&
                    rescheduledIds.Contains(a.Id)
            }).ToList();
        }

        private async Task<HashSet<int>> GetRescheduledAppointmentIdsAsync(
            DateOnly date,
            IEnumerable<int> cancelledIds)
        {
            var targetIds = cancelledIds.ToHashSet();
            if (targetIds.Count == 0)
                return new HashSet<int>();

            var dayMarker = $" on {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ";
            var summaries = await _context.AuditEntries
                .AsNoTracking()
                .Where(a => a.Action == AuditAction.AppointmentRescheduled
                         && a.Summary.StartsWith("Appointment ")
                         && a.Summary.Contains(dayMarker))
                .Select(a => a.Summary)
                .ToListAsync();

            var rescheduled = new HashSet<int>();
            foreach (var summary in summaries)
            {
                if (TryParseRescheduledOriginalId(summary, out var originalId) && targetIds.Contains(originalId))
                    rescheduled.Add(originalId);
            }

            return rescheduled;
        }

        public static bool TryParseRescheduledOriginalId(string? summary, out int appointmentId)
        {
            appointmentId = 0;
            const string prefix = "Appointment ";
            if (string.IsNullOrEmpty(summary) || !summary.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var afterPrefix = summary.AsSpan(prefix.Length);
            var markerIndex = afterPrefix.IndexOf(" on ", StringComparison.Ordinal);
            if (markerIndex <= 0)
                return false;

            return int.TryParse(
                afterPrefix[..markerIndex],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out appointmentId);
        }

        public async Task<ScheduleBoardViewModel> GetBoardAsync(DateOnly date)
        {
            var practitioners = await _context.Practitioners
                .AsNoTracking()
                .Include(p => p.Facility)
                .Where(p => p.Facility != null)
                .OrderBy(p => p.Facility!.Name).ThenBy(p => p.FullName)
                .ToListAsync();

            // One practitioner at a time: a DbContext can't run two queries at once.
            var perPractitioner = new List<(Practitioner P, List<SlotInfo> Slots)>();
            foreach (var p in practitioners)
            {
                var slots = await _slots.GetDailySlotsAsync(p.Id, date);
                perPractitioner.Add((p, slots.Select(Read).ToList()));
            }

            // Patient names for booked slots, in a single query.
            var ids = perPractitioner
                .SelectMany(x => x.Slots)
                .Where(s => s.AppointmentId.HasValue)
                .Select(s => s.AppointmentId!.Value)
                .Distinct()
                .ToList();

            var appointments = ids.Count == 0
                ? new Dictionary<int, Appointment>()
                : await _context.Appointments
                    .AsNoTracking()
                    .Include(a => a.Patient)
                    .Where(a => ids.Contains(a.Id))
                    .ToDictionaryAsync(a => a.Id);

            var now = _clinicTime.GetLocalNow();
            var board = new ScheduleBoardViewModel
            {
                Date = date,
                Today = DateOnly.FromDateTime(now),
                GeneratedAt = now
            };

            // A2: Populate actual historical appointment records
            // independently of the existing slot-based schedule.
            // Retain the existing grid for backward compatibility
            // until the historical interface is integrated under A3.
            if (board.IsHistorical)
            {
                var records =
                    await GetHistoricalAppointmentsAsync(date);

                board.HistoricalAppointments.AddRange(records);
            }

            foreach (var group in perPractitioner.GroupBy(x => x.P.FacilityId))
            {
                var facility = group.First().P.Facility!;
                var model = new FacilityScheduleViewModel
                {
                    FacilityId = facility.Id,
                    FacilityName = facility.Name,
                    Location = facility.Location
                };

                foreach (var (p, slots) in group)
                {
                    var active = p.IsActive && facility.IsActive;
                    var hasBooked = slots.Any(s => s.Status == SlotStatus.Booked);

                    // Show inactive practitioners only if they still have bookings that day.
                    if (slots.Count == 0 || (!active && !hasBooked))
                    {
                        if (active) model.NotWorking.Add(p.FullName);
                        continue;
                    }

                    var column = new ScheduleColumn
                    {
                        PractitionerId = p.Id,
                        FullName = p.FullName,
                        Specialty = p.Specialty,
                        IsActive = active
                    };

                    foreach (var s in slots)
                    {
                        var cell = BuildCell(s, appointments, now);
                        column.Cells[s.Start] = cell;

                        if (cell.State == CellState.Free) board.FreeCount++;
                        else if (cell.State == CellState.Booked) board.BookedCount++;
                        else board.UnavailableCount++;
                    }

                    model.Columns.Add(column);
                }

                if (model.Columns.Count == 0) continue;

                model.Times = model.Columns
                    .SelectMany(c => c.Cells.Keys)
                    .Distinct()
                    .OrderBy(t => t)
                    .ToList();

                board.Facilities.Add(model);
            }

            return board;
        }

        private static ScheduleCell BuildCell(SlotInfo slot, Dictionary<int, Appointment> appointments, DateTime now)
        {
            switch (slot.Status)
            {
                case SlotStatus.Free:
                    return new ScheduleCell { State = CellState.Free };

                case SlotStatus.Booked:
                    Appointment? appointment = null;
                    if (slot.AppointmentId is int id) appointments.TryGetValue(id, out appointment);
                    return new ScheduleCell
                    {
                        State = CellState.Booked,
                        PatientName = appointment?.Patient?.FullName ?? "Patient details unavailable",
                        AppointmentStatus = appointment?.Status,
                        HasStarted = appointment is not null &&
                            appointment.StartTime <= now,
                        // A3 and A4: the appointment id for the Cancel and Reschedule links.
                        AppointmentId = appointment?.Id,
                        // Task A4: same rule as ReschedulingService (Scheduled, not started yet).
                        CanReschedule = appointment is not null &&
                            ReschedulingService.RefusedReason(appointment.Status, appointment.StartTime, now) is null
                    };

                default:
                    return new ScheduleCell { State = CellState.Unavailable };
            }
        }
    }
}