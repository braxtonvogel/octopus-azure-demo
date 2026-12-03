using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Worker.Data;

// One row per Service Bus message the worker has handled. MessageId is unique, so a redelivery
// (Service Bus is at-least-once) is recognised and stored only once.
public class ProcessedMessage
{
    public int Id { get; set; }
    [MaxLength(128)]
    public string MessageId { get; set; } = "";
    [MaxLength(MessageProcessor.MaxBodyLength)]
    public string Body { get; set; } = "";
    public DateTime EnqueuedUtc { get; set; }
    public DateTime ProcessedUtc { get; set; } = DateTime.UtcNow;
}

public class WorkerDbContext(DbContextOptions<WorkerDbContext> options) : DbContext(options)
{
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessedMessage>().HasIndex(m => m.MessageId).IsUnique();
    }
}

// Only used by `dotnet ef migrations add`; the running worker gets its context from Program.cs.
public class WorkerDbContextFactory : IDesignTimeDbContextFactory<WorkerDbContext>
{
    public WorkerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<WorkerDbContext>()
            .UseSqlServer("Server=(local);Database=design-time-only;Integrated Security=true")
            .Options);
}
