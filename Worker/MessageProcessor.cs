using Microsoft.EntityFrameworkCore;
using Worker.Data;

namespace Worker;

public enum ProcessResult
{
    Stored,
    Duplicate,
    Rejected,
}

// Turns one Service Bus message into one row. No Service Bus types here, so it can be tested without Azure.
public class MessageProcessor(WorkerDbContext db, ILogger<MessageProcessor> logger)
{
    public const int MaxBodyLength = 1000;
    private const int MaxMessageIdLength = 128;

    public async Task<ProcessResult> ProcessAsync(string? messageId, string? body, DateTimeOffset enqueued, CancellationToken ct)
    {
        // Input is untrusted: a bad message is rejected (the caller dead-letters it), never retried forever.
        if (string.IsNullOrWhiteSpace(messageId) || messageId.Length > MaxMessageIdLength
            || string.IsNullOrWhiteSpace(body) || body.Length > MaxBodyLength)
        {
            logger.LogWarning("Rejected a message with a missing id, or an empty or oversize body.");
            return ProcessResult.Rejected;
        }

        if (await db.ProcessedMessages.AnyAsync(m => m.MessageId == messageId, ct))
        {
            return ProcessResult.Duplicate;
        }

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = messageId,
            Body = body,
            EnqueuedUtc = enqueued.UtcDateTime,
            ProcessedUtc = DateTime.UtcNow,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two deliveries of the same message raced past the check above; the unique index caught the second.
            db.ChangeTracker.Clear();
            if (await db.ProcessedMessages.AnyAsync(m => m.MessageId == messageId, ct))
            {
                return ProcessResult.Duplicate;
            }
            throw;
        }
        logger.LogInformation("Stored message {MessageId}.", messageId);
        return ProcessResult.Stored;
    }
}
