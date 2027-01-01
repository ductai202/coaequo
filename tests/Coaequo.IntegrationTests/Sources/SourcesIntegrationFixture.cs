
using System.Security.Cryptography;
using System.Net.Http;
using System.Net.Sockets;
using Amazon.S3;
using System.Text;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Sources;

public sealed class SourcesIntegrationFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();
    private readonly IContainer _objects;
    private readonly string _access = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    private readonly string _secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public SourcesIntegrationFixture()
    {
        _objects = new ContainerBuilder("chrislusf/seaweedfs:4.59")
            .WithEnvironment("AWS_ACCESS_KEY_ID", _access)
            .WithEnvironment("AWS_SECRET_ACCESS_KEY", _secret)
            .WithEnvironment("S3_BUCKET", "coaequo-raw")
            .WithPortBinding(8333, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilExternalTcpPortIsAvailable(8333))
            .Build();
    }

    public Guid TenantA { get; } = Guid.NewGuid();
    public Guid TenantB { get; } = Guid.NewGuid();
    public CurrentScope EngineerA => new(ActorA, TenantA, "Synthetic A", "Tenant A", ["Engineer"], false, "test-fixture-csrf-A");
    public CurrentScope EngineerB => new(ActorB, TenantB, "Synthetic B", "Tenant B", ["Engineer"], false, "test-fixture-csrf-B");
    public Guid ActorA { get; } = Guid.NewGuid();
    public Guid ActorB { get; } = Guid.NewGuid();
    public Store Store { get; private set; } = null!;
    public S3ObjectStore Objects { get; private set; } = null!;
    public ImportLimits Limits { get; private set; } = null!;
    public IConfiguration Config { get; private set; } = null!;
    public string Owner => _postgres.GetConnectionString();
    public SourcesService Service => new(Store, new DiagnosticObjectStore(Objects), Limits);
    public SnapshotReader Reader => new(Store);

    public ValueTask InitializeAsync()=>InitializeCoreAsync(null);

    internal ValueTask InitializeAtMigrationAsync(string migration)=>InitializeCoreAsync(migration);

    private async ValueTask InitializeCoreAsync(string? migration)
    {
        var ct = TestContext.Current.CancellationToken;
        await Task.WhenAll(_postgres.StartAsync(ct), _objects.StartAsync(ct));
        string password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(22));
        string appCs = new NpgsqlConnectionStringBuilder(Owner) { Username = "coaequo_app", Password = password }.ConnectionString;
        Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Migrator"] = Owner, ["ConnectionStrings:App"] = appCs,
            ["Coaequo:Pool:App"] = "3",
            ["Coaequo:Import:BatchRows"] = "2",
            ["Coaequo:S3:Endpoint"] = $"http://{_objects.Hostname}:{_objects.GetMappedPublicPort(8333)}",
            ["Coaequo:S3:Bucket"] = "coaequo-raw", ["Coaequo:S3:AccessKey"] = _access,
            ["Coaequo:S3:SecretKey"] = _secret, ["Coaequo:S3:AllowHttp"] = "true"
        }).Build();
        if(migration is null) await DatabaseMigrator.RunAsync(Config,ct);
        else
        {
            await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(Owner).Options);
            await db.GetService<IMigrator>().MigrateAsync(migration,ct);
        }
        await using var admin = new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync(new CommandDefinition($"ALTER ROLE coaequo_app LOGIN PASSWORD '{password}';", cancellationToken: ct));
        await admin.ExecuteAsync(new CommandDefinition("""
            INSERT INTO access.tenant(id,name) VALUES (@TenantA,'Synthetic A'),(@TenantB,'Synthetic B');
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@ActorA,'https://fixture.invalid','engineerA','Synthetic A'),
                  (@ActorB,'https://fixture.invalid','engineerB','Synthetic B');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@TenantA,@ActorA,'Synthetic A',ARRAY['Engineer']),(@TenantB,@ActorB,'Synthetic B',ARRAY['Engineer']);
            """, new { TenantA, TenantB, ActorA, ActorB }, cancellationToken: ct));
        Store = new Store(Config);
        Objects = new S3ObjectStore(Config);
        Limits = new ImportLimits(Config);
        // A TCP listener does not prove bucket/volume provisioning or a usable signed request.
        // Probe only the disposable fixture, before any domain command or application assertion.
        await WaitForObjectReadinessAsync(ct);
    }

    private async Task WaitForObjectReadinessAsync(CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var probeToken=deadline.Token;
        var probeTenant=Guid.NewGuid();
        while(true)
        {
            try
            {
                await using var input=new MemoryStream("fixture readiness"u8.ToArray());
                await using var raw=await RawFile.ReadAsync(input,64,probeToken);
                var probeId=Guid.NewGuid();
                await Objects.PutAsync(probeTenant,probeId,raw,probeToken);
                await using var verified=await Objects.GetVerifiedAsync(probeTenant,probeId,raw.Length,raw.Sha256,probeToken);
                return;
            }
            catch(Exception ex) when (!probeToken.IsCancellationRequested &&
                (ex is AmazonS3Exception aws && (aws.ErrorCode=="NoSuchBucket" || (int)aws.StatusCode == 0 || (int)aws.StatusCode>=500)
                 || ex is HttpRequestException or HttpIOException or TimeoutException
                 // Linux may surface a TCP reset as IOException rather than HttpIOException.
                 || ex is IOException { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionReset } }))
            {
                TestContext.Current.SendDiagnosticMessage("Disposable SeaweedFS startup not ready: {0}",Describe(ex));
                await Task.Delay(TimeSpan.FromMilliseconds(250),probeToken);
            }
        }
    }

    private static string Describe(Exception exception)=>exception is AmazonS3Exception aws
        ? $"S3 status={(int)aws.StatusCode}, error={aws.ErrorCode ?? "unknown"}, type={aws.GetType().Name}"
        : exception.GetType().Name;

    // Report only SDK error categories, never a signed URL, credential, payload or provider body.
    private sealed class DiagnosticObjectStore(S3ObjectStore inner):IRawObjectStore
    {
        public async Task PutAsync(Guid tenantId,Guid snapshotId,RawFile raw,CancellationToken ct)
        {
            try { await inner.PutAsync(tenantId,snapshotId,raw,ct); }
            catch(Exception ex) when (ex is not OperationCanceledException)
            {
                TestContext.Current.TestOutputHelper?.WriteLine("Source fixture signed PUT failed: "+Describe(ex));
                throw;
            }
        }
        public Task<RawFile> GetVerifiedAsync(Guid tenantId,Guid snapshotId,long size,string sha256,CancellationToken ct)=>
            inner.GetVerifiedAsync(tenantId,snapshotId,size,sha256,ct);
    }

    public async Task<(SnapshotView Snapshot, ConnectionView Connection)> UploadAsync(string label, string csv, CurrentScope scope,
        CancellationToken ct)
    {
        var connection = await Service.CreateConnectionAsync(scope, new(label, "CsvSource"), ct);
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        await using var raw = await RawFile.ReadAsync(stream, Limits.MaxUploadBytes, ct);
        var snapshot = await Service.UploadAsync(scope, label, connection.Id, new("utf-8", ','), raw, null, ct);
        return (snapshot, connection);
    }

    public async ValueTask DisposeAsync()
    {
        Objects?.Dispose();
        if (Store is not null)
            await Store.DisposeAsync();
        await _postgres.DisposeAsync();
        await _objects.DisposeAsync();
    }
}
