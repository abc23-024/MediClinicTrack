namespace MediClinicTrack.Services
{
    public class ClinicTime
    {
        private readonly TimeProvider _timeProvider;

        // Botswana uses Central Africa Time (UTC+2).
        private static readonly TimeSpan ClinicOffset =
            TimeSpan.FromHours(2);

        public ClinicTime(TimeProvider timeProvider)
        {
            _timeProvider = timeProvider;
        }

        public DateTime GetLocalNow()
        {
            return _timeProvider
                .GetUtcNow()
                .ToOffset(ClinicOffset)
                .DateTime;
        }

        public DateTime GetUtcNow()
        {
            return _timeProvider.GetUtcNow().UtcDateTime;
        }
    }
}
