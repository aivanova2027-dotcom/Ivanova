using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using TaskTracker.Api.Api;
using TaskTracker.Api.Data;
using TaskTracker.Api.Domain;

namespace TaskTracker.Api.Auth;

public sealed record JwtSettings(string Issuer, string Audience, string SigningKey, int LifetimeMinutes)
{
    public static JwtSettings Load(IConfiguration configuration)
    {
        var issuer = configuration["Jwt:Issuer"];
        var audience = configuration["Jwt:Audience"];
        var signingKey = configuration["Jwt:SigningKey"];
        var lifetimeMinutes = configuration.GetValue("Jwt:LifetimeMinutes", 60);

        if (string.IsNullOrWhiteSpace(issuer)) throw new InvalidOperationException("Configuration 'Jwt:Issuer' is required.");
        if (string.IsNullOrWhiteSpace(audience)) throw new InvalidOperationException("Configuration 'Jwt:Audience' is required.");
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Configuration 'Jwt:SigningKey' must contain at least 32 UTF-8 bytes.");
        if (lifetimeMinutes is < 1 or > 1440) throw new InvalidOperationException("Configuration 'Jwt:LifetimeMinutes' must be between 1 and 1440.");

        return new JwtSettings(issuer, audience, signingKey, lifetimeMinutes);
    }
}

public sealed record AuthenticationTokenResponse(string AccessToken, string TokenType, DateTime ExpiresAtUtc, UserResponse User);
public sealed record AuthenticationRequest(string? Email, string? Password);
public sealed record RegistrationRequest(string? DisplayName, string? Email, string? Password);

public sealed class JwtTokenService(JwtSettings settings)
{
    public AuthenticationTokenResponse Create(User user)
    {
        var expiresAtUtc = DateTime.UtcNow.AddMinutes(settings.LifetimeMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(ClaimTypes.Role, user.Role.ToString())
        };
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SigningKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(settings.Issuer, settings.Audience, claims, expires: expiresAtUtc, signingCredentials: credentials);
        var serializedToken = new JwtSecurityTokenHandler().WriteToken(token);
        return new AuthenticationTokenResponse(serializedToken, "Bearer", expiresAtUtc,
            new UserResponse(user.Id, user.DisplayName, user.Email, user.Role, user.CreatedAtUtc));
    }
}

public sealed class BearerAuthorizationOperationFilter : Swashbuckle.AspNetCore.SwaggerGen.IOperationFilter
{
    public void Apply(Microsoft.OpenApi.OpenApiOperation operation, Swashbuckle.AspNetCore.SwaggerGen.OperationFilterContext context)
    {
        var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any()) return;

        operation.Security ??= [];
        operation.Security.Add(new Microsoft.OpenApi.OpenApiSecurityRequirement
        {
            [new Microsoft.OpenApi.OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
        });
    }
}

public static class AuthenticationEndpoints
{
    public static void MapAuthenticationEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").AllowAnonymous().WithTags("Authentication");
        auth.MapPost("/register", Register)
            .RequireRateLimiting("auth-register")
            .WithSummary("Register a new Member account and return a JWT access token.")
            .Produces<AuthenticationTokenResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);
        auth.MapPost("/bootstrap-admin", RegisterBootstrapAdmin)
            .RequireRateLimiting("auth-register")
            .WithSummary("Register or complete the configured bootstrap administrator account.")
            .Produces<AuthenticationTokenResponse>()
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);
        auth.MapPost("/login", Login)
            .RequireRateLimiting("auth-login")
            .WithSummary("Authenticate with email and password and return a JWT access token.")
            .Produces<AuthenticationTokenResponse>()
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> Register(RegistrationRequest request, TaskTrackerDbContext db,
        IPasswordHasher<User> passwordHasher, JwtTokenService tokenService, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 120)
            return Invalid("displayName", "Display name is required and must be at most 120 characters.");
        if (!ValidEmail(request.Email)) return Invalid("email", "A valid email address of at most 320 characters is required.");
        if (!ValidPassword(request.Password)) return Invalid("password", "Password must be between 12 and 128 characters.");

        var email = request.Email!.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(user => user.Email == email, ct))
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "An account with this email already exists.");

        var user = new User { DisplayName = request.DisplayName!.Trim(), Email = email, Role = UserRole.Member };
        user.PasswordHash = passwordHasher.HashPassword(user, request.Password!);
        db.Users.Add(user);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException exception)
        {
            loggerFactory.CreateLogger(nameof(AuthenticationEndpoints)).LogWarning(exception, "Registration was rejected by a database constraint.");
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "An account with this email already exists.");
        }

        return Results.Created($"/api/users/{user.Id}", tokenService.Create(user));
    }

    private static async Task<IResult> RegisterBootstrapAdmin(RegistrationRequest request, IConfiguration configuration,
        TaskTrackerDbContext db, IPasswordHasher<User> passwordHasher, JwtTokenService tokenService,
        ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 120)
            return Invalid("displayName", "Display name is required and must be at most 120 characters.");
        if (!ValidEmail(request.Email)) return Invalid("email", "A valid email address of at most 320 characters is required.");
        if (!ValidPassword(request.Password)) return Invalid("password", "Password must be between 12 and 128 characters.");

        var configuredEmail = configuration["Authentication:BootstrapAdmin:Email"];
        var configuredPassword = configuration["Authentication:BootstrapAdmin:Password"];
        var emailMatches = configuredEmail is not null &&
            string.Equals(request.Email!.Trim(), configuredEmail.Trim(), StringComparison.OrdinalIgnoreCase);
        var passwordMatches = configuredPassword is { Length: >= 12 and <= 128 } &&
            CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(request.Password!)),
                SHA256.HashData(Encoding.UTF8.GetBytes(configuredPassword)));
        if (string.IsNullOrWhiteSpace(configuredEmail) || configuredPassword is not { Length: >= 12 and <= 128 } ||
            !(emailMatches & passwordMatches))
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "The administrator registration credentials are invalid.");

        var email = configuredEmail.Trim().ToLowerInvariant();
        var admin = await db.Users.SingleOrDefaultAsync(user => user.Email == email, ct);
        if (admin is null)
        {
            admin = new User { DisplayName = request.DisplayName.Trim(), Email = email, Role = UserRole.Admin };
            admin.PasswordHash = passwordHasher.HashPassword(admin, request.Password);
            db.Users.Add(admin);
        }
        else
        {
            if (admin.PasswordHash is not null &&
                passwordHasher.VerifyHashedPassword(admin, admin.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "This administrator account already has a different password. Sign in or contact the server administrator.");

            admin.DisplayName = request.DisplayName.Trim();
            admin.Role = UserRole.Admin;
            admin.PasswordHash ??= passwordHasher.HashPassword(admin, request.Password);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException exception)
        {
            loggerFactory.CreateLogger(nameof(AuthenticationEndpoints)).LogWarning(exception, "Bootstrap administrator registration was rejected by a database constraint.");
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "The administrator account could not be created because the email is already in use.");
        }

        return Results.Ok(tokenService.Create(admin));
    }

    private static async Task<IResult> Login(AuthenticationRequest request, TaskTrackerDbContext db,
        IPasswordHasher<User> passwordHasher, JwtTokenService tokenService, CancellationToken ct)
    {
        if (!ValidEmail(request.Email) || string.IsNullOrEmpty(request.Password))
            return Invalid("credentials", "A valid email and password are required.");

        var email = request.Email!.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(candidate => candidate.Email == email, ct);
        if (user?.PasswordHash is null || passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "Email or password is incorrect.");

        return Results.Ok(tokenService.Create(user));
    }

    private static bool ValidEmail(string? value)
    {
        if (value is null || value.Length > 320 || !System.Net.Mail.MailAddress.TryCreate(value.Trim(), out var address)) return false;
        return string.Equals(address.Address, value.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidPassword(string? value) => value is { Length: >= 12 and <= 128 };

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

public static class BootstrapAdmin
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration configuration, CancellationToken ct = default)
    {
        var emailValue = configuration["Authentication:BootstrapAdmin:Email"];
        var password = configuration["Authentication:BootstrapAdmin:Password"];
        if (string.IsNullOrWhiteSpace(emailValue) && string.IsNullOrWhiteSpace(password)) return;
        if (string.IsNullOrWhiteSpace(emailValue) || password is not { Length: >= 12 and <= 128 })
            throw new InvalidOperationException("Configure both Authentication:BootstrapAdmin:Email and a 12-128 character Authentication:BootstrapAdmin:Password.");
        if (!System.Net.Mail.MailAddress.TryCreate(emailValue.Trim(), out var parsedAddress) ||
            !string.Equals(parsedAddress.Address, emailValue.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Authentication:BootstrapAdmin:Email must be a valid email address.");

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var email = emailValue.Trim().ToLowerInvariant();
        var admin = await db.Users.SingleOrDefaultAsync(user => user.Email == email, ct);
        if (admin is not null)
        {
            if (admin.PasswordHash is not null) return;
            admin.Role = UserRole.Admin;
            admin.PasswordHash = hasher.HashPassword(admin, password);
            await db.SaveChangesAsync(ct);
            return;
        }

        admin = new User { DisplayName = "TaskTracker Administrator", Email = email, Role = UserRole.Admin };
        admin.PasswordHash = hasher.HashPassword(admin, password);
        db.Users.Add(admin);
        await db.SaveChangesAsync(ct);
    }
}
