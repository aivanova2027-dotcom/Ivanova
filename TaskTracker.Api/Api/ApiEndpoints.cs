using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TaskTracker.Api.Auth;
using TaskTracker.Api.Data;
using TaskTracker.Api.Domain;
using TaskTracker.Api.Integrations;
using TaskTracker.Api.Storage;
using DomainAttachment = TaskTracker.Api.Domain.Attachment;
using WorkTaskStatus = TaskTracker.Api.Domain.TaskStatus;

namespace TaskTracker.Api.Api;

public static class ApiEndpoints
{
    public static void MapTaskTrackerApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api").RequireAuthorization();
        api.MapAuthenticationEndpoints();
        var users = api.MapGroup("/users").WithTags("Users");
        users.MapGet("", GetUsers).Produces<List<UserResponse>>();
        users.MapGet("/{id:guid}", GetUser).Produces<UserResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPost("", CreateUser).RequireAuthorization("AdminOnly").Produces<UserResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        users.MapPut("/{id:guid}", UpdateUser).RequireAuthorization("AdminOnly").Produces<UserResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        users.MapDelete("/{id:guid}", DeleteUser).RequireAuthorization("AdminOnly").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        var projects = api.MapGroup("/projects").WithTags("Projects");
        projects.MapGet("", GetProjects).Produces<List<ProjectResponse>>();
        projects.MapGet("/{id:guid}", GetProject).Produces<ProjectResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        projects.MapPost("", CreateProject).RequireAuthorization("ProjectManagers").Produces<ProjectResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        projects.MapPut("/{id:guid}", UpdateProject).RequireAuthorization("ProjectManagers").Produces<ProjectResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        projects.MapDelete("/{id:guid}", DeleteProject).RequireAuthorization("ProjectManagers").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        projects.MapGet("/{projectId:guid}/members", GetProjectMembers).Produces<List<ProjectMemberResponse>>().ProducesProblem(StatusCodes.Status404NotFound);
        projects.MapPost("/{projectId:guid}/members", AddProjectMember).RequireAuthorization("ProjectManagers").Produces<ProjectMemberResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        projects.MapDelete("/{projectId:guid}/members/{userId:guid}", RemoveProjectMember).RequireAuthorization("ProjectManagers").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        var tasks = api.MapGroup("/tasks").WithTags("Tasks");
        tasks.MapGet("", GetTasks).Produces<List<TaskResponse>>().ProducesValidationProblem();
        tasks.MapGet("/{id:guid}", GetTask).Produces<TaskResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        tasks.MapPost("", CreateTask).Produces<TaskResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        tasks.MapPut("/{id:guid}", UpdateTask).Produces<TaskResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        tasks.MapPatch("/{id:guid}/status", UpdateTaskStatus).Produces<TaskResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        tasks.MapDelete("/{id:guid}", DeleteTask).RequireAuthorization("AdminOnly").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        tasks.MapPost("/{taskItemId:guid}/attachments", UploadAttachment).DisableAntiforgery()
            .WithSummary("Upload an image attachment (PNG or JPEG).")
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<AttachmentResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var comments = api.MapGroup("/comments").WithTags("Comments");
        comments.MapGet("", GetComments).Produces<List<CommentResponse>>();
        comments.MapGet("/{id:guid}", GetComment).Produces<CommentResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        comments.MapPost("", CreateComment).Produces<CommentResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        comments.MapPut("/{id:guid}", UpdateComment).Produces<CommentResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        comments.MapDelete("/{id:guid}", DeleteComment).Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        api.MapGet("/dashboard", GetDashboard).WithTags("System").Produces<DashboardResponse>();
        api.MapGet("/notifications", GetNotifications).WithTags("Integrations").Produces<List<TaskTracker.Api.Integrations.TaskTrackerNotification>>();
        api.MapPost("/integrations/webhook/test", TestWebhook).WithTags("Integrations").ProducesValidationProblem().ProducesProblem(StatusCodes.Status502BadGateway);

        var attachments = api.MapGroup("/attachments").WithTags("Attachments");
        attachments.MapGet("", GetAttachments).Produces<List<AttachmentResponse>>();
        attachments.MapGet("/{id:guid}/file", DownloadAttachmentFile).Produces(StatusCodes.Status200OK).ProducesProblem(StatusCodes.Status404NotFound);
        attachments.MapGet("/{id:guid}", GetAttachment).Produces<AttachmentResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        attachments.MapPost("", CreateAttachment).Produces<AttachmentResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        attachments.MapPut("/{id:guid}", UpdateAttachment).Produces<AttachmentResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        attachments.MapDelete("/{id:guid}", DeleteAttachment).Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> GetDashboard(TaskTrackerDbContext db, IMemoryCache cache, CancellationToken ct)
    {
        const string cacheKey = "TaskTracker:Dashboard";
        if (cache.TryGetValue(cacheKey, out DashboardResponse? cached)) return Results.Ok(cached);

        var response = new DashboardResponse(
            await db.Users.AsNoTracking().CountAsync(ct),
            await db.Projects.AsNoTracking().CountAsync(ct),
            await db.Tasks.AsNoTracking().CountAsync(ct),
            await db.Tasks.AsNoTracking().CountAsync(task => task.Status != Domain.TaskStatus.Done, ct),
            await db.Tasks.AsNoTracking().CountAsync(task => task.Status == Domain.TaskStatus.Done, ct));
        cache.Set(cacheKey, response, TimeSpan.FromSeconds(30));
        return Results.Ok(response);
    }

    private static IResult GetNotifications(NotificationStore notifications) => Results.Ok(notifications.GetAll());

    private static async Task<IResult> TestWebhook(IntegrationWebhookTestRequest request, IConfiguration configuration, HttpClient httpClient, CancellationToken ct)
    {
        var url = string.IsNullOrWhiteSpace(request.Url) ? configuration["Integrations:WebhookUrl"] : request.Url;
        if (string.IsNullOrWhiteSpace(url)) return Results.BadRequest(new { message = "Webhook URL is not configured." });

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
        httpRequest.Headers.TryAddWithoutValidation("X-TaskTracker-Event", "integration.test");
        httpRequest.Content = JsonContent.Create(new { eventName = "integration.test", message = "TaskTracker webhook test", sentAtUtc = DateTime.UtcNow });

        try
        {
            using var response = await httpClient.SendAsync(httpRequest, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Webhook test failed", detail: $"External endpoint returned {(int)response.StatusCode}.");
            return Results.Ok(new { delivered = true, url });
        }
        catch (Exception exception)
        {
            return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Webhook test failed", detail: exception.Message);
        }
    }

    private static async Task<IResult> GetUsers(TaskTrackerDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Users.AsNoTracking().OrderBy(user => user.DisplayName)
            .Select(user => ToResponse(user)).ToListAsync(ct));

    private static async Task<IResult> GetUser(Guid id, TaskTrackerDbContext db, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == id, ct);
        return user is null ? NotFound("User", id) : Results.Ok(ToResponse(user));
    }

    private static async Task<IResult> CreateUser(UserRequest request, TaskTrackerDbContext db, IPasswordHasher<User> passwordHasher, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!ValidName(request.DisplayName, 120)) return Invalid("displayName", "Display name is required and must be at most 120 characters.");
        if (!ValidEmail(request.Email)) return Invalid("email", "A valid email address of at most 320 characters is required.");
        if (!ValidPassword(request.Password)) return Invalid("password", "Password must be between 12 and 128 characters.");
        if (!Enum.IsDefined(request.Role)) return Invalid("role", "Role is not supported.");

        var email = request.Email!.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(user => user.Email == email, ct)) return Conflict("A user with this email already exists.");

        var user = new User { DisplayName = request.DisplayName!.Trim(), Email = email, Role = request.Role };
        user.PasswordHash = passwordHasher.HashPassword(user, request.Password!);
        db.Users.Add(user);
        var error = await SaveChanges(db, loggerFactory, ct);
        return error ?? Results.Created($"/api/users/{user.Id}", ToResponse(user));
    }

    private static async Task<IResult> UpdateUser(Guid id, UserRequest request, TaskTrackerDbContext db, IPasswordHasher<User> passwordHasher, ClaimsPrincipal currentUser, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!ValidName(request.DisplayName, 120)) return Invalid("displayName", "Display name is required and must be at most 120 characters.");
        if (!ValidEmail(request.Email)) return Invalid("email", "A valid email address of at most 320 characters is required.");
        if (request.Password is not null && !ValidPassword(request.Password)) return Invalid("password", "Password must be between 12 and 128 characters.");
        if (!Enum.IsDefined(request.Role)) return Invalid("role", "Role is not supported.");

        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return NotFound("User", id);
        if (user.Role == UserRole.Admin && request.Role != UserRole.Admin &&
            await db.Users.CountAsync(candidate => candidate.Role == UserRole.Admin, ct) == 1)
            return Conflict("The last administrator cannot be demoted.");
        var currentUserId = currentUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? currentUser.FindFirstValue("sub");
        if (currentUserId == id.ToString() && request.Role != UserRole.Admin)
            return Conflict("You cannot remove your own administrator role.");
        var email = request.Email!.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(other => other.Id != id && other.Email == email, ct)) return Conflict("A user with this email already exists.");

        user.DisplayName = request.DisplayName!.Trim();
        user.Email = email;
        user.Role = request.Role;
        if (request.Password is not null) user.PasswordHash = passwordHasher.HashPassword(user, request.Password);
        var error = await SaveChanges(db, loggerFactory, ct);
        return error ?? Results.Ok(ToResponse(user));
    }

    private static async Task<IResult> DeleteUser(Guid id, TaskTrackerDbContext db, ClaimsPrincipal currentUser, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return NotFound("User", id);
        var currentUserId = currentUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? currentUser.FindFirstValue("sub");
        if (currentUserId == id.ToString()) return Conflict("You cannot delete your own account while signed in.");
        if (user.Role == UserRole.Admin && await db.Users.CountAsync(candidate => candidate.Role == UserRole.Admin, ct) == 1)
            return Conflict("The last administrator cannot be deleted.");
        db.Users.Remove(user);
        var error = await SaveChanges(db, loggerFactory, ct);
        return error ?? Results.NoContent();
    }

    private static async Task<IResult> GetProjects(TaskTrackerDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Projects.AsNoTracking().OrderBy(project => project.Name)
            .Select(project => new ProjectResponse(project.Id, project.Name, project.Description, project.OwnerUserId,
                project.Owner.DisplayName, project.CreatedAtUtc, project.Members.Count, project.Tasks.Count)).ToListAsync(ct));

    private static async Task<IResult> GetProject(Guid id, TaskTrackerDbContext db, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().Where(project => project.Id == id)
            .Select(project => new ProjectResponse(project.Id, project.Name, project.Description, project.OwnerUserId,
                project.Owner.DisplayName, project.CreatedAtUtc, project.Members.Count, project.Tasks.Count)).FirstOrDefaultAsync(ct);
        return project is null ? NotFound("Project", id) : Results.Ok(project);
    }

    private static async Task<IResult> CreateProject(ProjectRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!ValidName(request.Name, 160)) return Invalid("name", "Project name is required and must be at most 160 characters.");
        if (request.Description?.Length > 4000) return Invalid("description", "Description must be at most 4000 characters.");
        var owner = await db.Users.FindAsync([request.OwnerUserId], ct);
        if (owner is null) return Invalid("ownerUserId", "The specified project owner does not exist.");
        if (owner.Role is not (UserRole.Admin or UserRole.ProjectManager)) return Invalid("ownerUserId", "The project owner must have the Admin or ProjectManager role.");

        var project = new Project { Name = request.Name!.Trim(), Description = Clean(request.Description), OwnerUserId = owner.Id };
        db.Projects.Add(project);
        var error = await SaveChanges(db, loggerFactory, ct);
        return error ?? Results.Created($"/api/projects/{project.Id}", ToResponse(project, owner.DisplayName, 0, 0));
    }

    private static async Task<IResult> UpdateProject(Guid id, ProjectRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!ValidName(request.Name, 160)) return Invalid("name", "Project name is required and must be at most 160 characters.");
        if (request.Description?.Length > 4000) return Invalid("description", "Description must be at most 4000 characters.");
        var project = await db.Projects.FindAsync([id], ct);
        if (project is null) return NotFound("Project", id);
        var owner = await db.Users.FindAsync([request.OwnerUserId], ct);
        if (owner is null) return Invalid("ownerUserId", "The specified project owner does not exist.");
        if (owner.Role is not (UserRole.Admin or UserRole.ProjectManager)) return Invalid("ownerUserId", "The project owner must have the Admin or ProjectManager role.");

        project.Name = request.Name!.Trim();
        project.Description = Clean(request.Description);
        project.OwnerUserId = owner.Id;
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Ok(await db.Projects.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new ProjectResponse(item.Id, item.Name, item.Description, item.OwnerUserId,
                item.Owner.DisplayName, item.CreatedAtUtc, item.Members.Count, item.Tasks.Count)).SingleAsync(ct));
    }

    private static async Task<IResult> DeleteProject(Guid id, TaskTrackerDbContext db, IAttachmentFileStorage fileStorage, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var project = await db.Projects.FindAsync([id], ct);
        if (project is null) return NotFound("Project", id);
        var storageKeys = await db.Attachments.Where(attachment => attachment.Task.ProjectId == id)
            .Select(attachment => attachment.StorageKey).ToListAsync(ct);
        db.Projects.Remove(project);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        await DeleteStoredFiles(storageKeys, fileStorage, loggerFactory.CreateLogger(nameof(ApiEndpoints)), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetProjectMembers(Guid projectId, TaskTrackerDbContext db, CancellationToken ct)
    {
        if (!await db.Projects.AnyAsync(project => project.Id == projectId, ct)) return NotFound("Project", projectId);
        var members = await db.ProjectMembers.AsNoTracking().Where(member => member.ProjectId == projectId)
            .OrderBy(member => member.User.DisplayName)
            .Select(member => new ProjectMemberResponse(member.ProjectId, member.UserId, member.User.DisplayName, member.AddedAtUtc))
            .ToListAsync(ct);
        return Results.Ok(members);
    }

    private static async Task<IResult> AddProjectMember(Guid projectId, ProjectMemberRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!await db.Projects.AnyAsync(project => project.Id == projectId, ct)) return NotFound("Project", projectId);
        if (!await db.Users.AnyAsync(user => user.Id == request.UserId, ct)) return Invalid("userId", "The specified user does not exist.");
        if (await db.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.UserId == request.UserId, ct))
            return Conflict("This user is already a member of the project.");

        db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = request.UserId });
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        var response = await db.ProjectMembers.AsNoTracking().Where(member => member.ProjectId == projectId && member.UserId == request.UserId)
            .Select(member => new ProjectMemberResponse(member.ProjectId, member.UserId, member.User.DisplayName, member.AddedAtUtc))
            .SingleAsync(ct);
        return Results.Created($"/api/projects/{projectId}/members/{request.UserId}", response);
    }

    private static async Task<IResult> RemoveProjectMember(Guid projectId, Guid userId, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var member = await db.ProjectMembers.FindAsync([projectId, userId], ct);
        if (member is null) return NotFound("Project membership", userId);
        db.ProjectMembers.Remove(member);
        var error = await SaveChanges(db, loggerFactory, ct);
        return error ?? Results.NoContent();
    }

    private static async Task<IResult> GetTasks(Guid? projectId, WorkTaskStatus? status, int? skip, int? take,
        string? sortBy, string? sortOrder, TaskTrackerDbContext db, CancellationToken ct)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value)) return Invalid("status", "Status is not supported.");
        var normalizedSortBy = (sortBy ?? "createdAtUtc").Trim().ToLowerInvariant();
        if (normalizedSortBy is not ("createdatutc" or "updatedatutc" or "duedatutc" or "title" or "status" or "priority"))
            return Invalid("sortBy", "Sort field must be createdAtUtc, updatedAtUtc, dueAtUtc, title, status, or priority.");
        var descending = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(sortOrder) && !descending && !string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase))
            return Invalid("sortOrder", "Sort order must be 'asc' or 'desc'.");

        var query = db.Tasks.AsNoTracking().AsQueryable();
        if (projectId.HasValue) query = query.Where(task => task.ProjectId == projectId.Value);
        if (status.HasValue) query = query.Where(task => task.Status == status.Value);
        IOrderedQueryable<TaskItem> orderedQuery = normalizedSortBy switch
        {
            "updatedatutc" => descending ? query.OrderByDescending(task => task.UpdatedAtUtc) : query.OrderBy(task => task.UpdatedAtUtc),
            "duedatutc" => descending ? query.OrderByDescending(task => task.DueAtUtc) : query.OrderBy(task => task.DueAtUtc),
            "title" => descending ? query.OrderByDescending(task => task.Title) : query.OrderBy(task => task.Title),
            "status" => descending ? query.OrderByDescending(task => task.Status) : query.OrderBy(task => task.Status),
            "priority" => descending ? query.OrderByDescending(task => task.Priority) : query.OrderBy(task => task.Priority),
            _ => descending ? query.OrderByDescending(task => task.CreatedAtUtc) : query.OrderBy(task => task.CreatedAtUtc)
        };
        orderedQuery = orderedQuery.ThenBy(task => task.Id);
        var offset = Math.Max(skip ?? 0, 0);
        var pageSize = Math.Clamp(take ?? 100, 1, 500);
        return Results.Ok(await orderedQuery.Skip(offset).Take(pageSize).Select(task => new TaskResponse(task.Id, task.ProjectId,
            task.Title, task.Description, task.Status, task.Priority, task.AssigneeUserId, task.Assignee == null ? null : task.Assignee.DisplayName,
            task.CreatedByUserId, task.CreatedByUser.DisplayName, task.DueAtUtc, task.CreatedAtUtc, task.UpdatedAtUtc)).ToListAsync(ct));
    }

    private static async Task<IResult> GetTask(Guid id, TaskTrackerDbContext db, CancellationToken ct)
    {
        var task = await db.Tasks.AsNoTracking().Where(task => task.Id == id)
            .Select(task => new TaskResponse(task.Id, task.ProjectId, task.Title, task.Description, task.Status, task.Priority,
                task.AssigneeUserId, task.Assignee == null ? null : task.Assignee.DisplayName, task.CreatedByUserId,
                task.CreatedByUser.DisplayName, task.DueAtUtc, task.CreatedAtUtc, task.UpdatedAtUtc)).FirstOrDefaultAsync(ct);
        return task is null ? NotFound("Task", id) : Results.Ok(task);
    }

    private static async Task<IResult> CreateTask(TaskRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var validation = await ValidateTask(request, db, ct);
        if (validation is not null) return validation;
        var now = DateTime.UtcNow;
        var task = new TaskItem
        {
            ProjectId = request.ProjectId,
            Title = request.Title!.Trim(),
            Description = Clean(request.Description),
            Status = request.Status,
            Priority = request.Priority,
            AssigneeUserId = request.AssigneeUserId,
            CreatedByUserId = request.CreatedByUserId,
            DueAtUtc = NormalizeUtc(request.DueAtUtc),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.Tasks.Add(task);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Created($"/api/tasks/{task.Id}", await db.Tasks.AsNoTracking().Where(item => item.Id == task.Id)
            .Select(item => new TaskResponse(item.Id, item.ProjectId, item.Title, item.Description, item.Status, item.Priority,
                item.AssigneeUserId, item.Assignee == null ? null : item.Assignee.DisplayName, item.CreatedByUserId,
                item.CreatedByUser.DisplayName, item.DueAtUtc, item.CreatedAtUtc, item.UpdatedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> UpdateTask(Guid id, TaskRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var task = await db.Tasks.FindAsync([id], ct);
        if (task is null) return NotFound("Task", id);
        var validation = await ValidateTask(request, db, ct);
        if (validation is not null) return validation;
        task.ProjectId = request.ProjectId;
        task.Title = request.Title!.Trim();
        task.Description = Clean(request.Description);
        task.Status = request.Status;
        task.Priority = request.Priority;
        task.AssigneeUserId = request.AssigneeUserId;
        task.CreatedByUserId = request.CreatedByUserId;
        task.DueAtUtc = NormalizeUtc(request.DueAtUtc);
        task.UpdatedAtUtc = DateTime.UtcNow;
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Ok(await db.Tasks.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new TaskResponse(item.Id, item.ProjectId, item.Title, item.Description, item.Status, item.Priority,
                item.AssigneeUserId, item.Assignee == null ? null : item.Assignee.DisplayName, item.CreatedByUserId,
                item.CreatedByUser.DisplayName, item.DueAtUtc, item.CreatedAtUtc, item.UpdatedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> UpdateTaskStatus(Guid id, TaskStatusRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var task = await db.Tasks.FindAsync([id], ct);
        if (task is null) return NotFound("Task", id);
        if (!Enum.IsDefined(request.Status)) return Invalid("status", "Status is not supported.");
        task.Status = request.Status;
        task.UpdatedAtUtc = DateTime.UtcNow;
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Ok(await db.Tasks.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new TaskResponse(item.Id, item.ProjectId, item.Title, item.Description, item.Status, item.Priority,
                item.AssigneeUserId, item.Assignee == null ? null : item.Assignee.DisplayName, item.CreatedByUserId,
                item.CreatedByUser.DisplayName, item.DueAtUtc, item.CreatedAtUtc, item.UpdatedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> DeleteTask(Guid id, TaskTrackerDbContext db, IAttachmentFileStorage fileStorage, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var task = await db.Tasks.FindAsync([id], ct);
        if (task is null) return NotFound("Task", id);
        var storageKeys = await db.Attachments.Where(attachment => attachment.TaskItemId == id)
            .Select(attachment => attachment.StorageKey).ToListAsync(ct);
        db.Tasks.Remove(task);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        await DeleteStoredFiles(storageKeys, fileStorage, loggerFactory.CreateLogger(nameof(ApiEndpoints)), ct);
        return Results.NoContent();
    }

    private static async Task<IResult?> ValidateTask(TaskRequest request, TaskTrackerDbContext db, CancellationToken ct)
    {
        if (!ValidName(request.Title, 200)) return Invalid("title", "Task title is required and must be at most 200 characters.");
        if (request.Description?.Length > 8000) return Invalid("description", "Description must be at most 8000 characters.");
        if (!Enum.IsDefined(request.Status)) return Invalid("status", "Status is not supported.");
        if (!Enum.IsDefined(request.Priority)) return Invalid("priority", "Priority is not supported.");
        var project = await db.Projects.AsNoTracking().Where(item => item.Id == request.ProjectId)
            .Select(item => new { item.Id, item.OwnerUserId }).FirstOrDefaultAsync(ct);
        if (project is null) return Invalid("projectId", "The specified project does not exist.");
        if (!await IsProjectParticipant(db, project.Id, project.OwnerUserId, request.CreatedByUserId, ct))
            return Invalid("createdByUserId", "The task creator must be the project owner or a project member.");
        if (request.AssigneeUserId is Guid assigneeId &&
            !await IsProjectParticipant(db, project.Id, project.OwnerUserId, assigneeId, ct))
            return Invalid("assigneeUserId", "The assignee must be the project owner or a project member.");
        return null;
    }

    private static async Task<IResult> GetComments(Guid? taskItemId, TaskTrackerDbContext db, CancellationToken ct)
    {
        var query = db.Comments.AsNoTracking().AsQueryable();
        if (taskItemId.HasValue) query = query.Where(comment => comment.TaskItemId == taskItemId.Value);
        return Results.Ok(await query.OrderBy(comment => comment.CreatedAtUtc).Select(comment => new CommentResponse(comment.Id,
            comment.TaskItemId, comment.AuthorUserId, comment.Author.DisplayName, comment.Body, comment.CreatedAtUtc)).ToListAsync(ct));
    }

    private static async Task<IResult> GetComment(Guid id, TaskTrackerDbContext db, CancellationToken ct)
    {
        var comment = await db.Comments.AsNoTracking().Where(comment => comment.Id == id)
            .Select(comment => new CommentResponse(comment.Id, comment.TaskItemId, comment.AuthorUserId,
                comment.Author.DisplayName, comment.Body, comment.CreatedAtUtc)).FirstOrDefaultAsync(ct);
        return comment is null ? NotFound("Comment", id) : Results.Ok(comment);
    }

    private static async Task<IResult> CreateComment(CommentRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var validation = await ValidateComment(request, db, ct);
        if (validation is not null) return validation;
        var comment = new Comment { TaskItemId = request.TaskItemId, AuthorUserId = request.AuthorUserId, Body = request.Body!.Trim() };
        db.Comments.Add(comment);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Created($"/api/comments/{comment.Id}", await db.Comments.AsNoTracking().Where(item => item.Id == comment.Id)
            .Select(item => new CommentResponse(item.Id, item.TaskItemId, item.AuthorUserId, item.Author.DisplayName, item.Body, item.CreatedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> UpdateComment(Guid id, CommentRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var comment = await db.Comments.FindAsync([id], ct);
        if (comment is null) return NotFound("Comment", id);
        var validation = await ValidateComment(request, db, ct);
        if (validation is not null) return validation;
        comment.TaskItemId = request.TaskItemId;
        comment.AuthorUserId = request.AuthorUserId;
        comment.Body = request.Body!.Trim();
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Ok(await db.Comments.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new CommentResponse(item.Id, item.TaskItemId, item.AuthorUserId,
                item.Author.DisplayName, item.Body, item.CreatedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> DeleteComment(Guid id, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var comment = await db.Comments.FindAsync([id], ct);
        if (comment is null) return NotFound("Comment", id);
        db.Comments.Remove(comment);
        var error = await SaveChanges(db, loggerFactory, ct);
        return error ?? Results.NoContent();
    }

    private static async Task<IResult?> ValidateComment(CommentRequest request, TaskTrackerDbContext db, CancellationToken ct)
    {
        if (!ValidName(request.Body, 4000)) return Invalid("body", "Comment body is required and must be at most 4000 characters.");
        var task = await db.Tasks.AsNoTracking().Where(item => item.Id == request.TaskItemId)
            .Select(item => new { item.ProjectId, item.Project.OwnerUserId }).FirstOrDefaultAsync(ct);
        if (task is null) return Invalid("taskItemId", "The specified task does not exist.");
        if (!await IsProjectParticipant(db, task.ProjectId, task.OwnerUserId, request.AuthorUserId, ct))
            return Invalid("authorUserId", "The comment author must be the project owner or a project member.");
        return null;
    }

    private static async Task<IResult> UploadAttachment(Guid taskItemId, [FromQuery] Guid uploadedByUserId, IFormFile? file,
        TaskTrackerDbContext db, IAttachmentFileStorage fileStorage, IConfiguration configuration, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return Invalid("file", "Choose a non-empty file to upload.");
        var maxFileSize = configuration.GetValue<long>("FileStorage:MaxFileSizeBytes", 10 * 1024 * 1024);
        if (file.Length > maxFileSize) return Invalid("file", $"File size cannot exceed {maxFileSize} bytes.");
        var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (!ValidName(fileName, 255)) return Invalid("file", "File name is required and must be at most 255 characters.");
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var expectedContentType = extension switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => null
        };
        if (expectedContentType is null) return Invalid("file", "Only PNG, JPG, and JPEG images are supported.");
        var contentType = string.IsNullOrWhiteSpace(file.ContentType) ? "" : file.ContentType.Trim();
        if (!string.Equals(contentType, expectedContentType, StringComparison.OrdinalIgnoreCase))
            return Invalid("file", $"File content type must be {expectedContentType} for this extension.");
        var request = new AttachmentRequest(taskItemId, uploadedByUserId, fileName, "00000000000000000000000000000000", contentType, file.Length);
        var validation = await ValidateAttachment(request, db, ct);
        if (validation is not null) return validation;

        await using var content = file.OpenReadStream();
        var signature = new byte[8];
        var signatureLength = 0;
        while (signatureLength < signature.Length)
        {
            var bytesRead = await content.ReadAsync(signature.AsMemory(signatureLength), ct);
            if (bytesRead == 0) break;
            signatureLength += bytesRead;
        }
        if (!HasValidImageSignature(extension, signature.AsSpan(0, signatureLength)))
            return Invalid("file", "File content does not match a valid PNG or JPEG image signature.");
        if (!content.CanSeek) return Invalid("file", "Uploaded file stream must support validation.");
        content.Position = 0;
        var storageKey = await fileStorage.SaveAsync(content, ct);
        var attachment = new DomainAttachment
        {
            TaskItemId = taskItemId,
            UploadedByUserId = uploadedByUserId,
            FileName = fileName,
            StorageKey = storageKey,
            ContentType = contentType,
            SizeBytes = file.Length
        };
        db.Attachments.Add(attachment);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null)
        {
            await fileStorage.DeleteAsync(storageKey, ct);
            return error;
        }
        var response = await db.Attachments.AsNoTracking().Where(item => item.Id == attachment.Id)
            .Select(item => new AttachmentResponse(item.Id, item.TaskItemId, item.UploadedByUserId, item.UploadedByUser.DisplayName,
                item.FileName, item.StorageKey, item.ContentType, item.SizeBytes, item.UploadedAtUtc)).SingleAsync(ct);
        return Results.Created($"/api/attachments/{attachment.Id}", response);
    }

    private static bool HasValidImageSignature(string extension, ReadOnlySpan<byte> signature) => extension switch
    {
        ".png" => signature.Length >= 8 && signature.SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        ".jpg" or ".jpeg" => signature.Length >= 3 && signature[0] == 0xFF && signature[1] == 0xD8 && signature[2] == 0xFF,
        _ => false
    };

    private static async Task<IResult> DownloadAttachmentFile(Guid id, TaskTrackerDbContext db, IAttachmentFileStorage fileStorage, CancellationToken ct)
    {
        var attachment = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, ct);
        if (attachment is null) return NotFound("Attachment", id);
        if (!Guid.TryParseExact(attachment.StorageKey, "N", out _)) return NotFound("Attachment file", id);
        var stream = await fileStorage.OpenReadAsync(attachment.StorageKey, ct);
        return stream is null ? NotFound("Attachment file", id) : Results.File(stream, attachment.ContentType, attachment.FileName, enableRangeProcessing: true);
    }

    private static async Task<IResult> GetAttachments(Guid? taskItemId, TaskTrackerDbContext db, CancellationToken ct)
    {
        var query = db.Attachments.AsNoTracking().AsQueryable();
        if (taskItemId.HasValue) query = query.Where(attachment => attachment.TaskItemId == taskItemId.Value);
        return Results.Ok(await query.OrderBy(attachment => attachment.UploadedAtUtc).Select(attachment => new AttachmentResponse(
            attachment.Id, attachment.TaskItemId, attachment.UploadedByUserId, attachment.UploadedByUser.DisplayName,
            attachment.FileName, attachment.StorageKey, attachment.ContentType, attachment.SizeBytes, attachment.UploadedAtUtc)).ToListAsync(ct));
    }

    private static async Task<IResult> GetAttachment(Guid id, TaskTrackerDbContext db, CancellationToken ct)
    {
        var attachment = await db.Attachments.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new AttachmentResponse(item.Id, item.TaskItemId, item.UploadedByUserId, item.UploadedByUser.DisplayName,
                item.FileName, item.StorageKey, item.ContentType, item.SizeBytes, item.UploadedAtUtc)).FirstOrDefaultAsync(ct);
        return attachment is null ? NotFound("Attachment", id) : Results.Ok(attachment);
    }

    private static async Task<IResult> CreateAttachment(AttachmentRequest request, TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var validation = await ValidateAttachment(request, db, ct);
        if (validation is not null) return validation;
        var attachment = new DomainAttachment
        {
            TaskItemId = request.TaskItemId,
            UploadedByUserId = request.UploadedByUserId,
            FileName = request.FileName!.Trim(),
            StorageKey = request.StorageKey!.Trim(),
            ContentType = request.ContentType!.Trim(),
            SizeBytes = request.SizeBytes
        };
        db.Attachments.Add(attachment);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        return Results.Created($"/api/attachments/{attachment.Id}", await db.Attachments.AsNoTracking().Where(item => item.Id == attachment.Id)
            .Select(item => new AttachmentResponse(item.Id, item.TaskItemId, item.UploadedByUserId, item.UploadedByUser.DisplayName,
                item.FileName, item.StorageKey, item.ContentType, item.SizeBytes, item.UploadedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> UpdateAttachment(Guid id, AttachmentRequest request, TaskTrackerDbContext db, IAttachmentFileStorage fileStorage, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var attachment = await db.Attachments.FindAsync([id], ct);
        if (attachment is null) return NotFound("Attachment", id);
        var previousStorageKey = attachment.StorageKey;
        var validation = await ValidateAttachment(request, db, ct);
        if (validation is not null) return validation;
        attachment.TaskItemId = request.TaskItemId;
        attachment.UploadedByUserId = request.UploadedByUserId;
        attachment.FileName = request.FileName!.Trim();
        attachment.StorageKey = request.StorageKey!.Trim();
        attachment.ContentType = request.ContentType!.Trim();
        attachment.SizeBytes = request.SizeBytes;
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        if (previousStorageKey != attachment.StorageKey && Guid.TryParseExact(previousStorageKey, "N", out _))
            await fileStorage.DeleteAsync(previousStorageKey, ct);
        return Results.Ok(await db.Attachments.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new AttachmentResponse(item.Id, item.TaskItemId, item.UploadedByUserId, item.UploadedByUser.DisplayName,
                item.FileName, item.StorageKey, item.ContentType, item.SizeBytes, item.UploadedAtUtc)).SingleAsync(ct));
    }

    private static async Task<IResult> DeleteAttachment(Guid id, TaskTrackerDbContext db, IAttachmentFileStorage fileStorage, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var attachment = await db.Attachments.FindAsync([id], ct);
        if (attachment is null) return NotFound("Attachment", id);
        db.Attachments.Remove(attachment);
        var error = await SaveChanges(db, loggerFactory, ct);
        if (error is not null) return error;
        if (Guid.TryParseExact(attachment.StorageKey, "N", out _))
            await fileStorage.DeleteAsync(attachment.StorageKey, ct);
        return Results.NoContent();
    }

    private static async Task<IResult?> ValidateAttachment(AttachmentRequest request, TaskTrackerDbContext db, CancellationToken ct)
    {
        if (!ValidName(request.FileName, 255)) return Invalid("fileName", "File name is required and must be at most 255 characters.");
        if (!ValidName(request.StorageKey, 512)) return Invalid("storageKey", "Storage key is required and must be at most 512 characters.");
        if (!ValidName(request.ContentType, 160)) return Invalid("contentType", "Content type is required and must be at most 160 characters.");
        if (request.SizeBytes < 0) return Invalid("sizeBytes", "File size cannot be negative.");
        var task = await db.Tasks.AsNoTracking().Where(item => item.Id == request.TaskItemId)
            .Select(item => new { item.ProjectId, item.Project.OwnerUserId }).FirstOrDefaultAsync(ct);
        if (task is null) return Invalid("taskItemId", "The specified task does not exist.");
        if (!await IsProjectParticipant(db, task.ProjectId, task.OwnerUserId, request.UploadedByUserId, ct))
            return Invalid("uploadedByUserId", "The uploader must be the project owner or a project member.");
        return null;
    }

    private static async Task<bool> IsProjectParticipant(TaskTrackerDbContext db, Guid projectId, Guid ownerUserId, Guid userId, CancellationToken ct) =>
        ownerUserId == userId || await db.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.UserId == userId, ct);

    private static async Task DeleteStoredFiles(IEnumerable<string> storageKeys, IAttachmentFileStorage fileStorage, ILogger logger, CancellationToken ct)
    {
        foreach (var storageKey in storageKeys.Where(key => Guid.TryParseExact(key, "N", out _)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                await fileStorage.DeleteAsync(storageKey, ct);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogError(exception, "Failed to remove attachment content {StorageKey} after deleting its database record.", storageKey);
                throw;
            }
        }
    }

    private static async Task<IResult?> SaveChanges(TaskTrackerDbContext db, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException exception)
        {
            loggerFactory.CreateLogger(nameof(ApiEndpoints)).LogWarning(exception, "A database constraint rejected an API change.");
            return Conflict("The change conflicts with existing data or violates a relationship constraint.");
        }
    }

    private static bool ValidName(string? value, int maxLength) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;
    private static bool ValidPassword(string? value) => value is { Length: >= 12 and <= 128 };
    private static bool ValidEmail(string? value)
    {
        if (value is null || value.Length > 320 || !System.Net.Mail.MailAddress.TryCreate(value.Trim(), out var address)) return false;
        return string.Equals(address.Address, value.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime? NormalizeUtc(DateTime? value) => value.HasValue
        ? value.Value.Kind switch
        {
            DateTimeKind.Utc => value.Value,
            DateTimeKind.Local => value.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
        }
        : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
    private static IResult NotFound(string entity, Guid id) => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: $"{entity} not found", detail: $"No {entity.ToLowerInvariant()} exists with id '{id}'.");
    private static IResult Conflict(string message) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: message);

    private static UserResponse ToResponse(User user) => new(user.Id, user.DisplayName, user.Email, user.Role, user.CreatedAtUtc);
    private static ProjectResponse ToResponse(Project project, string ownerName, int memberCount, int taskCount) => new(project.Id, project.Name, project.Description, project.OwnerUserId, ownerName, project.CreatedAtUtc, memberCount, taskCount);
}
