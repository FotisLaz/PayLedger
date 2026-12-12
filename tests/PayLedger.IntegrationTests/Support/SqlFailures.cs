using System.Reflection;

using Microsoft.Data.SqlClient;

namespace PayLedger.IntegrationTests.Support;

// Real SqlExceptions with chosen error numbers. SQL Server can't be made to send most of these on demand, and
// SqlClient has no public way to build one, so this uses its internal constructors.
public static class SqlFailures
{
    public const int Deadlock = 1205;
    public const int ConnectionDropped = 10054;
    public const int DatabasePaused = 40613;
    public const int FreeLimitReached = 42119;

    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    private static readonly Type[] ErrorArguments =
        [typeof(int), typeof(byte), typeof(byte), typeof(string), typeof(string), typeof(string), typeof(int)];

    public static SqlException Create(int number, byte severity = 16)
    {
        var constructor = typeof(SqlError).GetConstructors(Any)
            .First(c => c.GetParameters().Take(ErrorArguments.Length).Select(p => p.ParameterType).SequenceEqual(ErrorArguments));
        object?[] given = [number, (byte)1, severity, "test", $"Simulated SQL error {number}.", string.Empty, 0];
        var error = constructor.Invoke([.. given, .. constructor.GetParameters().Skip(given.Length).Select(DefaultOf)]);

        var errors = Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        typeof(SqlErrorCollection).GetMethod("Add", Any)!.Invoke(errors, [error]);

        return (SqlException)typeof(SqlException)
            .GetMethod("CreateException", Any, [typeof(SqlErrorCollection), typeof(string)])!
            .Invoke(null, [errors, "17.0.0"])!;
    }

    public static Exception Dropped() => Create(ConnectionDropped, severity: 20);

    private static object? DefaultOf(ParameterInfo parameter) =>
        parameter.HasDefaultValue && parameter.DefaultValue is not null ? parameter.DefaultValue
        : parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType)
        : null;
}