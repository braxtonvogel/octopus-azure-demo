using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Worker;
using Worker.Data;

namespace Worker.Tests;

// MessageProcessor against in-memory SQLite. No Azure involved: the real Service Bus path is covered
// by the smoke test in octopus/worker-smoke-test.ps1, which runs after every deployment.
public sealed class MessageProcessorTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly DbContextOptions<WorkerDbContext> options;
    private static readonly DateTimeOffset Enqueued = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    public MessageProcessorTests()
    {
        connection.Open();
        options = new DbContextOptionsBuilder<WorkerDbContext>().UseSqlite(connection).Options;
        using var db = new WorkerDbContext(options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => connection.Dispose();

    private MessageProcessor NewProcessor(WorkerDbContext db) => new(db, NullLogger<MessageProcessor>.Instance);

    [Fact]
    public async Task Stores_a_valid_message()
    {
        await using var db = new WorkerDbContext(options);
        var result = await NewProcessor(db).ProcessAsync("m-1", "hello", Enqueued, CancellationToken.None);

        Assert.Equal(ProcessResult.Stored, result);
        await using var check = new WorkerDbContext(options);
        var row = await check.ProcessedMessages.SingleAsync();
        Assert.Equal("m-1", row.MessageId);
        Assert.Equal("hello", row.Body);
        Assert.Equal(Enqueued.UtcDateTime, row.EnqueuedUtc);
    }

    [Fact]
    public async Task A_redelivered_message_is_stored_once()
    {
        await using var db = new WorkerDbContext(options);
        var processor = NewProcessor(db);
        await processor.ProcessAsync("m-1", "hello", Enqueued, CancellationToken.None);
        var second = await processor.ProcessAsync("m-1", "hello", Enqueued, CancellationToken.None);

        Assert.Equal(ProcessResult.Duplicate, second);
        await using var check = new WorkerDbContext(options);
        Assert.Equal(1, await check.ProcessedMessages.CountAsync());
    }

    [Fact]
    public async Task A_duplicate_that_races_past_the_check_is_caught_by_the_unique_index()
    {
        // The interceptor inserts the same MessageId just before the processor saves, as a concurrent delivery would
        // have after both passed the AnyAsync check. The unique index then rejects the processor's insert.
        var racing = new DbContextOptionsBuilder<WorkerDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(new InsertCompetingRowInterceptor(options, "m-1"))
            .Options;
        await using var db = new WorkerDbContext(racing);

        var result = await NewProcessor(db).ProcessAsync("m-1", "a", Enqueued, CancellationToken.None);

        Assert.Equal(ProcessResult.Duplicate, result);
        await using var check = new WorkerDbContext(options);
        Assert.Equal(1, await check.ProcessedMessages.CountAsync());
    }

    private sealed class InsertCompetingRowInterceptor(DbContextOptions<WorkerDbContext> options, string messageId) : SaveChangesInterceptor
    {
        private bool done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!done)
            {
                done = true;
                await using var other = new WorkerDbContext(options);
                other.ProcessedMessages.Add(new ProcessedMessage { MessageId = messageId, Body = "a", EnqueuedUtc = Enqueued.UtcDateTime });
                await other.SaveChangesAsync(ct);
            }
            return result;
        }
    }

    [Theory]
    [InlineData(null, "body")]
    [InlineData("", "body")]
    [InlineData("   ", "body")]
    [InlineData("m-1", null)]
    [InlineData("m-1", "")]
    [InlineData("m-1", "   ")]
    public async Task Rejects_missing_id_or_body(string? id, string? body)
    {
        await using var db = new WorkerDbContext(options);
        var result = await NewProcessor(db).ProcessAsync(id, body, Enqueued, CancellationToken.None);

        Assert.Equal(ProcessResult.Rejected, result);
        Assert.Equal(0, await new WorkerDbContext(options).ProcessedMessages.CountAsync());
    }

    [Fact]
    public async Task Rejects_an_oversize_body_but_accepts_one_at_the_limit()
    {
        await using var db = new WorkerDbContext(options);
        var processor = NewProcessor(db);

        var tooLong = await processor.ProcessAsync("m-1", new string('x', MessageProcessor.MaxBodyLength + 1), Enqueued, CancellationToken.None);
        var atLimit = await processor.ProcessAsync("m-2", new string('x', MessageProcessor.MaxBodyLength), Enqueued, CancellationToken.None);

        Assert.Equal(ProcessResult.Rejected, tooLong);
        Assert.Equal(ProcessResult.Stored, atLimit);
    }

    [Fact]
    public async Task Rejects_an_oversize_message_id()
    {
        await using var db = new WorkerDbContext(options);
        var result = await NewProcessor(db).ProcessAsync(new string('i', 129), "body", Enqueued, CancellationToken.None);

        Assert.Equal(ProcessResult.Rejected, result);
    }
}
