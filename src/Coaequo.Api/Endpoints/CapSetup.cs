using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using DotNetCore.CAP.Persistence;
using Coaequo.Modules.Infrastructure.Persistence;

namespace Coaequo.Api.Endpoints;

internal static class CapSetup
{
    internal static void AddCapWakeup(this WebApplicationBuilder builder)
    {
        var cs=builder.Configuration.GetConnectionString("Cap");
        var settings=builder.Configuration.GetSection("Coaequo:Cap");
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(settings["HostName"])) return;
        builder.Services.AddCap(cap =>
        {
            cap.UsePostgreSql(o=>{ o.ConnectionString=cs;o.Schema="cap"; });
            cap.UseRabbitMQ(o=>
            {
                o.HostName=settings["HostName"]!;
                o.Port=settings.GetValue("Port",5672);
                o.UserName=settings["UserName"]!;
                o.Password=settings["Password"]!;
            });
            cap.UseStorageLock=true;
            cap.FailedRetryCount=20;
        });
        builder.Services.AddSingleton<IStorageInitializer,MigrationsOwnedCapStorage>();
    }

    internal static async Task<string> BrokerSignalStatusAsync(IConfiguration config,CancellationToken ct)
    {
        var section=config.GetSection("Coaequo:Cap");
        if (section["HostName"] is not { } host) return "polling";
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(750));
        using var probe=new TcpClient();
        try
        {
            await probe.ConnectAsync(host,section.GetValue("Port",5672),timeout.Token);
            return "reachable";
        }
        catch(Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return "degraded";
        }
    }
}
