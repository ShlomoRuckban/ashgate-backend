namespace Ashgate.Backend;

public static class Timestamps
{
    // PostgreSQL keeps microseconds, so a write's response matches later reads.
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset time) =>
        time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));
}
