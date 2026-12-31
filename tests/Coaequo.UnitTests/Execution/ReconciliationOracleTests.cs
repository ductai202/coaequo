using System.Text.Json;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Reconciliation.Application;

namespace Coaequo.UnitTests.Execution;

public sealed class ReconciliationOracleTests
{
    [Fact]
    public void Equal_counts_do_not_hide_wrong_identity_value_version_or_unknown()
    {
        byte[] payload=[.. """{"status":"Active"}"""u8];
        var digest=ExecutionSafety.Digest(payload);
        var record=new TargetRecord("42",2,digest,JsonSerializer.SerializeToElement(new {status="Active"}),"create",null,"key");
        var found=new TargetLookup(Guid.NewGuid(),"017","found",false,false,[record]);
        Assert.Equal("Matched",ReconciliationOracle.Compare("Applied",payload,digest,"42",2,found).State);
        Assert.Equal("Changed",ReconciliationOracle.Compare("Applied",payload,digest,"41",2,found).State);
        Assert.Equal("Changed",ReconciliationOracle.Compare("Applied",payload,digest,"42",3,found).State);
        Assert.Equal("Changed",ReconciliationOracle.Compare("Applied",payload,digest,"42",2,
            found with { Records=[record with { Fields=JsonSerializer.SerializeToElement(new {status="Inactive"}) }] }).State);
        Assert.Equal("Unknown",ReconciliationOracle.Compare("Unknown",payload,digest,"42",2,found).State);
        Assert.Equal("Duplicate",ReconciliationOracle.Compare("Applied",payload,digest,"42",2,found with { Records=[record,record] }).State);
    }
}
