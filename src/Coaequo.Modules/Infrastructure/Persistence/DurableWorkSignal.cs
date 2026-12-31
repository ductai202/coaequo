using Coaequo.Modules.Infrastructure.Persistence;
using DotNetCore.CAP;
using Microsoft.Extensions.DependencyInjection;

namespace Coaequo.Modules.Infrastructure.Persistence;

public sealed class DurableWorkSignal(ICapPublisher? publisher = null)
{
    public const string Topic = "coaequo.work.ready.v1";

    public async Task PublishAndCommitAsync(ScopedTransaction tx,string kind,CancellationToken ct)
    {
        if (publisher is null)
        {
            // Local/test configuration can disable acceleration, not durable discovery.
            await tx.CommitAsync(ct);
            return;
        }
        var capTx=ActivatorUtilities.CreateInstance<PostgreSqlCapTransaction>(publisher.ServiceProvider);
        capTx.DbTransaction=tx.Transaction;
        capTx.AutoCommit=false;
        var previous=publisher.Transaction;
        publisher.Transaction=capTx;
        try
        {
            // Only wake-up metadata enters CAP, never payloads, rows, grants or secrets.
            await publisher.PublishAsync(Topic,new WorkWakeup(kind),cancellationToken:ct);
            await capTx.CommitAsync(ct);
        }
        finally
        {
            publisher.Transaction=previous;
        }
    }

    public sealed record WorkWakeup(string Kind);
}
