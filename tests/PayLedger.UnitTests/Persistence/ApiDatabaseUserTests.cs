using PayLedger.Infrastructure.Persistence;

namespace PayLedger.UnitTests.Persistence;

public class ApiDatabaseUserTests
{
    // Azure SQL stores an Entra id the way SQL Server casts a uniqueidentifier to binary: the first three groups are
    // little-endian.
    [Fact]
    public void Api_user_gets_the_client_id_as_its_sid_and_only_reads_and_writes()
    {
        var script = ApiDatabaseUser.CreateScript("payledger-api", Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"));

        Assert.Contains("CREATE USER [payledger-api] WITH SID = 0x33221100554477668899AABBCCDDEEFF, TYPE = E;", script, StringComparison.Ordinal);
        Assert.Contains("ALTER ROLE db_datareader ADD MEMBER [payledger-api];", script, StringComparison.Ordinal);
        Assert.Contains("ALTER ROLE db_datawriter ADD MEMBER [payledger-api];", script, StringComparison.Ordinal);
        Assert.DoesNotContain("db_owner", script, StringComparison.Ordinal);
    }
}