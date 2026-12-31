
using System.Text;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using Npgsql;

namespace Coaequo.IntegrationTests.Sources;

public sealed class ImportResumeTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    private const string Rows = """
        tms_id,emp_no,legal_name,st_cd,hire_date,source_version,notes
        src01,00012,"Synthetic
        name",1,2026-04-08,27,
        src02,00013,Synthetic B,2,04/08/2026,28,\N
        src03,00014,Synthetic C,9,2026-06-15,29,N/A
        src04,00015,Synthetic D,3,2026-06-15,30
        too,many,columns,in,this,csv,line,ignored
        """;

    [Fact]
    public async Task Real_seaweedfs_and_postgres_resume_after_atomic_checkpoint_and_seal_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var (queued, _) = await fixture.UploadAsync("fixture-resume", Rows, fixture.EngineerA, ct);
        Assert.Equal("Importing", queued.Status);
        await Assert.ThrowsAsync<InjectedStop>(() =>
            new ImportJobHandler(fixture.Store, fixture.Objects, fixture.Limits, new StopAfterFirstCheckpoint())
                .ProcessOneAsync(fixture.TenantA, ct));

        var partial = await fixture.Service.GetProfileAsync(fixture.TenantA, queued.Id, true, ct);
        Assert.False(partial.Complete);
        Assert.Equal((2L, 2L, 0L), (partial.Snapshot.Read, partial.Snapshot.Accepted, partial.Snapshot.Rejected));
        Assert.Empty(await fixture.Reader.ReadPageAsync(new(fixture.TenantA, queued.Id), 20, ct));
        // Move the test fixture's lease into the past without a production time delay.
        await using (var admin = new NpgsqlConnection(fixture.Owner))
        {
            await admin.OpenAsync(ct);
            await admin.ExecuteAsync(new CommandDefinition("""
                UPDATE sources.snapshot SET lease_until=clock_timestamp()-interval '1 second' WHERE id=@id;
                """, new { id = queued.Id }, cancellationToken: ct));
        }
        await using var restarted = new Coaequo.Modules.Infrastructure.Persistence.Store(fixture.Config);
        using var restartedObjects = new S3ObjectStore(fixture.Config);
        var resumed = new ImportJobHandler(restarted, restartedObjects, fixture.Limits);
        Assert.True(await resumed.ProcessOneAsync(fixture.TenantA, ct));
        Assert.False(await resumed.ProcessOneAsync(fixture.TenantA, ct));
        var sealedProfile = await fixture.Service.GetProfileAsync(fixture.TenantA, queued.Id, true, ct);
        Assert.True(sealedProfile.Complete);
        Assert.Equal("Sealed", sealedProfile.Snapshot.Status);
        Assert.Equal((5L, 4L, 1L), (sealedProfile.Snapshot.Read, sealedProfile.Snapshot.Accepted, sealedProfile.Snapshot.Rejected));
        Assert.Equal("csv_extra_columns", Assert.Single(sealedProfile.Rejections).Code);
        var notes = Assert.Single(sealedProfile.Fields, x => x.Name == "notes");
        Assert.Equal(new SourcePresence(1,1,1,1,0), notes.Presence);
        Assert.False(notes.CandidateKey);
        Assert.True(notes.ClassifiedPersonal);
        Assert.True(Assert.Single(sealedProfile.Fields,x=>x.Name=="emp_no").CandidateKey);
        Assert.Equal("AmbiguousDate", Assert.Single(sealedProfile.Fields,x=>x.Name=="hire_date").DataType);
        var rows = await fixture.Reader.ReadPageAsync(new(fixture.TenantA, queued.Id), 20, ct);
        Assert.Equal(new long[] {2,3,4,5}, rows.Select(r => r.RowNumber));
        Assert.Equal("00012", rows[0].Field("emp_no").Text);
        Assert.Equal("src01", rows[0].ExternalId);
        Assert.Equal(27L, rows[0].SourceVersion);
        Assert.Equal("Synthetic\nname", rows[0].Field("legal_name").Text);
        Assert.Equal(SourceValueKind.Empty, rows[0].Field("notes").Kind);
        Assert.Equal(SourceValueKind.Null, rows[1].Field("notes").Kind);
        Assert.Equal(SourceValueKind.Placeholder, rows[2].Field("notes").Kind);
        Assert.Equal(SourceValueKind.Missing, rows[3].Field("notes").Kind);
        Assert.All(rows,r=>Assert.Matches("^[0-9a-f]{64}$",r.Hash));

        Assert.Null(await fixture.Reader.FindSealedAsync(fixture.TenantB, queued.Id, ct));
        Assert.Empty(await fixture.Reader.ReadPageAsync(new(fixture.TenantB, queued.Id), 20, ct));
        Assert.Equal(404, (await Assert.ThrowsAsync<SourceProblemException>(() =>
            fixture.Service.GetProfileAsync(fixture.TenantB, queued.Id, true, ct))).StatusCode);

        await using var scope = await fixture.Store.OpenAsync(fixture.TenantA, ct);
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => scope.Connection.ExecuteAsync(new CommandDefinition("""
            UPDATE sources.snapshot SET state='Failed',sealed_at=NULL WHERE id=@id
            """, new { id = queued.Id }, scope.Transaction, cancellationToken: ct)));
        Assert.Equal("55000", blocked.SqlState);
    }

    [Fact]
    public async Task Exact_object_duplicate_is_explicit_and_scoped_to_tenant_and_dialect()
    {
        var ct = TestContext.Current.CancellationToken;
        var csv = "emp_no,legal_name\n008,Fixture duplicate";
        var (first, connectionA) = await fixture.UploadAsync("fixture-duplicate-A", csv, fixture.EngineerA, ct);
        await using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        await using var raw = await RawFile.ReadAsync(bytes, fixture.Limits.MaxUploadBytes, ct);
        var duplicate = await Assert.ThrowsAsync<SourceProblemException>(() => fixture.Service.UploadAsync(fixture.EngineerA,
            "fixture-duplicate-A", connectionA.Id, new("utf-8",','), raw, null, ct));
        Assert.Equal("duplicate_file", duplicate.Code);
        Assert.Equal(first.Id, duplicate.ExistingSnapshotId);
        Assert.Equal(first.Id, (await fixture.Service.UploadAsync(fixture.EngineerA,"fixture-duplicate-A", connectionA.Id,
            new("utf-8",','), raw, "use-existing", ct)).Id);
        var newAlias = await fixture.Service.UploadAsync(fixture.EngineerA,"fixture-duplicate-A", connectionA.Id,
            new("utf-8",','), raw, "new-snapshot", ct);
        Assert.NotEqual(first.Id, newAlias.Id);
        Assert.Equal(first.DatasetId, newAlias.DatasetId);
        var (other, _) = await fixture.UploadAsync("fixture-duplicate-B", csv, fixture.EngineerB, ct);
        Assert.NotEqual(first.DatasetId, other.DatasetId);
        Assert.Equal(first.Sha256, other.Sha256);
        var service = fixture.Service;
        Assert.DoesNotContain(await service.ListDatasetsAsync(fixture.TenantB, null, 20, true, ct), d => d.Id == first.DatasetId);

        var worker = new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits);
        Assert.True(await worker.ProcessOneAsync(fixture.TenantA,ct));
        Assert.True(await fixture.Reader.IsCurrentSealedAsync(fixture.TenantA,first.Id,first.Sha256,ct));
        Assert.True(await worker.ProcessOneAsync(fixture.TenantA,ct));
        Assert.False(await fixture.Reader.IsCurrentSealedAsync(fixture.TenantA,first.Id,first.Sha256,ct));
        Assert.True(await fixture.Reader.IsCurrentSealedAsync(fixture.TenantA,newAlias.Id,newAlias.Sha256,ct));
        Assert.False(await fixture.Reader.IsCurrentSealedAsync(fixture.TenantB,newAlias.Id,newAlias.Sha256,ct));
        Assert.True(await worker.ProcessOneAsync(fixture.TenantB,ct));
    }

    private sealed class InjectedStop : Exception;
    private sealed class StopAfterFirstCheckpoint : IImportCheckpointObserver
    {
        public Task SavedAsync(Guid snapshotId, long row, CancellationToken ct) => throw new InjectedStop();
    }
}
