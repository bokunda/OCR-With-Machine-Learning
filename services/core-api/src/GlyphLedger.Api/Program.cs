using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.S3;
using GlyphLedger.Api.Auth;
using GlyphLedger.Api.Background;
using GlyphLedger.Api.Hubs;
using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Ai;
using GlyphLedger.Infrastructure.Auth;
using GlyphLedger.Infrastructure.Collaboration;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Seeding;
using GlyphLedger.Infrastructure.Storage;
using GlyphLedger.Infrastructure.Webhooks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

const long maxMultipartBatchBytes = 5 * FileSignatureValidator.MaxFileSizeBytes + 1_048_576; // 5 x 20 MB + 1 MB framing headroom
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = maxMultipartBatchBytes;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = maxMultipartBatchBytes;
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173", "http://localhost:3000", "http://localhost:8080"];

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddDbContext<SqliteGlyphLedgerDbContext>((sp, options) =>
    options.UseSqlite(sp.GetRequiredService<IConfiguration>()["Database:ConnectionString"] ?? "Data Source=glyphledger.db"));
builder.Services.AddDbContext<PostgresGlyphLedgerDbContext>((sp, options) =>
    options.UseNpgsql(sp.GetRequiredService<IConfiguration>()["Database:ConnectionString"]));
builder.Services.AddScoped<GlyphLedgerDbContext>(sp =>
    sp.GetRequiredService<IConfiguration>()["Database:Provider"]?.ToLowerInvariant() is "postgres" or "postgresql"
        ? sp.GetRequiredService<PostgresGlyphLedgerDbContext>()
        : sp.GetRequiredService<SqliteGlyphLedgerDbContext>());

builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.SectionName)
    .Validate(
        opts => !string.IsNullOrWhiteSpace(opts.SigningKey) && opts.SigningKey.Length >= 32,
        "Jwt:SigningKey must be configured with at least 32 characters.")
    .ValidateOnStart();

builder.Services.AddOptions<StorageOptions>()
    .BindConfiguration(StorageOptions.SectionName)
    .Validate(
        opts => opts.Provider != StorageProvider.S3 || opts.S3.IsComplete,
        "Storage:S3 needs Endpoint, Region, Bucket, AccessKey and SecretKey.")
    .ValidateOnStart()
    .Configure<IConfiguration, IHostEnvironment>((options, configuration, env) =>
    {
        var configuredStorageRoot = configuration["Storage:RootPath"] ?? "storage";
        options.RootPath = Path.IsPathRooted(configuredStorageRoot)
            ? configuredStorageRoot
            : Path.GetFullPath(Path.Combine(env.ContentRootPath, configuredStorageRoot));
    });

builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<ITokenService, JwtTokenService>();
builder.Services.AddScoped<SessionIssuer>();
builder.Services.AddSingleton<LocalFileStorageService>();
builder.Services.AddSingleton<IAmazonS3>(sp =>
    S3FileStorageService.CreateClient(sp.GetRequiredService<IOptions<StorageOptions>>().Value.S3));
builder.Services.AddSingleton<S3FileStorageService>();
builder.Services.AddSingleton<IFileStorageService>(sp =>
    sp.GetRequiredService<IOptions<StorageOptions>>().Value.Provider == StorageProvider.S3
        ? sp.GetRequiredService<S3FileStorageService>()
        : sp.GetRequiredService<LocalFileStorageService>());
builder.Services.AddScoped<LocalFilesToS3Mover>();
builder.Services.AddSingleton<IDocumentLockTracker, InMemoryDocumentLockTracker>();
builder.Services.AddSingleton<DocumentProcessingQueue>();
builder.Services.AddScoped<DocumentProcessor>();
builder.Services.AddScoped<DocumentTextService>();
builder.Services.AddScoped<DemoDataSeeder>();
builder.Services.AddHostedService<DocumentProcessingWorker>();
builder.Services.AddHostedService<DemoResetWorker>();
builder.Services.AddHostedService<ContentHashBackfillWorker>();
builder.Services.AddSingleton<WebhookSignal>();
builder.Services.AddHostedService<WebhookWorker>();
// Without loggers, because people put tokens into webhook addresses.
builder.Services.AddHttpClient<WebhookSender>(client => client.Timeout = WebhookSender.Timeout)
    .ConfigurePrimaryHttpMessageHandler(() => WebhookSender.CreateHandler())
    .RemoveAllLoggers();
builder.Services.AddRequestLimits();

// Behind nginx (and Caddy) every request comes from a private address; the visitor's own is in X-Forwarded-For.
// Reading stops at the first public address, so a visitor cannot dodge limits by sending the header themselves.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    options.ForwardLimit = null;
    foreach (var range in new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7" })
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(range));
    }
});

builder.Services.AddHttpClient<IAiEngineClient, AiEngineHttpClient>((sp, client) =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    var baseUrl = configuration["AiEngine:BaseUrl"] ?? "http://localhost:8000";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromMinutes(3);
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer()
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.Scheme, null);

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((options, jwtOptionsAccessor) =>
    {
        var jwtOptions = jwtOptionsAccessor.Value;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"].FirstOrDefault();
                var path = context.HttpContext.Request.Path;

                if (!string.IsNullOrEmpty(accessToken) &&
                    (path.StartsWithSegments("/hubs/documents") || path.StartsWithSegments("/api/documents")))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

var autoCreate = builder.Configuration.GetValue("Database:AutoCreate", true);
var seedEnabled = builder.Configuration.GetValue("DemoSeed:Enabled", true);
if (autoCreate || seedEnabled)
{
    using var scope = app.Services.CreateScope();
    if (autoCreate)
    {
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        await DatabaseInitializer.MigrateAsync(db, CancellationToken.None);
    }

    if (scope.ServiceProvider.GetRequiredService<IOptions<StorageOptions>>().Value.Provider == StorageProvider.S3)
    {
        await scope.ServiceProvider.GetRequiredService<LocalFilesToS3Mover>().MoveAsync(CancellationToken.None);
    }

    if (seedEnabled)
    {
        var seeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
        await seeder.SeedAsync(CancellationToken.None);
    }
}

app.UseForwardedHeaders();
app.UseRouting();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
// After authorization, which is where API keys are recognized: limits count per account.
app.UseRateLimiter();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapControllers();
app.MapHub<DocumentLockHub>("/hubs/documents");

app.Run();

public partial class Program { }
