using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskTracker.Api.Data;

namespace TaskTracker.Api.Tests;

public sealed class ApiIntegrationTests(TestApplicationFactory factory) : IClassFixture<TestApplicationFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task DashboardAndHealthEndpointsAreAvailable()
    {
        using var dashboard = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        Assert.Equal("text/html", dashboard.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Task Tracker", await dashboard.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var script = await _client.GetAsync("/app.js");
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Contains("/api/tasks", await script.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var styles = await _client.GetAsync("/dashboard.css");
        Assert.Equal(HttpStatusCode.OK, styles.StatusCode);

        var health = await _client.GetFromJsonAsync<JsonElement>("/api/health");
        Assert.Equal("Running", health.GetProperty("status").GetString());

        using var dashboard = await _client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        using var notifications = await _client.GetAsync("/api/notifications");
        Assert.Equal(HttpStatusCode.OK, notifications.StatusCode);
    }

    [Fact]
    public async Task UploadedFileCanBeDownloadedAndProjectDeletionRemovesIt()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = await CreateUser($"manager-{suffix}@example.test", "ProjectManager");
        var project = await CreateProject(user.Id, $"Files {suffix}");
        var task = await CreateTask(project.Id, user.Id, $"Upload {suffix}");
        var contents = Encoding.UTF8.GetBytes("stage three attachment content");
        var attachment = await UploadFile(task.Id, user.Id, "../evidence.txt", contents);

        Assert.Equal("evidence.txt", attachment.FileName);
        Assert.Equal(contents.Length, attachment.SizeBytes);
        var storedFile = Path.Combine(factory.UploadDirectory, attachment.StorageKey);
        Assert.True(File.Exists(storedFile));
        using (var download = await _client.GetAsync($"/api/attachments/{attachment.Id}/file"))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal("evidence.txt", download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
            Assert.Equal(contents, await download.Content.ReadAsByteArrayAsync());
        }

        using var deleteProject = await _client.DeleteAsync($"/api/projects/{project.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteProject.StatusCode);
        using var missingFile = await _client.GetAsync($"/api/attachments/{attachment.Id}/file");
        Assert.Equal(HttpStatusCode.NotFound, missingFile.StatusCode);
        Assert.False(File.Exists(storedFile));
    }

    [Fact]
    public async Task DeletingAttachmentRemovesItsStoredFile()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = await CreateUser($"manager-{suffix}@example.test", "ProjectManager");
        var project = await CreateProject(user.Id, $"Delete file {suffix}");
        var task = await CreateTask(project.Id, user.Id, $"Task {suffix}");
        var attachment = await UploadFile(task.Id, user.Id, "remove.txt", Encoding.UTF8.GetBytes("remove me"));
        var storedFile = Path.Combine(factory.UploadDirectory, attachment.StorageKey);
        Assert.True(File.Exists(storedFile));

        using var deleteResponse = await _client.DeleteAsync($"/api/attachments/{attachment.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        using var missingFile = await _client.GetAsync($"/api/attachments/{attachment.Id}/file");
        Assert.Equal(HttpStatusCode.NotFound, missingFile.StatusCode);
        Assert.False(File.Exists(storedFile));
    }

    [Fact]
    public async Task ProjectMembersCanCommentAndTaskFiltersFollowStatusChanges()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var owner = await CreateUser($"owner-{suffix}@example.test", "ProjectManager");
        var member = await CreateUser($"member-{suffix}@example.test", "Member");
        var project = await CreateProject(owner.Id, $"Membership {suffix}");
        using (var membership = await _client.PostAsJsonAsync($"/api/projects/{project.Id}/members", new { userId = member.Id }))
            Assert.Equal(HttpStatusCode.Created, membership.StatusCode);

        var task = await CreateTask(project.Id, owner.Id, $"Status {suffix}");
        using var update = await _client.PutAsJsonAsync($"/api/tasks/{task.Id}", new
        {
            projectId = project.Id,
            title = task.Title,
            description = task.Description,
            status = "InProgress",
            priority = task.Priority,
            assigneeUserId = member.Id,
            createdByUserId = owner.Id,
            dueAtUtc = task.DueAtUtc
        });
        update.EnsureSuccessStatusCode();

        var filteredTasks = await _client.GetFromJsonAsync<TaskResponse[]>($"/api/tasks?projectId={project.Id}&status=InProgress");
        var filteredTask = Assert.Single(filteredTasks!);
        Assert.Equal(member.Id, filteredTask.AssigneeUserId);

        using var commentResponse = await _client.PostAsJsonAsync("/api/comments", new
        {
            taskItemId = task.Id,
            authorUserId = member.Id,
            body = "A project member can comment"
        });
        Assert.Equal(HttpStatusCode.Created, commentResponse.StatusCode);
        var comment = (await commentResponse.Content.ReadFromJsonAsync<CommentResponse>())!;
        Assert.Equal(member.DisplayName, comment.AuthorName);

        using var deleteProject = await _client.DeleteAsync($"/api/projects/{project.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteProject.StatusCode);
        using var missingTask = await _client.GetAsync($"/api/tasks/{task.Id}");
        Assert.Equal(HttpStatusCode.NotFound, missingTask.StatusCode);
        Assert.Empty(await _client.GetFromJsonAsync<CommentResponse[]>($"/api/comments?taskItemId={task.Id}") ?? []);
    }

    [Fact]
    public async Task UploadsLargerThanConfiguredLimitAreRejected()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = await CreateUser($"manager-{suffix}@example.test", "ProjectManager");
        var project = await CreateProject(user.Id, $"Size limit {suffix}");
        var task = await CreateTask(project.Id, user.Id, $"Task {suffix}");
        using var multipart = new MultipartFormDataContent();
        using var file = new ByteArrayContent(new byte[1025]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        multipart.Add(file, "file", "too-large.bin");

        using var response = await _client.PostAsync($"/api/tasks/{task.Id}/attachments?uploadedByUserId={user.Id}", multipart);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DuplicateEmailsAndInvalidUserDataReturnClientErrors()
    {
        var email = $"duplicate-{Guid.NewGuid():N}@example.test";
        await CreateUser(email, "Member");

        using var duplicate = await _client.PostAsJsonAsync("/api/users", new
        {
            displayName = "Duplicate",
            email = email.ToUpperInvariant(),
            role = "Member"
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var invalid = await _client.PostAsJsonAsync("/api/users", new
        {
            displayName = " ",
            email = "not-an-email",
            role = "Member"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.BadRequest, (HttpStatusCode)problem.GetProperty("status").GetInt32());
    }

    private async Task<UserResponse> CreateUser(string email, string role)
    {
        using var response = await _client.PostAsJsonAsync("/api/users", new
        {
            displayName = "Integration User",
            email,
            role
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UserResponse>())!;
    }

    private async Task<ProjectResponse> CreateProject(Guid ownerId, string name)
    {
        using var response = await _client.PostAsJsonAsync("/api/projects", new
        {
            name,
            description = "API integration test",
            ownerUserId = ownerId
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ProjectResponse>())!;
    }

    private async Task<TaskResponse> CreateTask(Guid projectId, Guid userId, string title)
    {
        using var response = await _client.PostAsJsonAsync("/api/tasks", new
        {
            projectId,
            title,
            description = (string?)null,
            status = "Todo",
            priority = "Medium",
            assigneeUserId = (Guid?)null,
            createdByUserId = userId,
            dueAtUtc = (DateTime?)null
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskResponse>())!;
    }

    private async Task<AttachmentResponse> UploadFile(Guid taskId, Guid userId, string fileName, byte[] contents)
    {
        using var multipart = new MultipartFormDataContent();
        using var file = new ByteArrayContent(contents);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        multipart.Add(file, "file", fileName);

        using var response = await _client.PostAsync($"/api/tasks/{taskId}/attachments?uploadedByUserId={userId}", multipart);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AttachmentResponse>())!;
    }

    private sealed record UserResponse(Guid Id, string DisplayName, string Email, string Role, DateTime CreatedAtUtc);
    private sealed record ProjectResponse(Guid Id, string Name, string? Description, Guid OwnerUserId, string OwnerName, DateTime CreatedAtUtc, int MemberCount, int TaskCount);
    private sealed record TaskResponse(Guid Id, Guid ProjectId, string Title, string? Description, string Status, string Priority, Guid? AssigneeUserId, string? AssigneeName, Guid CreatedByUserId, string CreatedByName, DateTime? DueAtUtc, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
    private sealed record AttachmentResponse(Guid Id, Guid TaskItemId, Guid UploadedByUserId, string UploadedByName, string FileName, string StorageKey, string ContentType, long SizeBytes, DateTime UploadedAtUtc);
    private sealed record CommentResponse(Guid Id, Guid TaskItemId, Guid AuthorUserId, string AuthorName, string Body, DateTime CreatedAtUtc);
}

public sealed class TestApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TaskTracker.Api.Tests", Guid.NewGuid().ToString("N"));

    public string UploadDirectory => Path.Combine(_testDirectory, "uploads");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_testDirectory);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={Path.Combine(_testDirectory, "tests.db")}",
            ["FileStorage:RootPath"] = Path.Combine(_testDirectory, "uploads"),
            ["FileStorage:MaxFileSizeBytes"] = "1024",
            ["Integrations:EnableOverdueScan"] = "false"
        }));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<TaskTrackerDbContext>>();
            services.RemoveAll<TaskTrackerDbContext>();
            services.AddDbContext<TaskTrackerDbContext>(options =>
                options.UseSqlite($"Data Source={Path.Combine(_testDirectory, "tests.db")};Pooling=False"));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, recursive: true);
    }
}
