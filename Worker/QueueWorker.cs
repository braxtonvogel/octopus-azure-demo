using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Worker.Data;

namespace Worker;

// Receives from one Service Bus queue and hands each message to MessageProcessor.
// The connection string comes from the Container App secret 'sb-conn' (env var ServiceBus__ConnectionString);
// it is never logged.
public class QueueWorker(
    IConfiguration config,
    IServiceScopeFactory scopes,
    ILogger<QueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connection = config["ServiceBus:ConnectionString"];
        var queue = config["ServiceBus:QueueName"] ?? "notes-events";
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new InvalidOperationException("ServiceBus:ConnectionString is not set (env var ServiceBus__ConnectionString).");
        }

        await MigrateWithRetryAsync(stoppingToken);

        await using var client = new ServiceBusClient(connection);
        await using var processor = client.CreateProcessor(queue, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            MaxConcurrentCalls = 4,
        });
        processor.ProcessMessageAsync += HandleAsync;
        processor.ProcessErrorAsync += args =>
        {
            logger.LogError(args.Exception, "Service Bus error in {Source} ({Entity}).", args.ErrorSource, args.EntityPath);
            return Task.CompletedTask;
        };

        await processor.StartProcessingAsync(stoppingToken);
        logger.LogInformation("Listening on queue {Queue}.", queue);
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        await processor.StopProcessingAsync();
    }

    private async Task HandleAsync(ProcessMessageEventArgs args)
    {
        await using var scope = scopes.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<MessageProcessor>();
        var message = args.Message;
        var result = await processor.ProcessAsync(message.MessageId, message.Body.ToString(), message.EnqueuedTime, args.CancellationToken);
        if (result == ProcessResult.Rejected)
        {
            await args.DeadLetterMessageAsync(message, "InvalidMessage", "Missing id, or empty or oversize body.", args.CancellationToken);
        }
        else
        {
            await args.CompleteMessageAsync(message, args.CancellationToken);
        }
        // An exception here is left to the SDK: the message is abandoned, redelivered, and dead-lettered after MaxDeliveryCount.
    }

    // A paused serverless database can take a minute to resume (see CLAUDE.md "Known traps"), so retry instead of crashing.
    private async Task MigrateWithRetryAsync(CancellationToken ct)
    {
        if (bool.TryParse(config["Database:MigrateOnStartup"], out var migrate) && !migrate)
        {
            return;
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WorkerDbContext>().Database.MigrateAsync(ct);
                return;
            }
            catch (Exception ex) when (attempt < 6 && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Database migration attempt {Attempt} failed ({Type}); retrying in 20 s.", attempt, ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
            }
        }
    }
}
