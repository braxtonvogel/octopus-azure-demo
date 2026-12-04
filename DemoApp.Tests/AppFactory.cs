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

namespace DemoApp.Tests;

// The app in Production mode, with an in-memory SQLite database and low rate limits.
// One factory per test, so every test starts with empty limiter buckets.
public sealed class AppFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly Dictionary<string, string?> settings = new()
    {
        ["Database:MigrateOnStartup"] = "false",
        ["RateLimiting:Write:PermitLimit"] = "3",
        ["RateLimiting:Write:WindowSeconds"] = "60",
    };

    // Sets one config value. Call it before the first request: the host starts on first use.
    public AppFactory With(string key, string? value)
    {
        settings[key] = value;
        return this;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            connection.Open();
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        return host;
    }

    // https base address so UseHttpsRedirection lets requests through. No redirects, no cookie jar.
    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = false,
        BaseAddress = new Uri("https://localhost"),
    });

    public int CountNotes()
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Notes.Count();
    }

    // The stored note texts, oldest first.
    public List<string> StoredTexts()
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Notes
            .OrderBy(n => n.Id).Select(n => n.Text).ToList();
    }

    // Notes "n001".."nNNN". A higher number is newer. With sameTimestamp every note has the same CreatedUtc,
    // so the order depends on the Id tie-break alone.
    public void SeedNotes(int count, bool sameTimestamp = false)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 1; i <= count; i++)
        {
            db.Notes.Add(new Note { Text = $"n{i:000}", CreatedUtc = sameTimestamp ? start : start.AddMinutes(i) });
        }
        db.SaveChanges();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            connection.Dispose();
        }
    }
}
