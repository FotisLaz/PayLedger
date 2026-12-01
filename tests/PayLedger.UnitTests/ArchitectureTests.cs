using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests;

public class ArchitectureTests
{
    [Fact]
    public void Core_does_not_reference_other_PayLedger_assemblies()
    {
        var references = typeof(Account).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => r.Name!.StartsWith("PayLedger.", StringComparison.Ordinal));
    }
}