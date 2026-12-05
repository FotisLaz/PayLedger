namespace PayLedger.Infrastructure.Webhooks;

public sealed class BlockedAddressException(string host)
    : Exception($"Host {host} resolves to a private or internal address.");