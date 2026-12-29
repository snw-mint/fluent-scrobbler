namespace FluentScrobbler.Models
{
    public enum DailyVibeKind
    {
        None,
        DominantGenre,
        Eclectic
    }

    public readonly record struct DailyVibeResult(DailyVibeKind Kind, string? Genre = null);
}
