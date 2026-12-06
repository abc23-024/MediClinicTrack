using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services
{
    public enum CellState { NotScheduled, Free, Booked, Unavailable }

    public class ScheduleCell
    {
        public static readonly ScheduleCell None = new() { State = CellState.NotScheduled };

        public CellState State { get; init; }
        public string? PatientName { get; init; }
        public string? AppointmentStatus { get; init; }
    }

    public class ScheduleColumn
    {
        public int PractitionerId { get; init; }
        public string FullName { get; init; } = string.Empty;
        public string Specialty { get; init; } = string.Empty;
        public bool IsActive { get; init; }
        public Dictionary<DateTime, ScheduleCell> Cells { get; } = new();
    }

    public class FacilityScheduleViewModel
    {
        public int FacilityId { get; init; }
        public string FacilityName { get; init; } = string.Empty;
        public string Location { get; init; } = string.Empty;
        public List<ScheduleColumn> Columns { get; } = new();
        public List<DateTime> Times { get; set; } = new();
        public List<string> NotWorking { get; } = new();
    }

    public class ScheduleBoardViewModel
    {
        public DateOnly Date { get; init; }
        public DateOnly Today { get; init; }
        public DateTime GeneratedAt { get; init; }
        public List<FacilityScheduleViewModel> Facilities { get; } = new();
        public int FreeCount { get; set; }
        public int BookedCount { get; set; }
        public int UnavailableCount { get; set; }
    }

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

        // The ONLY place that touches ScheduleSlot's properties. If the build complains,
        // rename these four to match Rolf's ScheduleSlot.
        private static SlotInfo Read(ScheduleSlot s) =>
            new(s.StartTime, s.EndTime, s.Status, s.AppointmentId);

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

            var board = new ScheduleBoardViewModel
            {
                Date = date,
                Today = Today(),
                GeneratedAt = _clinicTime.GetLocalNow()
            };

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
                        var cell = BuildCell(s, appointments);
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

        private static ScheduleCell BuildCell(SlotInfo slot, Dictionary<int, Appointment> appointments)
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
                        AppointmentStatus = appointment?.Status
                    };

                default:
                    return new ScheduleCell { State = CellState.Unavailable };
            }
        }
    }
}