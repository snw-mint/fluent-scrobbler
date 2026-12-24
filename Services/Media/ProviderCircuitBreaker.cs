using System;
using System.Threading;

namespace FluentScrobbler.Services.Media
{
    internal sealed class ProviderCircuitBreaker
    {
        private long _blockedUntilTicks;
        private int _consecutiveFailures;

        public bool IsAvailable => DateTimeOffset.UtcNow.UtcTicks >= Interlocked.Read(ref _blockedUntilTicks);

        public void RecordSuccess()
        {
            Interlocked.Exchange(ref _consecutiveFailures, 0);
        }

        public void RecordRateLimit(TimeSpan cooldown)
        {
            BlockFor(cooldown);
        }

        public void RecordUnavailable(TimeSpan cooldown)
        {
            BlockFor(cooldown);
        }

        public void RecordFailure(int failureThreshold, TimeSpan cooldown)
        {
            int failures = Interlocked.Increment(ref _consecutiveFailures);
            if (failures >= failureThreshold)
            {
                Interlocked.Exchange(ref _consecutiveFailures, 0);
                BlockFor(cooldown);
            }
        }

        private void BlockFor(TimeSpan cooldown)
        {
            long untilTicks = DateTimeOffset.UtcNow.Add(cooldown).UtcTicks;
            Interlocked.Exchange(ref _blockedUntilTicks, untilTicks);
        }
    }
}
