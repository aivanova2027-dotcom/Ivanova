namespace TaskTracker.Api.Domain;

public enum UserRole
{
    Admin,
    ProjectManager,
    Member
}

public enum TaskStatus
{
    Todo,
    InProgress,
    Done
}

public enum TaskPriority
{
    Low,
    Medium,
    High,
    Urgent
}
