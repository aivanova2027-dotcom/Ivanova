using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Api.Api;
using TaskTracker.Api.Data;
using TaskTracker.Api.Integrations;
using TaskTracker.Api.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
    options.SwaggerDoc("v1", new Microsoft.OpenApi.OpenApiInfo { Title = "TaskTracker API", Version = "v1" }));
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient<IWebhookPublisher, WebhookPublisher>();
builder.Services.AddSingleton<NotificationStore>();
builder.Services.AddHostedService<OverdueTaskBackgroundService>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
var maxFileSize = builder.Configuration.GetValue<long>("FileStorage:MaxFileSizeBytes", 10 * 1024 * 1024);
if (maxFileSize <= 0) throw new InvalidOperationException("FileStorage:MaxFileSizeBytes must be greater than zero.");
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxFileSize + 64 * 1024);
builder.Services.AddDbContext<TaskTrackerDbContext>(options =>
    options.UseSqlite(
        builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.")));
builder.Services.AddSingleton<IAttachmentFileStorage, LocalAttachmentFileStorage>();

var app = builder.Build();

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "TaskTracker API v1"));
}
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
    await TaskTrackerDatabaseInitializer.InitializeAsync(db);
}

app.MapTaskTrackerApi();
app.MapGet("/api/health", () => Results.Ok(new
{
    name = "TaskTracker API",
    status = "Running",
    api = "/api"
})).WithTags("System").WithSummary("Check API health and availability.");

app.Run();

public partial class Program;
