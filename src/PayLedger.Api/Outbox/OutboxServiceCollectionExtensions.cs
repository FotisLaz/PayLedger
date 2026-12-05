namespace PayLedger.Api.Outbox;

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxDispatcher(this IServiceCollection services)
    {
        // Registered once as a singleton so tests can resolve the dispatcher and call RunOnceAsync directly.
        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());

        return services;
    }
}