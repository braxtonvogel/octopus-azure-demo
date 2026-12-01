using DemoApp.Data;
using Wolverine;
using Wolverine.AzureServiceBus;
using Wolverine.EntityFrameworkCore;
using Wolverine.Persistence;
using Wolverine.SqlServer;

namespace DemoApp.Messaging;

public static class NoteMessaging
{
    // Transport comes from configuration only:
    //   ConnectionStrings:ServiceBus set  -> real Azure Service Bus.
    //   ServiceBus:UseEmulator = true     -> the local Service Bus emulator (system tests).
    //   neither                           -> messaging off; notes are saved and nothing is published.
    // Queues are never auto-provisioned: the queue must already exist (infra, or the emulator's Config.json).
    public static void AddNoteMessaging(this WebApplicationBuilder builder)
    {
        var serviceBus = builder.Configuration.GetConnectionString("ServiceBus");
        var useEmulator = bool.TryParse(builder.Configuration["ServiceBus:UseEmulator"], out var e) && e;

        if (string.IsNullOrWhiteSpace(serviceBus) && !useEmulator)
        {
            builder.Services.AddScoped<INoteWriter, PlainNoteWriter>();
            return;
        }

        var queue = builder.Configuration["ServiceBus:QueueName"] is { Length: > 0 } q ? q : "note-created";
        var sqlConnection = builder.Configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default is required when messaging is on (outbox storage).");

        builder.Services.AddWolverine(opts =>
        {
            opts.ServiceName = "demoapp";
            opts.Discovery.DisableConventionalDiscovery(); // DemoApp only sends; it has no handlers

            opts.PersistMessagesWithSqlServer(sqlConnection, "wolverine");
            // Lightweight: the default Eager opens its own transaction, which EnableRetryOnFailure does not allow.
            opts.UseEntityFrameworkCoreTransactions(TransactionMiddlewareMode.Lightweight);
            opts.Policies.UseDurableOutboxOnAllSendingEndpoints();

            if (!string.IsNullOrWhiteSpace(serviceBus))
            {
                opts.UseAzureServiceBus(serviceBus);
            }
            else
            {
                opts.UseAzureServiceBusEmulator();
            }

            opts.PublishMessage<NoteCreated>().ToAzureServiceBusQueue(queue);
        });
        builder.Services.AddScoped<INoteWriter, OutboxNoteWriter>();
    }
}
