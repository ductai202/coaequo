using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Coaequo.UnitTests.Execution;

public sealed class SimulatorTelemetryTests
{
    [Fact]
    public async Task Outbound_target_log_keeps_safe_correlation_without_identity_body_or_authorization()
    {
        var tenant=Guid.NewGuid();
        var physical=Guid.NewGuid();
        const string identity="IDENTITY-SENTINEL-75777";
        const string token="SENTINEL-AUTHORIZATION-MUST-NOT-LOG";
        const string bodyNeedle="SENTINEL-LEARNER-BODY-MUST-NOT-LOG";
        const string key="SENTINEL-EFFECT-KEY-MUST-NOT-LOG";
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new {legalName=bodyNeedle});
        var digest=ExecutionSafety.Digest(bytes);
        var prefix=$"Coaequo:Targets:Tenants:{tenant:D}:primary:";
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["Coaequo:Targets:BaseAddress"]="http://localhost/",
            [prefix+"Route"]="test",
            [prefix+"AccessToken"]=token,
            [prefix+"CanonicalNamespaceId"]=physical.ToString("D")
        }).Build();
        var provider=new CapturingProvider();
        var handler=new RecordingTransport(physical,identity,key,digest);
        var services=new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging(logging=>logging.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
        services.AddExecution(allowWorkerWrites:true);
        services.AddHttpClient("coaequo-local-simulator").ConfigurePrimaryHttpMessageHandler(()=>handler);
        await using var resolved=services.BuildServiceProvider();
        var writer=resolved.GetRequiredService<ITargetWriteAdapter>();
        var receipt=await writer.SendAsync(new DispatchCommand(tenant,"primary",physical,identity,bytes,digest,null,"create",key),
            TestContext.Current.CancellationToken);
        Assert.Equal("Applied",receipt.State);
        string logs=string.Join('\n',provider.Messages);
        foreach(var protectedText in new[]{identity,token,bodyNeedle,key,digest})
        {
            Assert.False(logs.Contains(protectedText,StringComparison.Ordinal),"Sensitive fixture marker appeared in target logs.");
        }
        Assert.False(string.IsNullOrWhiteSpace(handler.Correlation),"Expected an opaque outbound correlation ID.");
        Assert.Contains(handler.Correlation,logs,StringComparison.Ordinal);
    }

    private sealed class RecordingTransport(Guid ns,string identity,string effectKey,string digest) : HttpMessageHandler
    {
        internal string Correlation { get; private set; }="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Correlation=request.Headers.TryGetValues("X-Coaequo-Correlation",out var values)?values.Single():"";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content=JsonContent.Create(new
                {
                    canonicalNamespaceId=ns,identity,targetId="1",targetVersion=1,payloadDigest=digest,
                    expectedVersion=(long?)null,operation="create",effectKey
                })
            });
        }
    }

    private sealed class CapturingProvider : ILoggerProvider
    {
        internal ConcurrentQueue<string> Messages { get; }=new();
        public ILogger CreateLogger(string categoryName)=>new Capture(Messages);
        public void Dispose() { }

        private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
            public bool IsEnabled(LogLevel logLevel)=>true;
            public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,
                Func<TState,Exception?,string> formatter)=>messages.Enqueue(formatter(state,exception));
        }
    }
}
