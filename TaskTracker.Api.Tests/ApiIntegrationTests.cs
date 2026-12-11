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
using TaskTracker.Api.Auth;
using TaskTracker.Api.Data;

namespace TaskTracker.Api.Tests;

public sealed class ApiIntegrationTests(TestApplicationFactory factory) : IClassFixture<TestApplicationFactory>
{
    private readonly HttpClient _client = factory.CreateAuthenticatedClient();

    [Fact]
    public async Task AuthenticationProtectsApiAndSupportsRegistrationAndLogin()
    {
        using var anonymousClient = factory.CreateClient();
        using var unauthorized = await anonymousClient.GetAsync("/api/tasks");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        anonymousClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.valid.token");
        using var invalidToken = await anonymousClient.GetAsync("/api/tasks");
        Assert.Equal(HttpStatusCode.Unauthorized, invalidToken.StatusCode);
        anonymousClient.DefaultRequestHeaders.Authorization = null;

        using var health = await anonymousClient.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var shortPassword = await anonymousClient.PostAsJsonAsync("/api/auth/register", new
        {
            displayName = "New Member",
            email = $"short-{Guid.NewGuid():N}@example.test",
            password = "too-short"
        });
        Assert.Equal(HttpStatusCode.BadRequest, shortPassword.StatusCode);

        var email = $"new-{Guid.NewGuid():N}@example.test";
        const string password = "member-password-123";
        using var registration = await anonymousClient.PostAsJsonAsync("/api/auth/register", new
        {
            displayName = "New Member",
            email,
            password
        });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        Assert.Equal("no-store", registration.Headers.CacheControl?.ToString());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var registeredUser = await db.Users.SingleAsync(user => user.Email == email);
            Assert.NotNull(registeredUser.PasswordHash);
            Assert.NotEqual(password, registeredUser.PasswordHash);
        }
        var token = await registration.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Bearer", token.GetProperty("tokenType").GetString());
        Assert.Equal("Member", token.GetProperty("user").GetProperty("role").GetString());

        anonymousClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        using var authorized = await anonymousClient.GetAsync("/api/tasks");
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        using var forbidden = await anonymousClient.PostAsJsonAsync("/api/users", new
        {
            displayName = "Not an admin",
            email = $"forbidden-{Guid.NewGuid():N}@example.test",
            role = "Member",
            password
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        anonymousClient.DefaultRequestHeaders.Authorization = null;
        using var login = await anonymousClient.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var invalidLogin = await anonymousClient.PostAsJsonAsync("/api/auth/login", new { email, password = "incorrect-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.StatusCode);

        using var rateLimitFactory = new TestApplicationFactory();
        using var rateLimitClient = rateLimitFactory.CreateClient();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var retry = await rateLimitClient.PostAsJsonAsync("/api/auth/login", new { email, password = "incorrect-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, retry.StatusCode);
        }
        using var rateLimited = await rateLimitClient.PostAsJsonAsync("/api/auth/login", new { email, password = "incorrect-password" });
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimited.StatusCode);
        Assert.Equal("60", Assert.Single(rateLimited.Headers.GetValues("Retry-After")));
    }

    [Fact]
    public async Task AdminCanManageUserRolesAndDeleteUsersWhileMemberAndDemotedAdminCannot()
    {
        using var isolatedFactory = new TestApplicationFactory();
        using var adminClient = isolatedFactory.CreateAuthenticatedClient();
        using var memberClient = isolatedFactory.CreateClient();
        const string memberPassword = "member-account-password-123";
        var memberEmail = $"managed-{Guid.NewGuid():N}@example.test";
        using var registration = await memberClient.PostAsJsonAsync("/api/auth/register", new
        {
            displayName = "Managed Member",
            email = memberEmail,
            password = memberPassword
        });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var memberToken = await registration.Content.ReadFromJsonAsync<JsonElement>();
        var memberId = memberToken.GetProperty("user").GetProperty("id").GetGuid();
        memberClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", memberToken.GetProperty("accessToken").GetString());

        using var memberRoleChange = await memberClient.PutAsJsonAsync($"/api/users/{memberId}", new
        {
            displayName = "Managed Member",
            email = memberEmail,
            role = "Admin"
        });
        Assert.Equal(HttpStatusCode.Forbidden, memberRoleChange.StatusCode);
        using var memberDelete = await memberClient.DeleteAsync($"/api/users/{memberId}");
        Assert.Equal(HttpStatusCode.Forbidden, memberDelete.StatusCode);

        using var secondAdminResponse = await adminClient.PostAsJsonAsync("/api/users", new
        {
            displayName = "Second Admin",
            email = $"second-admin-{Guid.NewGuid():N}@example.test",
            role = "Admin",
            password = "second-admin-password-123"
        });
        Assert.Equal(HttpStatusCode.Created, secondAdminResponse.StatusCode);
        var secondAdmin = await secondAdminResponse.Content.ReadFromJsonAsync<JsonElement>();
        var secondAdminId = secondAdmin.GetProperty("id").GetGuid();
        var firstAdminId = await GetUserId(isolatedFactory, "integration-admin@example.test");
        using var secondAdminClient = isolatedFactory.CreateClient();
        using (var scope = isolatedFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var user = await db.Users.SingleAsync(candidate => candidate.Id == secondAdminId);
            var token = scope.ServiceProvider.GetRequiredService<JwtTokenService>().Create(user);
            secondAdminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        }

        using var demoteAdmin = await secondAdminClient.PutAsJsonAsync($"/api/users/{firstAdminId}", new
        {
            displayName = "Integration Admin",
            email = "integration-admin@example.test",
            role = "ProjectManager"
        });
        Assert.Equal(HttpStatusCode.OK, demoteAdmin.StatusCode);
        using var staleAdminAccess = await adminClient.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, staleAdminAccess.StatusCode);
        using var staleAdminCreate = await adminClient.PostAsJsonAsync("/api/users", new
        {
            displayName = "Should Be Rejected",
            email = $"rejected-{Guid.NewGuid():N}@example.test",
            role = "Member",
            password = "rejected-password-123"
        });
        Assert.Equal(HttpStatusCode.Forbidden, staleAdminCreate.StatusCode);

        using var deleteMember = await secondAdminClient.DeleteAsync($"/api/users/{memberId}");
        Assert.Equal(HttpStatusCode.NoContent, deleteMember.StatusCode);
        using var lastAdminDemotion = await secondAdminClient.PutAsJsonAsync($"/api/users/{secondAdminId}", new
        {
            displayName = "Second Admin",
            email = secondAdmin.GetProperty("email").GetString(),
            role = "Member"
        });
        Assert.Equal(HttpStatusCode.Conflict, lastAdminDemotion.StatusCode);
        using var selfDelete = await secondAdminClient.DeleteAsync($"/api/users/{secondAdminId}");
        Assert.Equal(HttpStatusCode.Conflict, selfDelete.StatusCode);
    }

    [Fact]
    public async Task OnlyAdministratorsCanDeleteTasks()
    {
        using var isolatedFactory = new TestApplicationFactory();
        using var adminClient = isolatedFactory.CreateAuthenticatedClient();
        var adminId = await GetUserId(isolatedFactory, "integration-admin@example.test");
        using var projectResponse = await adminClient.PostAsJsonAsync("/api/projects", new
        {
            name = $"Delete authorization {Guid.NewGuid():N}",
            description = "Task delete authorization test",
            ownerUserId = adminId
        });
        Assert.Equal(HttpStatusCode.Created, projectResponse.StatusCode);
        var project = await projectResponse.Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        using var taskResponse = await adminClient.PostAsJsonAsync("/api/tasks", new
        {
            projectId,
            title = "Administrator-only deletion",
            description = (string?)null,
            status = "Todo",
            priority = "Medium",
            assigneeUserId = (Guid?)null,
            createdByUserId = adminId,
            dueAtUtc = (DateTime?)null
        });
        Assert.Equal(HttpStatusCode.Created, taskResponse.StatusCode);
        var task = await taskResponse.Content.ReadFromJsonAsync<JsonElement>();
        var taskId = task.GetProperty("id").GetGuid();

        using var memberClient = isolatedFactory.CreateClient();
        using var registration = await memberClient.PostAsJsonAsync("/api/auth/register", new
        {
            displayName = "Task Deleter",
            email = $"task-deleter-{Guid.NewGuid():N}@example.test",
            password = "task-deleter-password-123"
        });
        var memberToken = await registration.Content.ReadFromJsonAsync<JsonElement>();
        memberClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", memberToken.GetProperty("accessToken").GetString());
        using var forbiddenDelete = await memberClient.DeleteAsync($"/api/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenDelete.StatusCode);
        using var adminDelete = await adminClient.DeleteAsync($"/api/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.NoContent, adminDelete.StatusCode);
    }

    [Fact]
    public async Task BootstrapAdminRegistrationRequiresConfiguredCredentialsAndReturnsAdminSession()
    {
        using var registrationFactory = new TestApplicationFactory();
        using var client = registrationFactory.CreateClient();
        const string email = "integration-admin@example.test";
        const string password = "integration-admin-password-123";

        using var wrongEmail = await client.PostAsJsonAsync("/api/auth/bootstrap-admin", new
        {
            displayName = "Admin",
            email = "other@example.test",
            password
        });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongEmail.StatusCode);

        using var wrongPassword = await client.PostAsJsonAsync("/api/auth/bootstrap-admin", new
        {
            displayName = "Admin",
            email,
            password = "different-admin-password-123"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);

        using var registration = await client.PostAsJsonAsync("/api/auth/bootstrap-admin", new
        {
            displayName = "Registered Administrator",
            email,
            password,
            role = "Member"
        });
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
        Assert.Equal("no-store", registration.Headers.CacheControl?.ToString());
        var token = await registration.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Admin", token.GetProperty("user").GetProperty("role").GetString());

        using (var scope = registrationFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var admin = await db.Users.SingleAsync(user => user.Email == email);
            Assert.Equal("Registered Administrator", admin.DisplayName);
            Assert.Equal(TaskTracker.Api.Domain.UserRole.Admin, admin.Role);
            Assert.NotEqual(password, admin.PasswordHash);
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        using var authorized = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
    }

    [Fact]
    public async Task BootstrapCompletesExistingPasswordlessAccountWithoutReplacingHashedCredentials()
    {
        const string email = "integration-admin@example.test";
        const string password = "integration-admin-password-123";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var admin = await db.Users.SingleAsync(user => user.Email == email);
            admin.Role = TaskTracker.Api.Domain.UserRole.Member;
            admin.PasswordHash = null;
            await db.SaveChangesAsync();
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:BootstrapAdmin:Email"] = email,
            ["Authentication:BootstrapAdmin:Password"] = password
        }).Build();
        await BootstrapAdmin.InitializeAsync(factory.Services, configuration);

        string passwordHash;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var admin = await db.Users.SingleAsync(user => user.Email == email);
            Assert.Equal(TaskTracker.Api.Domain.UserRole.Admin, admin.Role);
            Assert.NotEqual(password, admin.PasswordHash);
            passwordHash = admin.PasswordHash!;
        }
        await BootstrapAdmin.InitializeAsync(factory.Services, configuration);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            Assert.Equal(passwordHash, (await db.Users.SingleAsync(user => user.Email == email)).PasswordHash);
        }
        using var anonymousClient = factory.CreateClient();
        using var login = await anonymousClient.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("no-store", login.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task LegacyDatabaseIsAdoptedByMigrationsWithoutLosingData()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TaskTrackerDbContext>().UseSqlite(connection).Options;
        var userId = Guid.NewGuid();
        await using (var legacyDb = new TaskTrackerDbContext(options))
        {
            await legacyDb.Database.EnsureCreatedAsync();
            legacyDb.Users.Add(new TaskTracker.Api.Domain.User
            {
                Id = userId,
                DisplayName = "Legacy user",
                Email = $"legacy-{userId:N}@example.test"
            });
            await legacyDb.SaveChangesAsync();
            await legacyDb.Database.ExecuteSqlRawAsync("ALTER TABLE Users DROP COLUMN PasswordHash;");
        }

        await using var migratedDb = new TaskTrackerDbContext(options);
        await TaskTrackerDatabaseInitializer.InitializeAsync(migratedDb);
        Assert.Equal("Legacy user", (await migratedDb.Users.SingleAsync(user => user.Id == userId)).DisplayName);
        Assert.Equal(2, (await migratedDb.Database.GetAppliedMigrationsAsync()).Count());
    }

    [Fact]
    public async Task DashboardAndHealthEndpointsAreAvailable()
    {
        using var webDashboard = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, webDashboard.StatusCode);
        Assert.Equal("text/html", webDashboard.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(webDashboard.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(webDashboard.Headers.GetValues("X-Frame-Options")));
        Assert.Contains("default-src 'self'", Assert.Single(webDashboard.Headers.GetValues("Content-Security-Policy")));
        var dashboardHtml = await webDashboard.Content.ReadAsStringAsync();
        Assert.Contains("Task Tracker", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("id=\"member-registration-form\"", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("id=\"admin-nav\"", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("id=\"page-admin\"", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("Зареєструватися", dashboardHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Реєстрація доступна лише", dashboardHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("обліковий запис адміністратора", dashboardHtml, StringComparison.OrdinalIgnoreCase);
        using var script = await _client.GetAsync("/app.js");
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Contains("no-cache", script.Headers.CacheControl?.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/api/auth/register", await script.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var styles = await _client.GetAsync("/dashboard.css");
        Assert.Equal(HttpStatusCode.OK, styles.StatusCode);
        using var adminStyles = await _client.GetAsync("/admin.css");
        Assert.Equal(HttpStatusCode.OK, adminStyles.StatusCode);
        using var swaggerUi = await _client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, swaggerUi.StatusCode);
        using var swaggerDocumentResponse = await _client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swaggerDocumentResponse.StatusCode);
        var swaggerDocument = await swaggerDocumentResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(swaggerDocument.GetProperty("paths").TryGetProperty("/api/tasks", out var taskPath));
        var taskGetParameters = taskPath.GetProperty("get").GetProperty("parameters");
        Assert.Contains(taskGetParameters.EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "sortBy");
        var uploadOperation = swaggerDocument.GetProperty("paths").GetProperty("/api/tasks/{taskItemId}/attachments").GetProperty("post");
        var uploadSchema = uploadOperation.GetProperty("requestBody").GetProperty("content").GetProperty("multipart/form-data").GetProperty("schema");
        Assert.Equal("binary", uploadSchema.GetProperty("properties").GetProperty("file").GetProperty("format").GetString());
        Assert.True(uploadOperation.GetProperty("responses").TryGetProperty("201", out _));
        Assert.True(taskPath.GetProperty("get").GetProperty("security").EnumerateArray().Any());
        var loginOperation = swaggerDocument.GetProperty("paths").GetProperty("/api/auth/login").GetProperty("post");
        Assert.False(loginOperation.TryGetProperty("security", out _));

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
        var contents = CreateJpegBytes("stage three attachment content");
        var attachment = await UploadFile(task.Id, user.Id, "../evidence.jpg", contents);

        Assert.Equal("evidence.jpg", attachment.FileName);
        Assert.Equal(contents.Length, attachment.SizeBytes);
        var storedFile = Path.Combine(factory.UploadDirectory, attachment.StorageKey);
        Assert.True(File.Exists(storedFile));
        using (var download = await _client.GetAsync($"/api/attachments/{attachment.Id}/file"))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal("evidence.jpg", download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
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
        var attachment = await UploadFile(task.Id, user.Id, "remove.jpg", CreateJpegBytes("remove me"));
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
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        multipart.Add(file, "file", "too-large.png");

        using var response = await _client.PostAsync($"/api/tasks/{task.Id}/attachments?uploadedByUserId={user.Id}", multipart);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UploadRejectsUnsupportedExtensionsAndMismatchedImageSignatures()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = await CreateUser($"manager-{suffix}@example.test", "ProjectManager");
        var project = await CreateProject(user.Id, $"Image validation {suffix}");
        var task = await CreateTask(project.Id, user.Id, $"Task {suffix}");

        using var unsupportedPdf = await PostRawFile(task.Id, user.Id, "document.pdf", "application/pdf", Encoding.UTF8.GetBytes("not an image"));
        Assert.Equal(HttpStatusCode.BadRequest, unsupportedPdf.StatusCode);
        using var unsupportedDocx = await PostRawFile(task.Id, user.Id, "document.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", Encoding.UTF8.GetBytes("not an image"));
        Assert.Equal(HttpStatusCode.BadRequest, unsupportedDocx.StatusCode);

        using var invalidSignature = await PostRawFile(task.Id, user.Id, "fake.jpg", "image/jpeg", Encoding.UTF8.GetBytes("not a JPEG"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidSignature.StatusCode);

        using var wrongMimeType = await PostRawFile(task.Id, user.Id, "fake.jpg", "image/png", CreateJpegBytes("wrong MIME"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongMimeType.StatusCode);

        using var validPng = await PostRawFile(task.Id, user.Id, "valid.png", "image/png", CreatePngBytes("valid PNG"));
        Assert.Equal(HttpStatusCode.Created, validPng.StatusCode);
    }

    [Fact]
    public async Task TasksCanBeSortedAndRejectUnsupportedSortFields()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = await CreateUser($"manager-{suffix}@example.test", "ProjectManager");
        var project = await CreateProject(user.Id, $"Sorting {suffix}");
        await CreateTask(project.Id, user.Id, "Alpha task");
        await CreateTask(project.Id, user.Id, "Zulu task");

        var descending = await _client.GetFromJsonAsync<TaskResponse[]>($"/api/tasks?projectId={project.Id}&sortBy=title&sortOrder=desc&take=1");
        Assert.Equal("Zulu task", Assert.Single(descending!).Title);
        using var invalidSort = await _client.GetAsync($"/api/tasks?projectId={project.Id}&sortBy=unknown");
        Assert.Equal(HttpStatusCode.BadRequest, invalidSort.StatusCode);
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
            role = "Member",
            password = "valid-password-123"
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
            role,
            password = "integration-user-password-123"
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UserResponse>())!;
    }

    private static async Task<Guid> GetUserId(TestApplicationFactory appFactory, string email)
    {
        using var scope = appFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
        return await db.Users.Where(user => user.Email == email).Select(user => user.Id).SingleAsync();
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
        using var response = await PostRawFile(taskId, userId, fileName, "image/jpeg", contents);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AttachmentResponse>())!;
    }

    private Task<HttpResponseMessage> PostRawFile(Guid taskId, Guid userId, string fileName, string contentType, byte[] contents)
    {
        var multipart = new MultipartFormDataContent();
        var file = new ByteArrayContent(contents);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        multipart.Add(file, "file", fileName);
        return _client.PostAsync($"/api/tasks/{taskId}/attachments?uploadedByUserId={userId}", multipart);
    }

    private static byte[] CreateJpegBytes(string contents) => [0xFF, 0xD8, 0xFF, .. Encoding.UTF8.GetBytes(contents)];
    private static byte[] CreatePngBytes(string contents) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.UTF8.GetBytes(contents)];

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

    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateClient();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
        var admin = db.Users.Single(user => user.Email == "integration-admin@example.test");
        var token = scope.ServiceProvider.GetRequiredService<JwtTokenService>().Create(admin);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_testDirectory);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={Path.Combine(_testDirectory, "tests.db")}",
            ["FileStorage:RootPath"] = Path.Combine(_testDirectory, "uploads"),
            ["FileStorage:MaxFileSizeBytes"] = "1024",
            ["Integrations:EnableOverdueScan"] = "false",
            ["Jwt:SigningKey"] = "test-only-signing-key-at-least-32-bytes-long",
            ["Authentication:BootstrapAdmin:Email"] = "integration-admin@example.test",
            ["Authentication:BootstrapAdmin:Password"] = "integration-admin-password-123"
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
