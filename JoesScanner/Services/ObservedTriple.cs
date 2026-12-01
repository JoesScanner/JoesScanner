namespace JoesScanner.Services;

public sealed class ObservedTriple
{
    public string ReceiverValue { get; set; } = string.Empty;
    public string ReceiverLabel { get; set; } = string.Empty;

    public string SiteValue { get; set; } = string.Empty;
    public string SiteLabel { get; set; } = string.Empty;

    public string TalkgroupValue { get; set; } = string.Empty;
    public string TalkgroupLabel { get; set; } = string.Empty;

    // Only the local recording store can attest system membership for v2 receiver triples.
    public string? SystemId { get; set; }
    public string? SystemLabel { get; set; }
    public string? TalkgroupId { get; set; }
    public int SeenCount { get; set; }
    public DateTime LastSeenUtc { get; set; }
}
