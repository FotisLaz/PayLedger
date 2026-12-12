namespace PayLedger.Infrastructure.Persistence;

// The API's managed identity as a database user that can read and write rows and nothing else.
public static class ApiDatabaseUser
{
    // WITH SID and TYPE = E skip the lookup in Entra, which would need a directory role for the SQL server. Azure SQL
    // knows a managed identity by its client id, so the SID is the client id's bytes. An identity that was deleted and
    // created again has a new client id under the old name, so its old user is replaced.
    //
    // DatabaseOptionsValidator allows only letters, digits and hyphens in the name, so it can't break out of the quotes.
    public static string CreateScript(string userName, Guid clientId)
    {
        var sid = $"0x{Convert.ToHexString(clientId.ToByteArray())}";
        return $"""
            IF EXISTS (SELECT 1 FROM sys.database_principals WHERE [name] = N'{userName}' AND [sid] <> {sid})
                DROP USER [{userName}];
            IF DATABASE_PRINCIPAL_ID(N'{userName}') IS NULL
                CREATE USER [{userName}] WITH SID = {sid}, TYPE = E;
            ALTER ROLE db_datareader ADD MEMBER [{userName}];
            ALTER ROLE db_datawriter ADD MEMBER [{userName}];
            """;
    }
}