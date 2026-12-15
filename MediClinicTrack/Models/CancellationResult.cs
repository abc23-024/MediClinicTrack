namespace MediClinicTrack.Models
{
    public sealed class CancellationResult
    {
        public bool Success { get; init; }

        public bool NotFound { get; init; }

        public bool Conflict { get; init; }

        public string Message { get; init; } = string.Empty;

        public static CancellationResult Succeeded()
        {
            return new CancellationResult
            {
                Success = true,
                Message = "Appointment cancelled successfully."
            };
        }

        public static CancellationResult Failed(string message)
        {
            return new CancellationResult
            {
                Success = false,
                Message = message
            };
        }

        public static CancellationResult Missing()
        {
            return new CancellationResult
            {
                NotFound = true,
                Message = "The appointment could not be found."
            };
        }

        public static CancellationResult ConcurrentChange()
        {
            return new CancellationResult
            {
                Conflict = true,
                Message =
                    "The appointment has already been changed. " +
                    "Please refresh the schedule and try again."
            };
        }
    }
}