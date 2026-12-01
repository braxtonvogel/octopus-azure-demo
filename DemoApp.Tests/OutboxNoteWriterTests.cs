using System.Reflection;
using DemoApp.Data;
using DemoApp.Messaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Wolverine.EntityFrameworkCore;

namespace DemoApp.Tests;

// Runs the real OutboxNoteWriter against in-memory SQLite. No Docker, emulator or network:
// the Wolverine outbox is a DispatchProxy stand-in that behaves like the real one where it matters
// (SaveChangesAndFlushMessagesAsync saves, commits Database.CurrentTransaction, then "flushes").
public class OutboxNoteWriterTests
{
    [Fact]
    public async Task A_failed_save_publishes_nothing_and_saves_nothing()
    {
        await using var h = new Harness(failSave: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Writer.SaveAsync("hello"));

        Assert.Empty(h.Outbox.Pending);
        Assert.Empty(h.Outbox.Flushed);
        Assert.Equal(0, h.CountNotes());
    }

    [Fact]
    public async Task A_successful_save_does_not_throw_and_publishes_NoteCreated_once()
    {
        await using var h = new Harness(failSave: false);

        var note = await h.Writer.SaveAsync("hello");

        Assert.True(note.Id > 0);
        Assert.Equal(1, h.CountNotes());
        Assert.Empty(h.Outbox.Pending);
        var message = Assert.IsType<NoteCreated>(Assert.Single(h.Outbox.Flushed));
        Assert.Equal(note.Id, message.NoteId);
        Assert.Equal("hello", message.Text);
        Assert.Equal("slug-a", message.TenantSlug);
        Assert.Equal(1, h.Outbox.CommitCount); // FakeOutbox commits once, the way Wolverine does. The writer itself has no second CommitAsync.
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly SqliteConnection connection = new("DataSource=:memory:");
        private readonly AppDbContext db;

        public FakeOutbox Outbox { get; }
        public OutboxNoteWriter Writer { get; }

        public Harness(bool failSave)
        {
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(new FailingSaveInterceptor(failSave))
                .Options;
            db = new AppDbContext(options);
            db.Database.EnsureCreated();

            Outbox = new FakeOutbox(db);
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["TenantSlug"] = "slug-a" })
                .Build();
            Writer = new OutboxNoteWriter(Outbox.Proxy, config);
        }

        public int CountNotes()
        {
            using var check = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            return check.Notes.Count();
        }

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class FailingSaveInterceptor(bool fail) : SaveChangesInterceptor
    {
        // Fail after the INSERT has run inside the transaction, so the test also covers rollback of a saved row.
        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (fail)
            {
                throw new InvalidOperationException("simulated SaveChanges failure after insert");
            }
            return await base.SavedChangesAsync(eventData, result, cancellationToken);
        }
    }

    // Records what the writer does with IDbContextOutbox<AppDbContext>. Members other than the three
    // the writer uses return default values.
    private sealed class FakeOutbox
    {
        private readonly AppDbContext db;

        public List<object> Pending { get; } = [];
        public List<object> Flushed { get; } = [];
        public int CommitCount { get; private set; }
        public IDbContextOutbox<AppDbContext> Proxy { get; }

        public FakeOutbox(AppDbContext db)
        {
            this.db = db;
            Proxy = DispatchProxy.Create<IDbContextOutbox<AppDbContext>, OutboxProxy>();
            ((OutboxProxy)(object)Proxy).Target = this;
        }

        public object? Handle(MethodInfo method, object?[]? args)
        {
            switch (method.Name)
            {
                case "get_DbContext":
                    return db;
                case "PublishAsync":
                    Pending.Add(args![0]!);
                    return Completed(method.ReturnType);
                case "SaveChangesAndFlushMessagesAsync":
                    return Completed(method.ReturnType, FlushAsync(args is { Length: > 0 } && args[0] is CancellationToken ct ? ct : default));
                default:
                    return method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
            }
        }

        private async Task FlushAsync(CancellationToken ct)
        {
            var tx = db.Database.CurrentTransaction;
            await db.SaveChangesAsync(ct);
            if (tx is not null)
            {
                await tx.CommitAsync(ct); // like Wolverine: commit the current transaction, then flush
                CommitCount++;
            }
            Flushed.AddRange(Pending);
            Pending.Clear();
        }

        private static object? Completed(Type returnType, Task? work = null)
        {
            work ??= Task.CompletedTask;
            if (returnType == typeof(Task))
            {
                return work;
            }
            if (returnType == typeof(ValueTask))
            {
                return new ValueTask(work);
            }
            return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
        }
    }

    public class OutboxProxy : DispatchProxy
    {
        internal object? Target { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => ((FakeOutbox)Target!).Handle(targetMethod!, args);
    }
}
