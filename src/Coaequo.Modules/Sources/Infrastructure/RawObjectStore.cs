
using System.Buffers;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;

namespace Coaequo.Modules.Sources.Infrastructure;

public sealed class ImportLimits
{
    public const long DefaultUploadBytes = 100L * 1024 * 1024;
    public const int DefaultBatchRows = 500;
    public const long MaxRows = 500_000;
    public int PageLimit { get; }
    public long MaxUploadBytes { get; }

    public ImportLimits(IConfiguration config)
    {
        MaxUploadBytes = config.GetValue("Coaequo:S3:MaxUploadBytes", DefaultUploadBytes);
        PageLimit = config.GetValue("Coaequo:Import:BatchRows", DefaultBatchRows);
        if (MaxUploadBytes is < 16 or > 512L * 1024 * 1024 || PageLimit is < 1 or > 500)
            throw new InvalidOperationException("Import limits out of allowed range.");
    }
}

public sealed class RawFile : IAsyncDisposable
{
    private readonly FileStream _file;
    public string Sha256 { get; }
    public long Length { get; }
    public Stream ResetStream()
    {
        _file.Position = 0;
        return _file;
    }

    private RawFile(FileStream file, string sha256, long length)
    {
        _file = file;
        Sha256 = sha256;
        Length = length;
    }

    public static async Task<RawFile> ReadAsync(Stream source, long limit, CancellationToken ct)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit));
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose,
            BufferSize = 64 * 1024
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var file = new FileStream(Path.Join(Path.GetTempPath(), "coaequo-" + Guid.NewGuid().ToString("N") + ".upload"), options);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        long length = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer.AsMemory(0, 64 * 1024), ct)) != 0)
            {
                if (length > limit - count)
                    throw new CsvImportException("upload_too_large");
                await file.WriteAsync(buffer.AsMemory(0, count), ct);
                digest.AppendData(buffer.AsSpan(0, count));
                length += count;
            }
            if (length == 0)
                throw new CsvImportException("csv_empty_upload");
            await file.FlushAsync(ct);
            return new(file, Convert.ToHexStringLower(digest.GetHashAndReset()), length);
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public ValueTask DisposeAsync() => _file.DisposeAsync();
}

public interface IRawObjectStore
{
    Task PutAsync(Guid tenantId, Guid snapshotId, RawFile raw, CancellationToken ct);
    Task<RawFile> GetVerifiedAsync(Guid tenantId, Guid snapshotId, long size, string sha256, CancellationToken ct);
}

public sealed class S3ObjectStore(IConfiguration configuration) : IRawObjectStore, IDisposable
{
    private readonly Lazy<AmazonS3Client> _client = new(() => CreateClient(configuration));

    public static string Key(Guid tenantId, Guid snapshotId)
    {
        if (tenantId == Guid.Empty || snapshotId == Guid.Empty)
            throw new ArgumentException("A scoped immutable object ID is required.");
        return $"{tenantId:N}/snapshots/{snapshotId:N}.csv";
    }

    public async Task PutAsync(Guid tenantId, Guid snapshotId, RawFile raw, CancellationToken ct)
    {
        var result = await _client.Value.PutObjectAsync(new PutObjectRequest
        {
            BucketName = Bucket(configuration),
            Key = Key(tenantId, snapshotId),
            ContentType = "application/octet-stream",
            InputStream = raw.ResetStream(),
            AutoCloseStream = false,
            AutoResetStreamPosition = false,
            UseChunkEncoding = false,
            IfNoneMatch = "*"
        }, ct);
        if (result.HttpStatusCode is not (System.Net.HttpStatusCode.OK or System.Net.HttpStatusCode.Created))
            throw new CsvImportException("object_write_incomplete");
    }

    public async Task<RawFile> GetVerifiedAsync(Guid tenantId, Guid snapshotId, long size, string sha256, CancellationToken ct)
    {
        using var response = await _client.Value.GetObjectAsync(Bucket(configuration), Key(tenantId, snapshotId), ct);
        if (response.ContentLength != size)
            throw new CsvImportException("object_length_mismatch");
        RawFile? copy = null;
        try
        {
            copy = await RawFile.ReadAsync(response.ResponseStream, size, ct);
            if (copy.Length != size || !string.Equals(copy.Sha256, sha256, StringComparison.Ordinal))
                throw new CsvImportException("object_integrity_mismatch");
            var verified = copy;
            copy = null;
            return verified;
        }
        finally
        {
            if (copy is not null)
                await copy.DisposeAsync();
        }
    }

    private static string Bucket(IConfiguration config) =>
        config["Coaequo:S3:Bucket"] ?? throw new InvalidOperationException("Object bucket not configured.");

    private static AmazonS3Client CreateClient(IConfiguration config)
    {
        var endpoint = config["Coaequo:S3:Endpoint"] ?? throw new InvalidOperationException("Object endpoint not configured.");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !config.GetValue("Coaequo:S3:AllowHttp", false))))
            throw new InvalidOperationException("Object endpoint is not a permitted deployment URL.");
        var access = config["Coaequo:S3:AccessKey"] ?? throw new InvalidOperationException("Object access key not configured.");
        var secret = config["Coaequo:S3:SecretKey"] ?? throw new InvalidOperationException("Object secret key not configured.");
        return new(new BasicAWSCredentials(access, secret), new AmazonS3Config
        {
            ServiceURL = uri.AbsoluteUri,
            ForcePathStyle = true,
            AuthenticationRegion = config["Coaequo:S3:Region"] ?? "us-east-1",
            Timeout = TimeSpan.FromSeconds(60),
            MaxErrorRetry = 1
        });
    }

    public void Dispose()
    {
        if (_client.IsValueCreated)
            _client.Value.Dispose();
    }
}
