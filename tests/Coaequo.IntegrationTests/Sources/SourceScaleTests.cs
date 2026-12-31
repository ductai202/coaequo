
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Coaequo.DataGenerator;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Coaequo.IntegrationTests.Sources;

public sealed class SourceScaleTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    [Theory]
    [Trait("Category", "Scale")]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Generated_learners_are_profiled_and_sealed_with_exact_large_scale_accounting(int rows)
    {
        var ct = TestContext.Current.CancellationToken;
        const int seed = 42;
        const int batch = 500;
        var ownDirectory = Directory.CreateTempSubdirectory("coaequo-sources-scale-");
        try
        {
            var manifest = await LearnerFixtureGenerator.GenerateAsync(seed,rows,ownDirectory.FullName,ct);
            var source = Assert.Single(manifest.Files,x => x.Name == "learners.csv");
            var config = new ConfigurationBuilder().AddConfiguration(fixture.Config)
                .AddInMemoryCollection(new Dictionary<string,string?> { ["Coaequo:Import:BatchRows"] = batch.ToString(CultureInfo.InvariantCulture) })
                .Build();
            var limits = new ImportLimits(config);
            var service = new SourcesService(fixture.Store,fixture.Objects,limits);
            var label = $"scale-learner-{rows}";
            var connection = await service.CreateConnectionAsync(fixture.EngineerA,new(label,"CsvSource"),ct);
            using var process = Process.GetCurrentProcess();
            long initialWorkingSet = process.WorkingSet64;
            long initialAllocated = GC.GetTotalAllocatedBytes();
            int initialGen2 = GC.CollectionCount(2);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var sampling = SampleWorkingSetAsync(initialWorkingSet, stop.Token);
            var timer = Stopwatch.StartNew();
            await using var input = File.OpenRead(Path.Join(ownDirectory.FullName,source.Name));
            await using var raw = await RawFile.ReadAsync(input,limits.MaxUploadBytes,ct);
            Assert.Equal(source.Sha256,raw.Sha256);
            var queued = await service.UploadAsync(fixture.EngineerA,label,connection.Id,new("utf-8",','),raw,null,ct);
            var upload = timer.Elapsed;
            try
            {
                Assert.True(await new ImportJobHandler(fixture.Store,fixture.Objects,limits).ProcessOneAsync(fixture.TenantA,ct));
            }
            finally
            {
                await stop.CancelAsync();
            }
            var ingest = timer.Elapsed - upload;
            var peak = await sampling;
            var profile = await service.GetProfileAsync(fixture.TenantA,queued.Id,true,ct);
            Assert.True(profile.Complete);
            Assert.Equal((rows,(long)rows,0L),(profile.Snapshot.Read,profile.Snapshot.Accepted,profile.Snapshot.Rejected));
            Assert.All(profile.Fields, field => Assert.Equal((long)rows,
                field.Presence.Missing + field.Presence.Null + field.Presence.Empty + field.Presence.Placeholder + field.Presence.Value));

            var report = new
            {
                Scope = "Source upload, durable import and exact profile only; not full learner migration",
                Rows = rows, Seed = seed, BatchRows = batch, FileBytes = source.Bytes, source.Sha256,
                UploadMilliseconds = Math.Round(upload.TotalMilliseconds,1), ImportAndProfileMilliseconds = Math.Round(ingest.TotalMilliseconds,1),
                IngestRowsPerSecond = Math.Round(rows/ingest.TotalSeconds,1),
                ProcessWorkingSetBeforeBytes = initialWorkingSet, ProcessWorkingSetSampledPeakBytes = peak,
                TestProcessManagedBytesAllocated = GC.GetTotalAllocatedBytes() - initialAllocated,
                TestProcessGen2Collections = GC.CollectionCount(2) - initialGen2,
                LogicalProcessors = Environment.ProcessorCount,
                Postgres = "18-alpine", ObjectStore = "SeaweedFS 4.59",
                Limitations = "100ms sampling of test worker process; does not include DB, object-store processes or establish an SLO."
            };
            var json = JsonSerializer.Serialize(report);
            TestContext.Current.TestOutputHelper?.WriteLine(json);
            if (Environment.GetEnvironmentVariable("COAEQUO_SOURCE_METRICS_DIR") is { Length: > 0 } metrics)
            {
                var destination = Directory.CreateDirectory(metrics);
                await using var output = new FileStream(Path.Join(destination.FullName,$"source-{rows}-{Guid.NewGuid():N}.json"),
                    FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                await JsonSerializer.SerializeAsync(output,report,cancellationToken:ct);
            }
        }
        finally
        {
            foreach (var name in new[] {"learners.csv","learner-encoding-windows-1258.csv","target-seed-cases.json","manifest.json","manifest.json.tmp"})
                File.Delete(Path.Join(ownDirectory.FullName,name));
            ownDirectory.Delete(recursive:false);
        }
    }

    private static async Task<long> SampleWorkingSetAsync(long before, CancellationToken ct)
    {
        var peak = before;
        using var process = Process.GetCurrentProcess();
        using var periodic = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await periodic.WaitForNextTickAsync(ct))
            {
                process.Refresh();
                peak = Math.Max(peak,process.WorkingSet64);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        return peak;
    }
}
