// Runs the real DemoApp on a real port so a browser can drive it. Only the database is swapped:
// SQLite in memory instead of Azure SQL. Everything else (pages, rate limiter, headers) is the app's own.
// Usage: dotnet run --project verification/runtime/RuntimeHost -- 5088
using DemoApp.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

static class RuntimeHostMain
{
    static async Task Main(string[] args)
    {
        var port = args.Length > 0 ? int.Parse(args[0]) : 5088;
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        await using var factory = new HostFactory(connection)
            .WithWebHostBuilder(b => b.UseSetting("Notes:PageSize", "5").UseUrls($"http://127.0.0.1:{port}"));
        factory.UseKestrel();
        factory.StartServer();
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        }
        Console.WriteLine($"READY http://localhost:{port}");
        await Task.Delay(Timeout.Infinite);

    }
}

sealed class HostFactory(SqliteConnection connection) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseStaticWebAssets(); // the CSS bundle is served from the app's build output, as it is in the image
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:MigrateOnStartup"] = "false",
            ["RateLimiting:Write:PermitLimit"] = "100",
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));
        });
    }
}
