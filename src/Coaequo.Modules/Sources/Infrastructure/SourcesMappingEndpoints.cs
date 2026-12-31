
using System.Text;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Coaequo.Modules.Sources.Infrastructure;

public static class SourcesMappingEndpoints
{
    private sealed class UploadIngressGate : IDisposable
    {
        public UploadIngressGate() { }
        public SemaphoreSlim Slots { get; } = new(2,2);
        public void Dispose() => Slots.Dispose();
    }

    public static IServiceCollection AddSourcesMapping(this IServiceCollection services, IConfiguration config)
    {
        // An unconfigured S3 client is lazy so API readiness can still inspect PostgreSQL independently.
        services.AddSingleton(new ImportLimits(config));
        services.AddSingleton<IRawObjectStore>(_ => new S3ObjectStore(config));
        services.AddSingleton<UploadIngressGate>();
        services.AddSingleton<ISnapshotReader, SnapshotReader>();
        services.AddSingleton<SourcesService>();
        services.AddSingleton<ImportJobHandler>();
        services.AddSingleton<IMappingSuggestionService, RuleMappingSuggestionService>();
        services.AddSingleton<MappingReviewService>();
        services.AddSingleton<IPublishedMappingReader>(sp => sp.GetRequiredService<MappingReviewService>());
        services.AddSingleton<TypedMappingService>();
        services.AddSingleton<ITypedPublishedMappingReader>(sp=>sp.GetRequiredService<TypedMappingService>());
        return services;
    }

    public static RouteGroupBuilder MapSourcesMapping(this RouteGroupBuilder parent)
    {
        var api = parent.MapGroup("");
        api.AddEndpointFilter(async (invocation, next) =>
        {
            try
            {
                return await next(invocation);
            }
            catch (SourceProblemException ex)
            {
                var fields = new Dictionary<string, object?> { ["code"] = ex.Code };
                if (ex.ExistingDatasetId is not null)
                    fields["existingDatasetId"] = ex.ExistingDatasetId;
                if (ex.ExistingSnapshotId is not null)
                    fields["existingSnapshotId"] = ex.ExistingSnapshotId;
                return Results.Problem(statusCode: ex.StatusCode, title: ex.Code, extensions: fields);
            }
            catch (CsvImportException ex)
            {
                return Problem(ex.Code, ex.Code == "upload_too_large" ? 413 : 400);
            }
            catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
            {
                return Problem("upload_form_invalid", 400);
            }
        });

        api.MapGet("/connections", async (HttpContext http, SourcesService service, Guid? after, int? limit, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.ListConnectionsAsync(scope.TenantId!.Value, after, limit ?? 50, ct));
        });
        api.MapPost("/connections", async (HttpContext http, SourcesService service, CreateConnection input, CancellationToken ct) =>
        {
            var scope = http.RequireTenant("Engineer", "TenantAdmin");
            var connection = await service.CreateConnectionAsync(scope, input, ct);
            return Results.Created($"/api/v1/connections/{connection.Id}", connection);
        });
        api.MapGet("/datasets", async (HttpContext http, SourcesService service, Guid? after, int? limit, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.ListDatasetsAsync(scope.TenantId!.Value, after, limit ?? 50, scope.HasRole("Engineer"), ct));
        });
        api.MapPost("/datasets/imports", UploadAsync);
        api.MapGet("/datasets/{id:guid}/snapshots", async (HttpContext http, SourcesService service, Guid id,
            Guid? after, int? limit, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.ListSnapshotsAsync(scope.TenantId!.Value, id, after, limit ?? 50, scope.HasRole("Engineer"), ct));
        });
        api.MapGet("/snapshots/{id:guid}/profile", async (HttpContext http, SourcesService service, Guid id, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.GetProfileAsync(scope.TenantId!.Value, id, scope.HasRole("Engineer"), ct));
        });
        api.MapPost("/snapshots/{id:guid}/resume", async (HttpContext http, SourcesService service, Guid id, ResumeImport input, CancellationToken ct) =>
        {
            var scope = http.RequireTenant("Engineer");
            var snapshot = await service.ResumeAsync(scope, id, input, ct);
            return Results.Accepted($"/api/v1/snapshots/{snapshot.Id}/profile", snapshot);
        });

        api.MapGet("/mappings", async (HttpContext http, MappingReviewService service, Guid? after, int? limit, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.ListAsync(scope.TenantId!.Value, after, limit ?? 50, ct));
        });
        api.MapPost("/mappings", async (HttpContext http, MappingReviewService service, CreateMapping input, CancellationToken ct) =>
        {
            var scope = http.RequireTenant("Engineer");
            var view = await service.CreateAsync(scope, input, ct);
            return Results.Created($"/api/v1/mappings/{view.Id}", view);
        });
        api.MapGet("/mappings/{id:guid}", async (HttpContext http, MappingReviewService service, Guid id, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.GetAsync(scope.TenantId!.Value, id, scope.HasRole("Engineer"), null, ct));
        });
        api.MapGet("/mappings/{id:guid}/versions/{version:long}/fields", async (HttpContext http,
            MappingReviewService service, Guid id, long version, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.GetAsync(scope.TenantId!.Value, id, scope.HasRole("Engineer"), version, ct));
        });
        api.MapGet("/mappings/{id:guid}/versions/{version:long}/fields/{field}/preview", async (HttpContext http,
            MappingReviewService service, Guid id, long version, string field, CancellationToken ct) =>
        {
            var scope = http.RequireTenant();
            return Results.Ok(await service.PreviewAsync(scope.TenantId!.Value, id, field, version, ct));
        });
        api.MapPost("/mappings/{id:guid}/decisions", async (HttpContext http, MappingReviewService service,
            Guid id, MappingDecision input, CancellationToken ct) =>
        {
            var scope = http.RequireTenant("Engineer");
            return Results.Ok(await service.DecideAsync(scope, id, input, ct));
        });
        api.MapPost("/mappings/{id:guid}/publish", async (HttpContext http, MappingReviewService service,
            Guid id, PublishMapping input, CancellationToken ct) =>
        {
            var scope = http.RequireTenant("Engineer");
            return Results.Ok(await service.PublishAsync(scope, id, input, ct));
        });
        api.MapGet("/typed-mappings/policy",async (HttpContext http,TypedMappingService service,CancellationToken ct)=>
            Results.Ok(await service.GetPolicyAsync(http.RequireTenant(),ct)));
        api.MapGet("/typed-mappings",async (HttpContext http,TypedMappingService service,Guid? after,int? limit,CancellationToken ct)=>
            Results.Ok(await service.ListAsync(http.RequireTenant(),after,limit??50,ct)));
        api.MapPost("/typed-mappings",async (HttpContext http,TypedMappingService service,CreateTypedMapping input,CancellationToken ct)=>
        {
            var view=await service.CreateAsync(http.RequireTenant("Engineer"),input,ct);
            return Results.Created($"/api/v1/typed-mappings/{view.Id}",view);
        });
        api.MapGet("/typed-mappings/{id:guid}",async (HttpContext http,TypedMappingService service,Guid id,CancellationToken ct)=>
            Results.Ok(await service.GetAsync(http.RequireTenant(),id,null,ct)));
        api.MapGet("/typed-mappings/{id:guid}/versions/{version:long}/fields",async (
            HttpContext http,TypedMappingService service,Guid id,long version,CancellationToken ct)=>
            Results.Ok(await service.GetAsync(http.RequireTenant(),id,version,ct)));
        api.MapGet("/typed-mappings/{id:guid}/versions/{version:long}/fields/{field}/preview",async (
            HttpContext http,TypedMappingService service,Guid id,long version,string field,CancellationToken ct)=>
            Results.Ok(await service.PreviewAsync(http.RequireTenant(),id,version,field,ct)));
        api.MapPost("/typed-mappings/{id:guid}/decisions",async (HttpContext http,TypedMappingService service,
            Guid id,MappingDecision input,CancellationToken ct)=>
            Results.Ok(await service.DecideAsync(http.RequireTenant("Engineer"),id,input,ct)));
        api.MapPost("/typed-mappings/{id:guid}/publish",async (HttpContext http,TypedMappingService service,
            Guid id,PublishTypedMapping input,CancellationToken ct)=>
            Results.Ok(await service.PublishAsync(http.RequireTenant("Engineer"),id,input,ct)));
        return parent;
    }

    private static async Task<IResult> UploadAsync(HttpContext http, SourcesService service, ImportLimits limits,
        UploadIngressGate ingress, CancellationToken ct)
    {
        var scope = http.RequireTenant("Engineer");
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var media) ||
            !string.Equals(media.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return Problem("upload_multipart_required", 415);

        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128)
            return Problem("upload_form_invalid", 400);
        var totalLimit = limits.MaxUploadBytes + 32 * 1024;
        if (http.Request.ContentLength is long len && len > totalLimit)
            return Problem("upload_too_large", 413);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } max)
            max.MaxRequestBodySize = totalLimit;
        if (!await ingress.Slots.WaitAsync(0, ct))
            return Problem("upload_slots_full", 429);

        RawFile? file = null;
        try
        {
            var reader = new MultipartReader(boundary, http.Request.Body)
            {
                HeadersCountLimit = 10,
                HeadersLengthLimit = 6 * 1024,
                BodyLengthLimit = totalLimit
            };
            var fields = new Dictionary<string,string>(StringComparer.Ordinal);
            MultipartSection? section;
            while ((section = await reader.ReadNextSectionAsync(ct)) is not null)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !string.Equals(disposition.DispositionType.Value, "form-data", StringComparison.OrdinalIgnoreCase))
                    return Problem("upload_form_invalid", 400);
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if (name == "file")
                {
                    var filename = (disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
                    filename = filename?.Trim('"');
                    if (file is not null || !SafeFilename(filename))
                        return Problem("upload_filename_invalid", 400);
                    file = await RawFile.ReadAsync(section.Body, limits.MaxUploadBytes, ct);
                    continue;
                }
                if (name is not ("datasetName" or "sourceConnectionId" or "encoding" or "delimiter" or "hasHeader" or "duplicatePolicy")
                    || fields.ContainsKey(name) || disposition.FileName.HasValue || disposition.FileNameStar.HasValue)
                    return Problem("upload_form_invalid", 400);

                var buffer = new byte[1_025];
                int length = await section.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
                if (length == buffer.Length)
                    return Problem("upload_form_invalid", 400);
                fields.Add(name, new UTF8Encoding(false,true).GetString(buffer,0,length));
            }
            if (file is null || !fields.TryGetValue("datasetName", out var dataset) ||
                !Guid.TryParse(fields.GetValueOrDefault("sourceConnectionId"), out var source) ||
                !fields.TryGetValue("encoding", out var encoding) ||
                !fields.TryGetValue("delimiter", out var delimiter) ||
                !bool.TryParse(fields.GetValueOrDefault("hasHeader"), out var header) || !header)
                return Problem("csv_dialect_confirmation_required", 400);

            var separator = delimiter switch { "," => ',', ";" => ';', "\t" or "\\t" => '\t', _ => '\0' };
            var result = await service.UploadAsync(scope, dataset, source, new(encoding, separator), file,
                fields.GetValueOrDefault("duplicatePolicy"), ct);
            return result.Status == "Sealed" ? Results.Ok(result)
                : Results.Accepted($"/api/v1/snapshots/{result.Id}/profile", result);
        }
        finally
        {
            if (file is not null)
                await file.DisposeAsync();
            ingress.Slots.Release();
        }
    }

    private static bool SafeFilename(string? name) => name is { Length: > 4 and <= 128 }
        && name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && !name.Contains('/')
        && !name.Contains('\\') && !name.Contains(':') && !name.Any(char.IsControl);

    private static IResult Problem(string code, int statusCode) => Results.Problem(
        statusCode: statusCode, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });
}
