using TaskTracker.Api.Domain;

namespace TaskTracker.Api.Api;

public sealed record UserRequest(string? DisplayName, string? Email, UserRole Role, string? Password = null);
public sealed record UserResponse(Guid Id, string DisplayName, string Email, UserRole Role, DateTime CreatedAtUtc);

public sealed record ProjectRequest(string? Name, string? Description, Guid OwnerUserId);
public sealed record ProjectResponse(Guid Id, string Name, string? Description, Guid OwnerUserId, string OwnerName, DateTime CreatedAtUtc, int MemberCount, int TaskCount);
public sealed record ProjectMemberRequest(Guid UserId);
public sealed record ProjectMemberResponse(Guid ProjectId, Guid UserId, string DisplayName, DateTime AddedAtUtc);

public sealed record TaskRequest(
    Guid ProjectId,
    string? Title,
    string? Description,
    TaskTracker.Api.Domain.TaskStatus Status,
    TaskPriority Priority,
    Guid? AssigneeUserId,
    Guid CreatedByUserId,
    DateTime? DueAtUtc);
public sealed record TaskStatusRequest(TaskTracker.Api.Domain.TaskStatus Status);
public sealed record TaskResponse(
    Guid Id,
    Guid ProjectId,
    string Title,
    string? Description,
    TaskTracker.Api.Domain.TaskStatus Status,
    TaskPriority Priority,
    Guid? AssigneeUserId,
    string? AssigneeName,
    Guid CreatedByUserId,
    string CreatedByName,
    DateTime? DueAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record CommentRequest(Guid TaskItemId, Guid AuthorUserId, string? Body);

public sealed record DashboardResponse(int UserCount, int ProjectCount, int TaskCount, int ActiveTaskCount, int DoneTaskCount);
public sealed record IntegrationWebhookTestRequest(string? Url);
public sealed record CommentResponse(Guid Id, Guid TaskItemId, Guid AuthorUserId, string AuthorName, string Body, DateTime CreatedAtUtc);

public sealed record AttachmentRequest(
    Guid TaskItemId,
    Guid UploadedByUserId,
    string? FileName,
    string? StorageKey,
    string? ContentType,
    long SizeBytes);
public sealed record AttachmentResponse(
    Guid Id,
    Guid TaskItemId,
    Guid UploadedByUserId,
    string UploadedByName,
    string FileName,
    string StorageKey,
    string ContentType,
    long SizeBytes,
    DateTime UploadedAtUtc);
