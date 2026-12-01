using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using DemoApp.Data;
using DemoApp.Messaging;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Octopus.OpenFeature.Provider;
using OpenFeature;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();

// Octopus feature flags (via OpenFeature). The deploy script (octopus/deploy-step.ps1) sets the env var
// Octopus__FeatureFlags__ClientIdentifier from Octopus's built-in client identifier variable (that variable's
// name is not yet confirmed in a real deployment). The identifier tells Octopus this app's project, environment
// and tenant. With no identifier (local dev) no provider is registered, so every flag evaluates to its default (off).
var flagClientId = builder.Configuration["Octopus:FeatureFlags:ClientIdentifier"];
if (!string.IsNullOrWhiteSpace(flagClientId))
{
    // Flags are optional: if the provider can't start (or takes over 5 s, which could trip the Container App
    // startup probe), carry on and let every flag fall back to its default instead of crash-looping the app.
    try
    {
        await Api.Instance.SetProviderAsync(
            new OctopusFeatureProvider(new OctopusFeatureConfiguration(flagClientId, new ProductMetadata("notes-app"))))
            .WaitAsync(TimeSpan.FromSeconds(5));
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Warning: Octopus feature flag provider didn't start ({ex.GetType().Name}); flags will use defaults.");
    }
}
// Register under the interface: the pages ask for IFeatureClient (an untyped AddSingleton registers the concrete type).
builder.Services.AddSingleton<IFeatureClient>(_ => Api.Instance.GetClient());

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Default"),
        sql => sql.EnableRetryOnFailure(
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(10),
            errorNumbersToAdd: null)));

// Wolverine + Azure Service Bus outbox when configured (see NoteMessaging); otherwise a plain save.
builder.AddNoteMessaging();

// Forwarded headers: only X-Forwarded-For and X-Forwarded-Proto, no host.
// Safe only because the container is reachable solely through the Azure Container Apps (Envoy) ingress,
// which appends the real peer IP as the rightmost X-Forwarded-For entry. With ForwardLimit=1 only that
// entry is used, so client-supplied values to its left are ignored. If Front Door/WAF is added later,
// every user becomes the FD IP: switch to ForwardLimit=2 with FD ranges pinned, or X-Azure-ClientIP.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

// Rate limits. Values are read when the options are first built, so test config can override them.
builder.Services.AddRateLimiter(_ => { });
builder.Services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((o, cfg) =>
{
    var writePermits = RateLimitSupport.ReadInt(cfg, "RateLimiting:Write:PermitLimit", 10, 1, 1000);
    var windowSeconds = RateLimitSupport.ReadInt(cfg, "RateLimiting:Write:WindowSeconds", 60, 1, 3600);
    var globalPermits = RateLimitSupport.ReadInt(cfg, "RateLimiting:Global:PermitLimit", 50, 1, 1000);
    var globalQueue = RateLimitSupport.ReadInt(cfg, "RateLimiting:Global:QueueLimit", 10, 0, 1000);

    // Any method except GET, HEAD and OPTIONS is limited per client IP. Method only, never the path.
    var writeLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        var method = ctx.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return RateLimitPartition.GetNoLimiter("safe");
        }
        return RateLimitPartition.GetFixedWindowLimiter("write:" + RateLimitSupport.ClientKey(ctx), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = writePermits,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    });

    // One global partition: caps requests in flight.
    var concurrencyLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
        RateLimitPartition.GetConcurrencyLimiter("global", _ =>
            new ConcurrencyLimiterOptions
            {
                PermitLimit = globalPermits,
                QueueLimit = globalQueue,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            }));

    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(writeLimiter, concurrencyLimiter);
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (context, token) =>
    {
        // Concurrency rejections carry no retry metadata, so fall back to the write window.
        var seconds = windowSeconds;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }
        var response = context.HttpContext.Response;
        response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        response.ContentType = "text/plain";
        RateLimitSupport.LogRejection(context.HttpContext);
        await response.WriteAsync("Too many requests. Try again later.", token);
    };
});

var app = builder.Build();

// Tests turn this off. The default is on.
if (!bool.TryParse(app.Configuration["Database:MigrateOnStartup"], out var migrateOnStartup) || migrateOnStartup)
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
}

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseRateLimiter();

app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();

// Needed by WebApplicationFactory in DemoApp.Tests.
public partial class Program;

internal static class RateLimitSupport
{
    private static long lastWarningTick = long.MinValue / 2;

    // Reads an int setting. Missing or bad values use the default. The result is clamped.
    public static int ReadInt(IConfiguration cfg, string key, int fallback, int min, int max)
    {
        var value = int.TryParse(cfg[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
        return Math.Clamp(value, min, max);
    }

    // One bucket per client: IPv4 as is, IPv6 by its /64, no address in "unknown".
    public static string ClientKey(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null)
        {
            return "unknown";
        }
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = ip.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            return new IPAddress(bytes) + "/64";
        }
        return ip.ToString();
    }

    // Every rejection at Debug. At most one Warning a minute for the whole app.
    public static void LogRejection(HttpContext ctx)
    {
        var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RateLimiting");
        logger.LogDebug("Request rejected by the rate limiter.");

        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref lastWarningTick);
        if (now - last >= 60_000 && Interlocked.CompareExchange(ref lastWarningTick, now, last) == last)
        {
            logger.LogWarning("The rate limiter is rejecting requests. This warning is logged at most once a minute.");
        }
    }
}
