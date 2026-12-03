using Microsoft.EntityFrameworkCore;
using Worker;
using Worker.Data;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddDbContext<WorkerDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Default"),
        sql => sql.EnableRetryOnFailure(
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(10),
            errorNumbersToAdd: null)));
builder.Services.AddScoped<MessageProcessor>();
builder.Services.AddHostedService<QueueWorker>();

await builder.Build().RunAsync();
