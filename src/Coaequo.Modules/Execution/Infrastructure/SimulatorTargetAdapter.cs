using System.Net;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Coaequo.Modules.Execution.Infrastructure;

internal interface ITargetWriteAdapter
{
    Task<DispatchReceipt> SendAsync(DispatchCommand command,CancellationToken ct);
}

internal sealed record DispatchCommand(Guid TenantId,string Alias,Guid NamespaceId,string Identity,
    byte[] Payload,string Digest,long? ExpectedVersion,string Operation,string EffectKey);

internal sealed record DispatchReceipt(string State,string Evidence,string? TargetId=null,long? TargetVersion=null);

internal sealed class SimulatorTransport(IHttpClientFactory clients,IConfiguration config,ILogger<SimulatorTransport>? logger=null)
{
    private static readonly ActivitySource Telemetry=new("Coaequo");

    internal TargetBinding Bind(Guid tenant,string alias)
    {
        if (alias is not ("primary" or "secondary" or "nonidempotent"))
        {
            throw new ScopeException("target_binding_missing",409);
        }

        var section = config.GetSection("Coaequo:Targets:Tenants:"+tenant.ToString("D")+":"+alias);
        var route = section["Route"];
        var token = section["AccessToken"];
        if (route is null || route.Length is < 1 or > 64 || route.Any(c=> !char.IsAsciiLetterOrDigit(c) && c!='-') ||
            string.IsNullOrEmpty(token) || !Guid.TryParse(section["CanonicalNamespaceId"],out var id) || id==Guid.Empty ||
            !Uri.TryCreate(config["Coaequo:Targets:BaseAddress"],UriKind.Absolute,out var baseAddress) ||
            baseAddress.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseAddress.UserInfo) ||
            baseAddress.AbsolutePath!="/" || !string.IsNullOrEmpty(baseAddress.Query))
        {
            throw new ScopeException("target_binding_missing",409);
        }
        return new TargetBinding(baseAddress,route,token,id);
    }

    internal async Task<HttpResponseMessage> RequestAsync(TargetBinding binding,HttpMethod method,string subpath,
        Action<HttpRequestMessage>? configure,CancellationToken ct,string protocol="v1")
    {
        if(protocol is not("v1" or "v2") || (protocol=="v2" && method!=HttpMethod.Get)) throw new InvalidOperationException("Typed transport is read-only at validation stage.");
        using var client=clients.CreateClient("coaequo-local-simulator");
        using var request=new HttpRequestMessage(method,
            new Uri(binding.BaseAddress,"/sim/"+protocol+"/"+binding.Route+"/"+subpath));
        var operation=method==HttpMethod.Put?"write":subpath=="capabilities"?"capability":"lookup";
        using var activity=Telemetry.StartActivity("target.simulator.request",ActivityKind.Client);
        activity?.SetTag("coaequo.target.operation",operation);
        var correlation=activity?.TraceId.ToString()??Activity.Current?.TraceId.ToString()??Guid.CreateVersion7().ToString("N");
        request.Headers.TryAddWithoutValidation("X-Coaequo-Correlation",correlation);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",binding.AccessToken);
        configure?.Invoke(request);
        var response=await client.SendAsync(request,HttpCompletionOption.ResponseContentRead,ct);
        activity?.SetTag("http.response.status_code",(int)response.StatusCode);
        // No target URI, canonical identity, payload, key or connector headers in traces or logs.
        logger?.LogDebug("Target {TargetOperation} returned {StatusCode}; correlation {CorrelationId}",
            operation,(int)response.StatusCode,correlation);
        return response;
    }
}

internal sealed record TargetBinding(Uri BaseAddress,string Route,string AccessToken,Guid CanonicalNamespaceId);

internal sealed class SimulatorOutcomeReader(SimulatorTransport transport) : ITargetOutcomeReader
{
    public async Task<TargetCapability> GetCapabilityAsync(Guid tenantId,string alias,CancellationToken ct)
    {
        var binding=transport.Bind(tenantId,alias);
        try
        {
            using var response=await transport.RequestAsync(binding,HttpMethod.Get,"capabilities",null,ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new TargetUnavailableException("target_capability_unavailable");
            }
            var capability=await response.Content.ReadFromJsonAsync<TargetCapability>(ct);
            if (capability is null || capability.CanonicalNamespaceId!=binding.CanonicalNamespaceId ||
                capability.IdentityContractRevision!="sim-learner-v1" ||
                capability.IdempotencyRetentionSeconds<0)
            {
                throw new TargetUnavailableException("target_contract_mismatch");
            }
            return capability;
        }
        catch(Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new TargetUnavailableException("target_capability_unavailable");
        }
    }

    public async Task<TargetLookup> LookupAsync(Guid tenantId,string alias,Guid namespaceId,string identity,CancellationToken ct)
    {
        var binding=transport.Bind(tenantId,alias);
        if (binding.CanonicalNamespaceId!=namespaceId || ExecutionSafety.CanonicalIdentity(identity)!=identity)
        {
            throw new TargetUnavailableException("target_identity_contract_mismatch");
        }
        try
        {
            using var response=await transport.RequestAsync(binding,HttpMethod.Get,
                "learners/"+Uri.EscapeDataString(identity),null,ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new TargetUnavailableException("target_lookup_unavailable");
            }
            var result=await response.Content.ReadFromJsonAsync<TargetLookup>(ct);
            if (result is null || result.CanonicalNamespaceId!=namespaceId || result.Identity!=identity ||
                result.Proof is not ("found" or "absentAtRead" or "inconclusive" or "duplicate") ||
                result.Records is null || result.Records.Count>32)
            {
                throw new TargetUnavailableException("target_lookup_contract_mismatch");
            }
            return result;
        }
        catch(Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new TargetUnavailableException("target_lookup_unavailable");
        }
    }
}

internal sealed class SimulatorTargetAdapter(SimulatorTransport transport) : ITargetWriteAdapter
{
    public async Task<DispatchReceipt> SendAsync(DispatchCommand command,CancellationToken ct)
    {
        var binding=transport.Bind(command.TenantId,command.Alias);
        if (binding.CanonicalNamespaceId!=command.NamespaceId ||
            ExecutionSafety.CanonicalIdentity(command.Identity)!=command.Identity ||
            ExecutionSafety.Digest(command.Payload)!=command.Digest)
        {
            return new("NotDispatched","local_contract_or_digest_mismatch");
        }

        try
        {
            using var response=await transport.RequestAsync(binding,HttpMethod.Put,
                "learners/"+Uri.EscapeDataString(command.Identity),message =>
                {
                    message.Content=new ByteArrayContent(command.Payload);
                    message.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
                    message.Headers.TryAddWithoutValidation("X-Effect-Key",command.EffectKey);
                    if (command.ExpectedVersion is { } version)
                    {
                        message.Headers.IfMatch.Add(new EntityTagHeaderValue("\""+version.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\""));
                    }
                    else
                    {
                        message.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
                    }
                },ct);

            if (response.StatusCode==HttpStatusCode.PreconditionFailed)
            {
                var problem=await response.Content.ReadFromJsonAsync<Problem>(ct);
                return problem?.Code=="precondition_failed"
                    ? new("Rejected","target_precondition_failed")
                    : new("Unknown","unverified_rejection");
            }
            if (!response.IsSuccessStatusCode)
            {
                return new("Unknown","target_response_unverified");
            }

            var receipt=await response.Content.ReadFromJsonAsync<RemoteReceipt>(ct);
            return receipt is not null && receipt.CanonicalNamespaceId==command.NamespaceId &&
                   receipt.Identity==command.Identity && receipt.PayloadDigest==command.Digest &&
                   receipt.ExpectedVersion==command.ExpectedVersion && receipt.Operation==command.Operation &&
                   receipt.EffectKey==command.EffectKey && !string.IsNullOrWhiteSpace(receipt.TargetId) &&
                   receipt.TargetVersion>(command.ExpectedVersion??0)
                ? new("Applied","authoritative_write_receipt",receipt.TargetId,receipt.TargetVersion)
                : new("Unknown","receipt_mismatch");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return new("Unknown","transport_outcome_unknown");
        }
    }

    private sealed record Problem(string Code);
    private sealed record RemoteReceipt(Guid CanonicalNamespaceId,string Identity,string TargetId,long TargetVersion,
        string PayloadDigest,long? ExpectedVersion,string Operation,string EffectKey);
}

public static class ExecutionComposition
{
    public static IServiceCollection AddExecution(this IServiceCollection services,bool allowWorkerWrites)
    {
        services.AddHttpClient("coaequo-local-simulator",client =>
        {
            client.Timeout=TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize=512*1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect=false,
            MaxConnectionsPerServer=16
        });
        services.AddSingleton<Coaequo.Modules.Infrastructure.Persistence.DurableWorkSignal>();
        services.AddScoped<Coaequo.Modules.Execution.Application.PlanService>();
        services.AddScoped<Coaequo.Modules.Execution.Application.PlanControlService>();
        services.AddScoped<Coaequo.Modules.Review.Application.ApprovalService>();
        services.AddScoped<Coaequo.Modules.Review.Application.BundleApprovalService>();
        services.AddScoped<Coaequo.Modules.Review.Application.BusinessPolicyService>();
        services.AddScoped<IEntityLinkReader,EntityLinkRepository>();
        services.AddSingleton<SimulatorTransport>();
        services.AddSingleton<ITargetOutcomeReader,SimulatorOutcomeReader>();
        services.AddSingleton<IBundleTargetReader,BundleTargetReader>();
        services.AddScoped<Coaequo.Modules.Execution.Application.BundlePlanService>();
        services.AddScoped<IBundleValidationReader>(s=>s.GetRequiredService<Coaequo.Modules.Execution.Application.BundlePlanService>());
        services.AddScoped<Coaequo.Modules.Review.Application.ConflictCaseService>();
        services.AddScoped<Coaequo.Modules.Review.Contracts.IConflictCaseReader>(s=>s.GetRequiredService<Coaequo.Modules.Review.Application.ConflictCaseService>());
        services.AddScoped<Coaequo.Modules.Review.Contracts.IConflictResolutionReader>(s=>s.GetRequiredService<Coaequo.Modules.Review.Application.ConflictCaseService>());
        if (allowWorkerWrites)
        {
            services.AddSingleton<ITargetWriteAdapter,SimulatorTargetAdapter>();
            services.AddSingleton<IDispatchCheckpoint,NoDispatchCheckpoint>();
            services.AddScoped<ExecutionDispatcher>();
            services.AddSingleton<Coaequo.Modules.Infrastructure.Persistence.IWorkScheduler,Coaequo.Modules.Infrastructure.Persistence.WorkScheduler>();
        }
        return services;
    }
}
