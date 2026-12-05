using System.Net;

using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.UnitTests.Webhooks;

public class BlockedAddressesTests
{
    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.64.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.170")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    public void Internal_addresses_are_blocked(string address)
    {
        Assert.True(BlockedAddresses.IsBlocked(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("93.184.215.14")]
    [InlineData("2606:4700:4700::1111")]
    public void Public_addresses_are_not_blocked(string address)
    {
        Assert.False(BlockedAddresses.IsBlocked(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:192.168.1.1")]
    public void IPv4_mapped_IPv6_addresses_are_checked_as_IPv4(string address)
    {
        var mapped = IPAddress.Parse(address);

        Assert.True(mapped.IsIPv4MappedToIPv6);
        Assert.True(BlockedAddresses.IsBlocked(mapped));
    }

    [Fact]
    public void IPv4_mapped_public_address_is_not_blocked()
    {
        Assert.False(BlockedAddresses.IsBlocked(IPAddress.Parse("::ffff:8.8.8.8")));
    }

    [Fact]
    public void Normalize_unwraps_a_mapped_address_and_keeps_others()
    {
        Assert.Equal(IPAddress.Parse("10.0.0.1"), BlockedAddresses.Normalize(IPAddress.Parse("::ffff:10.0.0.1")));
        Assert.Equal(IPAddress.Parse("2606:4700::1"), BlockedAddresses.Normalize(IPAddress.Parse("2606:4700::1")));
    }
}