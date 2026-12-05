namespace PayLedger.Infrastructure.Webhooks;

public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    // Hosts that may use plain http and resolve to internal addresses. Empty unless a local setup sets it.
    public string[] InsecureHostAllowlist { get; init; } = [];

    // A subscription created at startup when set. Only the compose setup sets it, for the FakeProvider subscriber.
    public DemoSubscriberOptions DemoSubscriber { get; init; } = new();
}

public sealed class DemoSubscriberOptions
{
    public Uri? Url { get; init; }

    public string? Secret { get; init; }
}