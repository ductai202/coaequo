
using System.Net;
using System.Text;
using Amazon.S3;
using Coaequo.Modules.Sources.Infrastructure;

namespace Coaequo.IntegrationTests.Sources;

public sealed class UploadLimitsTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Real_S3_rejects_overwriting_immutable_key_and_checks_scope_size_and_digest()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        var original = Encoding.UTF8.GetBytes("emp_no,legal_name\n001,Synthetic A");
        byte[] changed = Encoding.UTF8.GetBytes("emp_no,legal_name\n002,Synthetic B");
        await using var a = new MemoryStream(original);
        await using var b = new MemoryStream(changed);
        await using var first = await RawFile.ReadAsync(a, original.Length, ct);
        await using var second = await RawFile.ReadAsync(b, original.Length, ct);
        await fixture.Objects.PutAsync(fixture.TenantA, id, first, ct);
        var overwrite = await Assert.ThrowsAsync<AmazonS3Exception>(() => fixture.Objects.PutAsync(fixture.TenantA,id,second,ct));
        Assert.True(overwrite.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed);

        await using var restored = await fixture.Objects.GetVerifiedAsync(fixture.TenantA, id, first.Length, first.Sha256, ct);
        await using var actual = new MemoryStream();
        await restored.ResetStream().CopyToAsync(actual, ct);
        Assert.Equal(original, actual.ToArray());
        var digest = await Assert.ThrowsAsync<CsvImportException>(() =>
            fixture.Objects.GetVerifiedAsync(fixture.TenantA, id, first.Length, second.Sha256, ct));
        Assert.Equal("object_integrity_mismatch", digest.Code);
        var scope = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() =>
            fixture.Objects.GetVerifiedAsync(fixture.TenantB, id, first.Length, first.Sha256, ct));
        Assert.Equal(HttpStatusCode.NotFound, scope.StatusCode);
    }

    [Fact]
    public async Task Bounded_input_rejects_oversize_without_an_admitted_snapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var input = new MemoryStream(new byte[33]);
        var problem = await Assert.ThrowsAsync<CsvImportException>(() => RawFile.ReadAsync(input,32,ct));
        Assert.Equal("upload_too_large",problem.Code);
    }
}
