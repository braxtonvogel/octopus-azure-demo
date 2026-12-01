using System.ComponentModel.DataAnnotations;
using DemoApp.Worker.Sagas;
using Microsoft.EntityFrameworkCore;

namespace DemoApp.Worker.Data;

public class ProcessedNote
{
    // The DemoApp note id. Not generated here.
    public int NoteId { get; set; }
    [MaxLength(500)]
    public string Text { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    [MaxLength(100)]
    public string TenantSlug { get; set; } = "";
    public DateTime ProcessedUtc { get; set; }
    // Set by NoteCreatedSaga when it completes after processing. Stays null if the saga timed out.
    public DateTime? SagaCompletedUtc { get; set; }
}

public class WorkerDbContext(DbContextOptions<WorkerDbContext> options) : DbContext(options)
{
    public DbSet<ProcessedNote> ProcessedNotes => Set<ProcessedNote>();
    public DbSet<NoteCreatedSaga> NoteSagas => Set<NoteCreatedSaga>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessedNote>(b =>
        {
            b.HasKey(x => x.NoteId);
            b.Property(x => x.NoteId).ValueGeneratedNever();
        });
        modelBuilder.Entity<NoteCreatedSaga>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });
    }
}
