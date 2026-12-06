using System;

namespace MediClinicTrack.Models
{
    public class BookingResult
    {
        public bool Success { get; init; }

        // US04 Task 4.5: Identifies an occupied booking slot.
        public bool IsSlotTaken { get; init; }

        public string Message { get; init; } = string.Empty;

        public int? AppointmentId { get; init; }

        public int? ConflictingAppointmentId { get; init; }

        public DateTime? ConflictStartTime { get; init; }

        public DateTime? ConflictEndTime { get; init; }

        public static BookingResult Succeeded(int appointmentId)
        {
            return new BookingResult
            {
                Success = true,
                IsSlotTaken = false,
                AppointmentId = appointmentId,
                Message = "Appointment booked successfully."
            };
        }

        public static BookingResult Failed(string message)
        {
            return new BookingResult
            {
                Success = false,
                IsSlotTaken = false,
                Message = message
            };
        }

        public static BookingResult Conflict(
            int appointmentId,
            DateTime startTime,
            DateTime endTime)
        {
            return new BookingResult
            {
                Success = false,

                IsSlotTaken = true,

                ConflictingAppointmentId = appointmentId,

                ConflictStartTime = startTime,

                ConflictEndTime = endTime,

                Message =
                    $"Slot already taken. The requested slot " +
                    $"overlaps appointment #{appointmentId}, " +
                    $"scheduled for {startTime:dd MMM yyyy HH:mm} " +
                    $"to {endTime:dd MMM yyyy HH:mm}."
            };
        }

        // US04 Task 4.5: Handles concurrent booking conflicts.
        public static BookingResult SlotTaken()
        {
            return new BookingResult
            {
                Success = false,
                IsSlotTaken = true,

                Message =
                    "Slot already taken. Another booking has " +
                    "secured this appointment slot. " +
                    "Please select another available slot."
            };
        }
    }
}
