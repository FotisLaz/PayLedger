using PayLedger.Core;

namespace PayLedger.UnitTests;

public class ArchitectureTests
{
    [Fact]
    public void Core_does_not_reference_other_PayLedger_assemblies()
    {
        var references = typeof(CoreAssembly).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => r.Name!.StartsWith("PayLedger.", StringComparison.Ordinal));
    }
}