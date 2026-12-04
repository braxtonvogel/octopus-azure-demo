using System.Text.RegularExpressions;
using DemoApp.Data;
using DemoApp.Worker;
using DemoApp.Worker.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DemoApp.SystemTests;

// DOCKER-ONLY. Runs DemoApp (in-process, real HTTP pipeline) and DemoApp.Worker (in-process host) against the
// compose stack: SQL Server on localhost:1433 and the Service Bus emulator on localhost:5672. No real Azure.
// Each run uses fresh database names, so runs do not see each other's rows.
public sealed partial class SystemStack : IAsyncLifetime
{
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private WebApplicationFactory<Program>? demoApp;
    private IHost? worker;

    public HttpClient Client { get; private set; } = null!;
    public string WorkerConnection => SqlConnection("sys_worker_" + suffix);
    private string DemoAppConnection => SqlConnection("sys_demoapp_" + suffix);

    // xunit builds the fixture even when the tests are skipped, so do nothing unless Docker tests are enabled.
    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable(DockerFactAttribute.EnableVariable) != "1"
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DockerFactAttribute.PasswordVariable)))
        {
            return;
        }

        // Environment variables reach Program.cs's top-level configuration reads reliably.
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", DemoAppConnection);
        Environment.SetEnvironmentVariable("ServiceBus__UseEmulator", "true");
        Environment.SetEnvironmentVariable("TenantSlug", "system-tests");
        Environment.SetEnvironmentVariable("Database__MigrateOnStartup", "true");

        // The worker only uses ConnectionStrings:Worker (its own database). Overrides are in-memory.
        worker = WorkerHost.Build([], new Dictionary<string, string?>
        {
            ["ConnectionStrings:Worker"] = WorkerConnection,
            ["ServiceBus:UseEmulator"] = "true",
            ["Worker:EnsureCreated"] = "true",
        });
        await worker.StartAsync();

        demoApp = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseEnvironment("Production"));
        Client = demoApp.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false,
            BaseAddress = new Uri("https://localhost"),
        });
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        demoApp?.Dispose();
        if (worker is not null)
        {
            await worker.StopAsync();
            worker.Dispose();
        }
    }

    public async Task<HttpResponseMessage> PostNoteAsync(string text)
    {
        var page = await Client.GetAsync("/");
        page.EnsureSuccessStatusCode();
        var html = await page.Content.ReadAsStringAsync();
        var token = TokenRegex().Match(html);
        Assert.True(token.Success, "The page has no antiforgery token field.");
        var cookie = page.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];

        var request = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["NewText"] = text,
                ["__RequestVerificationToken"] = token.Groups[1].Value,
            }),
        };
        request.Headers.Add("Cookie", cookie);
        return await Client.SendAsync(request);
    }

    public int FindNoteId(string text)
    {
        using var scope = demoApp!.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Notes.Single(n => n.Text == text).Id;
    }

    public WorkerDbContext OpenWorkerDb() =>
        new(new DbContextOptionsBuilder<WorkerDbContext>().UseSqlServer(WorkerConnection).Options);

    private static string SqlConnection(string database) => new SqlConnectionStringBuilder
    {
        DataSource = "localhost,1433",
        UserID = "sa",
        Password = Environment.GetEnvironmentVariable(DockerFactAttribute.PasswordVariable),
        InitialCatalog = database,
        TrustServerCertificate = true,
    }.ConnectionString;

    [GeneratedRegex("<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();
}
