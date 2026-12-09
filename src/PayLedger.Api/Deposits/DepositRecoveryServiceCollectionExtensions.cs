namespace PayLedger.Api.Deposits;

public static class DepositRecoveryServiceCollectionExtensions
{
    public static IServiceCollection AddDepositRecovery(this IServiceCollection services)
    {
        // Registered once as a singleton so tests can resolve the worker and call RunOnceAsync directly.
        services.AddSingleton<DepositRecoveryWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<DepositRecoveryWorker>());

        return services;
    }
}