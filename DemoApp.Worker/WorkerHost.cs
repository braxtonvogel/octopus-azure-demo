using DemoApp.Worker.Data;
using JasperFx.Core;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.AzureServiceBus;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.Persistence;
using Wolverine.Persistence.Sagas;
using Wolverine.SqlServer;

namespace DemoApp.Worker;

public static class WorkerHost
{
    // overrides lets DemoApp.SystemTests run the worker in-process without a second Program type.
    public static IHost Build(string[] args, IDictionary<string, string?>? overrides = null)
    {
        var builder = Host.CreateApplicationBuilder(args);
        if (overrides is not null)
        {
            builder.Configuration.AddInMemoryCollection(overrides);
        }

        // Transport comes from configuration only:
        //   ConnectionStrings:ServiceBus set -> real Azure Service Bus.
        //   ServiceBus:UseEmulator = true    -> the local Service Bus emulator (system tests).
        //   neither                          -> fail at startup with a clear message (a worker with no transport is useless).
        var serviceBus = builder.Configuration.GetConnectionString("ServiceBus");
        var useEmulator = bool.TryParse(builder.Configuration["ServiceBus:UseEmulator"], out var e) && e;
        if (string.IsNullOrWhiteSpace(serviceBus) && !useEmulator)
        {
            throw new InvalidOperationException(
                "No Service Bus transport configured. Set ConnectionStrings:ServiceBus, or ServiceBus:UseEmulator=true for local/system tests.");
        }

        var workerDb = builder.Configuration.GetConnectionString("Worker")
            ?? throw new InvalidOperationException("ConnectionStrings:Worker is required (the worker's own database).");
        var queue = builder.Configuration["ServiceBus:QueueName"] is { Length: > 0 } q ? q : "note-created";

        builder.Services.AddDbContextWithWolverineIntegration<WorkerDbContext>(o =>
            o.UseSqlServer(workerDb, sql => sql.EnableRetryOnFailure()));

        builder.Services.AddWolverine(opts =>
        {
            opts.ServiceName = "demoapp-worker";
            opts.Discovery.IncludeAssembly(typeof(WorkerHost).Assembly);

            opts.PersistMessagesWithSqlServer(workerDb, "wolverine");
            // Lightweight: Eager opens its own transaction, which EnableRetryOnFailure does not allow.
            opts.UseEntityFrameworkCoreTransactions(TransactionMiddlewareMode.Lightweight);
            opts.Policies.AutoApplyTransactions();
            opts.Policies.UseDurableInboxOnAllListeners();

            if (!string.IsNullOrWhiteSpace(serviceBus))
            {
                opts.UseAzureServiceBus(serviceBus);
            }
            else
            {
                opts.UseAzureServiceBusEmulator();
            }
            opts.ListenToAzureServiceBusQueue(queue);

            // NoteProcessed can overtake the saga's start row; retry a few times instead of dropping it.
            opts.OnException<UnknownSagaException>().ScheduleRetry(1.Seconds(), 5.Seconds(), 15.Seconds());
            // Everything else: a few immediate retries, then the dead-letter queue. Wolverine logs each failure.
            opts.OnAnyException().RetryTimes(3).Then.MoveToErrorQueue();
        });

        // The worker owns its database. No migrations are committed yet: create it on startup, switchable off.
        builder.Services.AddHostedService<WorkerDbInitializer>();

        return builder.Build();
    }
}

// Creates the worker schema when Worker:EnsureCreated is true (the default). Replace with migrations later.
public sealed class WorkerDbInitializer(IServiceProvider services, IConfiguration config, ILogger<WorkerDbInitializer> log)
    : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (bool.TryParse(config["Worker:EnsureCreated"], out var ensure) && !ensure)
        {
            return;
        }
        try
        {
            using var scope = services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<WorkerDbContext>().Database.EnsureCreatedAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            log.LogCritical(ex, "Could not create the worker database schema.");
            throw;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
