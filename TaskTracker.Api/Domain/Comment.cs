namespace TaskTracker.Api.Domain;

public sealed class Comment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskItemId { get; set; }
    public Guid AuthorUserId { get; set; }
    public required string Body { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public TaskItem Task { get; set; } = null!;
    public User Author { get; set; } = null!;
}
