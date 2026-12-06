using System;

namespace MediClinicTrack.Models
{
    public class BookingResult
    {
        public bool Success { get; init; }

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
                AppointmentId = appointmentId,
                Message = "Appointment booked successfully."
            };
        }

        public static BookingResult Failed(string message)
        {
            return new BookingResult
            {
                Success = false,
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

                ConflictingAppointmentId = appointmentId,

                ConflictStartTime = startTime,

                ConflictEndTime = endTime,

                Message =
                    $"Booking refused. The requested slot " +
                    $"overlaps appointment #{appointmentId}, " +
                    $"scheduled for {startTime:dd MMM yyyy HH:mm} " +
                    $"to {endTime:dd MMM yyyy HH:mm}."
            };
        }
    }
}
