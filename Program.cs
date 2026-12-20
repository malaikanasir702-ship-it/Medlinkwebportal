using MedLinkPortal.Models;
using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Middleware;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Stripe;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Net;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.ResponseCompression;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// ── Sentry Error Monitoring ───────────────────────────────────────────────
var sentryDsn = Environment.GetEnvironmentVariable("SENTRY_DSN")
             ?? builder.Configuration["Sentry:Dsn"];
if (!string.IsNullOrWhiteSpace(sentryDsn) && sentryDsn != "YOUR_SENTRY_DSN")
{
    builder.WebHost.UseSentry(options =>
    {
        options.Dsn = sentryDsn;
        options.Debug = false;
        options.TracesSampleRate = 0.1;
        options.SendDefaultPii = false;
        options.Environment = builder.Environment.EnvironmentName;
        options.AttachStacktrace = true;
    });
}

// QuestPDF License Configuration
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

// Add services to the container.
builder.Services.AddControllersWithViews()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
    });
builder.Services.AddRazorPages();

var redisConnection = Environment.GetEnvironmentVariable("REDIS_CONNECTION_STRING")
                   ?? builder.Configuration["Redis:ConnectionString"];
var hasRedis = !string.IsNullOrWhiteSpace(redisConnection) && redisConnection != "YOUR_REDIS_CONNECTION_STRING";

var signalRBuilder = builder.Services.AddSignalR();
if (hasRedis)
{
    signalRBuilder.AddStackExchangeRedis(redisConnection!, options =>
    {
        options.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("MedLinkPortal");
    });
}

builder.Services.AddHealthChecks();
builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();

// ── Rate Limiting (built-in .NET 10) ─────────────────────────────────────
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429; // Too Many Requests

    // Global default: 100 requests/min per IP for all endpoints
    options.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(ip, _ =>
            new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                QueueLimit = 5,
            });
    });

    // Auth endpoints (login/register) — strict: 10 attempts/min per IP
    options.AddFixedWindowLimiter("auth", config =>
    {
        config.PermitLimit = 10;
        config.Window = TimeSpan.FromMinutes(1);
        config.QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst;
        config.QueueLimit = 0;
    });

    // AI endpoints (Groq vision/chat calls) — 5/min per IP
    options.AddFixedWindowLimiter("ai", config =>
    {
        config.PermitLimit = 5;
        config.Window = TimeSpan.FromMinutes(1);
        config.QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst;
        config.QueueLimit = 0;
    });
});
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "image/svg+xml",
        "application/wasm"
    });
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});
builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});
builder.Services.AddResponseCaching();

// CORS for Mobile App
builder.Services.AddCors(options =>
{
    options.AddPolicy("MobilePolicy", policy =>
    {
        // Allow Railway production domain and any configured frontend origins.
        // Set CORS_ALLOWED_ORIGINS env var on Railway (comma-separated) to override.
        var allowedOrigins = (
            Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS")
            ?? builder.Configuration["Cors:AllowedOrigins"]
            ?? ""
        )
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
        else if (builder.Environment.IsDevelopment())
        {
            // Fallback for local dev only
            policy.AllowAnyOrigin()
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
        else
        {
            // In production without CORS_ALLOWED_ORIGINS, deny cross-origin browser requests
            // (Native mobile apps do not use browser CORS)
            policy.WithOrigins(Array.Empty<string>());
        }
    });
});

// Database Context
// Railway injects DATABASE_URL as a full Postgres connection string.
// Supabase direct connection string is in appsettings.json as fallback.
var connectionString = Environment.GetEnvironmentVariable("DATABASE_URL")
                    ?? builder.Configuration.GetConnectionString("DefaultConnection");

// Npgsql requires key=value format; Railway provides postgres:// URI — convert if needed
if (!string.IsNullOrEmpty(connectionString) && connectionString.StartsWith("postgres"))
{
    var uri = new Uri(connectionString);
    var userInfo = uri.UserInfo.Split(':');
    connectionString = $"Host={uri.Host};Port={uri.Port};Database={uri.AbsolutePath.TrimStart('/')};Username={userInfo[0]};Password={Uri.UnescapeDataString(userInfo[1])};SSL Mode=Require;Trust Server Certificate=true;Pooling=true;Minimum Pool Size=2;Maximum Pool Size=20;Connection Idle Lifetime=300";
}

builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString)
           .ConfigureWarnings(warnings => warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

// Register the regular DbContext for scoped use (controllers, services)
builder.Services.AddScoped<ApplicationDbContext>(sp =>
    sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());

// Identity Configuration
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequiredLength = 6;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.SignIn.RequireConfirmedAccount = false;
    options.SignIn.RequireConfirmedEmail = false;
    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders()
.AddTokenProvider<MedLinkPortal.Services.CustomTotpTokenProvider>("TOTP")
.AddDefaultUI();

builder.Services.AddAuthentication(options =>
{
    // Default schemes are set by Identity, so we only add JwtBearer for API use.
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "MedLinkPortal",
        ValidAudience = builder.Configuration["Jwt:Audience"] ?? "MedLinkPortalUsers",
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
            Environment.GetEnvironmentVariable("JWT_SECRET")
            ?? builder.Configuration["Jwt:Secret"]
            ?? throw new InvalidOperationException("JWT Secret is not configured."))),
        ClockSkew = TimeSpan.Zero
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && (path.Value.Contains("Hub")))
            {
                context.Token = accessToken;
            }
            return Task.CompletedTask;
        }
    };
});

// Google OAuth — only add if credentials are configured (Railway env vars or appsettings)
var googleClientId     = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID")
                      ?? builder.Configuration["Authentication:Google:ClientId"];
var googleClientSecret = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET")
                      ?? builder.Configuration["Authentication:Google:ClientSecret"];

if (!string.IsNullOrWhiteSpace(googleClientId)
    && !string.IsNullOrWhiteSpace(googleClientSecret)
    && googleClientId != "YOUR_GOOGLE_CLIENT_ID")
{
    builder.Services.AddAuthentication()
        .AddGoogle(options =>
        {
            options.ClientId     = googleClientId;
            options.ClientSecret = googleClientSecret;
        });
}

// Email Configuration
builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection("EmailSettings"));
builder.Services.AddTransient<IEmailSender, EmailSender>();
builder.Services.AddSingleton<MedLinkPortal.Services.IEncryptionService, MedLinkPortal.Services.AesEncryptionService>();

// Gemini AI Service
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("GeminiAI", client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
    client.DefaultRequestHeaders.AcceptEncoding.Clear();
    client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("identity");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("MedLinkPortal/1.0");
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AutomaticDecompression = DecompressionMethods.None
});
// MedLinkAI (FastAPI → Ollama): LLM responses can be slow; use a generous but bounded timeout.
builder.Services.AddHttpClient("MedLinkAI", client =>
{
    client.Timeout = TimeSpan.FromMinutes(10);
});
builder.Services.AddScoped<MedLinkPortal.Services.IAiChatService, MedLinkPortal.Services.AiChatService>();
builder.Services.AddScoped<MedLinkPortal.Services.INotificationService, MedLinkPortal.Services.NotificationService>();
builder.Services.AddScoped<MedLinkPortal.Services.INeuralReportService, MedLinkPortal.Services.NeuralReportService>();
builder.Services.AddScoped<MedLinkPortal.Services.GeofenceService>();
builder.Services.AddScoped<MedLinkPortal.Services.GoogleDirectionsService>();
builder.Services.AddScoped<MedLinkPortal.Services.TrackingAuditService>();
builder.Services.AddScoped<MedLinkPortal.Services.ICloudinaryService, MedLinkPortal.Services.CloudinaryService>();
builder.Services.AddSingleton<MedLinkPortal.Services.AgoraTokenService>();
builder.Services.AddSingleton<MedLinkPortal.Services.IMessageValidationService, MedLinkPortal.Services.MessageValidationService>();
builder.Services.AddScoped<MedLinkPortal.Services.IAdminGovernanceService, MedLinkPortal.Services.AdminGovernanceService>();
builder.Services.AddScoped<MedLinkPortal.Services.TotpService>();
builder.Services.AddScoped<MedLinkPortal.Services.PlatformSettingsService>();
builder.Services.AddScoped<MedLinkPortal.Services.CompanySurveillanceService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<MedLinkPortal.Services.SupportAuditService>();
builder.Services.AddScoped<MedLinkPortal.Services.SupportAlertService>();
builder.Services.AddScoped<MedLinkPortal.Services.SupportSLAService>();
builder.Services.AddScoped<MedLinkPortal.Services.SupportTicketService>();
builder.Services.AddScoped<MedLinkPortal.Services.SupportReportService>();
builder.Services.AddHostedService<MedLinkPortal.BackgroundServices.SupportSlaMonitorService>();
builder.Services.AddHostedService<MedLinkPortal.BackgroundServices.NotificationBackgroundService>();
builder.Services.AddHostedService<MedLinkPortal.Services.TriageEscalationService>();

// ── Enterprise AI Layer Services (Phases 1-7) ─────────────────────────────
// Phase 1: Document Ingestion
builder.Services.AddScoped<MedLinkPortal.Services.IDocumentIngestionService, MedLinkPortal.Services.DocumentIngestionService>();
builder.Services.AddHostedService<MedLinkPortal.BackgroundServices.DocumentProcessingBackgroundService>();

// Phase 2: Medical Classification
builder.Services.AddScoped<MedLinkPortal.Services.IMedicalClassificationService, MedLinkPortal.Services.MedicalClassificationService>();

// Phase 3: Physician Credentialing
builder.Services.AddScoped<MedLinkPortal.Services.ICredentialingService, MedLinkPortal.Services.CredentialingService>();

// Phase 4: AI Matching Engine
builder.Services.AddScoped<MedLinkPortal.Services.IMatchingEngineService, MedLinkPortal.Services.MatchingEngineService>();

// Phase 5: Analytics
builder.Services.AddScoped<MedLinkPortal.Services.IAnalyticsAggregatorService, MedLinkPortal.Services.AnalyticsAggregatorService>();

// Phase 6: Knowledge Graph + Anonymization
builder.Services.AddScoped<MedLinkPortal.Services.IKnowledgeGraphService, MedLinkPortal.Services.KnowledgeGraphService>();
builder.Services.AddScoped<MedLinkPortal.Services.IAnonymizationService, MedLinkPortal.Services.AnonymizationService>();

// Phase 7: Privacy / Governance / Integration
builder.Services.AddScoped<MedLinkPortal.Services.IDeIdentificationService, MedLinkPortal.Services.DeIdentificationService>();
builder.Services.AddScoped<MedLinkPortal.Services.IDataGovernanceService, MedLinkPortal.Services.DataGovernanceService>();
builder.Services.AddScoped<MedLinkPortal.Services.IFhirAdapterService, MedLinkPortal.Services.FhirAdapterService>();


// Session & Distributed Cache
if (hasRedis)
{
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redisConnection;
        options.InstanceName = "MedLinkPortal:";
    });
}
else
{
    builder.Services.AddDistributedMemoryCache();
}
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

// Stripe Configuration
StripeConfiguration.ApiKey = Environment.GetEnvironmentVariable("STRIPE_SECRET_KEY")
                           ?? builder.Configuration["Stripe:SecretKey"];

// Firebase Admin SDK Initialization
var firebaseJson = Environment.GetEnvironmentVariable("FIREBASE_SERVICE_ACCOUNT");
if (!string.IsNullOrEmpty(firebaseJson))
{
    FirebaseApp.Create(new AppOptions()
    {
        Credential = GoogleCredential.FromJson(firebaseJson)
    });
}
else if (System.IO.File.Exists(Path.Combine(builder.Environment.ContentRootPath, "firebase-service-account.json")))
{
    FirebaseApp.Create(new AppOptions()
    {
        Credential = GoogleCredential.FromFile(
            Path.Combine(builder.Environment.ContentRootPath, "firebase-service-account.json"))
    });
}

var app = builder.Build();

// Forwarded Headers (Required for Railway / reverse proxies so HTTPS scheme is detected properly)
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
};
forwardedHeadersOptions.KnownNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Render premium 404 / status code pages for web routes (keep /api/* JSON/status untouched)
app.UseWhen(
    ctx => !ctx.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePagesWithReExecute("/Home/StatusCode", "?code={0}")
);

// Global JSON exception handler for all API routes (prevents raw 500 HTML on crashes)
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (Exception ex)
    {
        var logger = context.RequestServices.GetService<ILogger<Program>>();
        logger?.LogError(ex, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);

        if (!context.Response.HasStarted && context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = 500;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new
            {
                success = false,
                message = "An unexpected error occurred. Please try again.",
                error = app.Environment.IsDevelopment() ? ex.Message : null
            });
        }
        else if (!context.Response.HasStarted)
        {
            throw; // Let the MVC exception handler deal with non-API routes
        }
    }
});

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseResponseCompression();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        var headers = context.Context.Response.Headers;
        headers.CacheControl = app.Environment.IsDevelopment()
            ? "no-cache"
            : "public,max-age=31536000,immutable";
    }
});
app.UseRouting();
app.UseResponseCaching();
app.UseCors("MobilePolicy");

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// ── Block direct /Admin URL access — return 404 to hide admin existence ───
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    // Block anyone hitting /Admin or /Admin/... directly without being authenticated as Admin
    if (path.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase))
    {
        var user = context.User;
        if (!user.Identity!.IsAuthenticated || !user.IsInRole("Admin"))
        {
            // Return neutral 404 — do NOT redirect to login, do NOT mention admin
            context.Response.StatusCode = 404;
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync("<!DOCTYPE html><html><head><title>404 - Page Not Found</title><style>body{font-family:sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;background:#f8fafc}div{text-align:center;color:#64748b}.code{font-size:6rem;font-weight:800;color:#e2e8f0;line-height:1}.msg{font-size:1.1rem;margin-top:1rem}</style></head><body><div><div class=\"code\">404</div><div class=\"msg\">Page not found</div><div style=\"margin-top:1.5rem\"><a href=\"/\" style=\"color:#3b82f6;text-decoration:none;font-size:.9rem\">← Go home</a></div></div></body></html>");
            return;
        }
    }
    await next(context);
});

// ── Dynamic Company Maintenance Mode & Feature Kill Switches ─────────────
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    if (!path.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase) &&
        !path.StartsWith("/Identity", StringComparison.OrdinalIgnoreCase) &&
        !path.StartsWith("/AdminGate", StringComparison.OrdinalIgnoreCase) &&
        !path.StartsWith("/health", StringComparison.OrdinalIgnoreCase) &&
        !path.Contains("."))
    {
        var settingsService = context.RequestServices.GetRequiredService<MedLinkPortal.Services.PlatformSettingsService>();
        var ps = await settingsService.GetAsync();
        if (ps.MaintenanceMode && !(context.User?.IsInRole("Admin") ?? false))
        {
            context.Response.StatusCode = 503;
            context.Response.ContentType = "text/html; charset=utf-8";
            var msg = System.Net.WebUtility.HtmlEncode(ps.MaintenanceMessage ?? "MedLink is undergoing scheduled maintenance.");
            await context.Response.WriteAsync($"<!DOCTYPE html><html><head><title>Maintenance</title><style>body{{font-family:sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;background:#0f172a;color:#f8fafc}}.box{{max-width:480px;text-align:center;padding:2rem}}h1{{font-size:1.75rem;margin-bottom:.75rem}}p{{color:#94a3b8;line-height:1.6}}</style></head><body><div class='box'><h1>Scheduled Maintenance</h1><p>{msg}</p></div></body></html>");
            return;
        }
        if ((!ps.AiDoctorEnabled && (path.Contains("/AiDoctor", StringComparison.OrdinalIgnoreCase) || path.Contains("/AiConsultant", StringComparison.OrdinalIgnoreCase))) ||
            (!ps.VideoConsultationsEnabled && path.Contains("/Agora", StringComparison.OrdinalIgnoreCase)) ||
            (!ps.PharmacyCheckoutEnabled && path.Contains("/Pharmacy/Checkout", StringComparison.OrdinalIgnoreCase)) ||
            (!ps.LabBookingsEnabled && path.Contains("/LabDiagnostics/Book", StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = 503;
            await context.Response.WriteAsync("This service is temporarily disabled by platform administration.");
            return;
        }
    }
    await next(context);
});

app.UseDataGovernance(); // Phase 7: Log access to sensitive endpoints
app.UseSessionTracking();
app.UseSession();


app.MapControllers();
app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Home}/{action=Index}/{id?}");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapRazorPages()
   .RequireRateLimiting("auth"); // Login/Register brute force protection

// ── Health check — verifies DB connectivity before Railway marks instance ready ──
app.MapGet("/health", async (ApplicationDbContext dbContext, CancellationToken ct) =>
{
    try
    {
        var canConnect = await dbContext.Database.CanConnectAsync(ct);
        if (!canConnect)
        {
            return Results.Json(new { status = "unhealthy", database = "unreachable", timestamp = DateTime.UtcNow }, statusCode: 503);
        }
        return Results.Ok(new { status = "healthy", database = "connected", timestamp = DateTime.UtcNow });
    }
    catch (Exception)
    {
        return Results.Json(new { status = "unhealthy", database = "error", timestamp = DateTime.UtcNow }, statusCode: 503);
    }
});

app.MapHub<MedLinkPortal.Hubs.ConsultationHub>("/consultationHub");
app.MapHub<MedLinkPortal.Hubs.ChatHub>("/chatHub");
app.MapHub<MedLinkPortal.Hubs.NotificationHub>("/notificationHub");
app.MapHub<MedLinkPortal.Hubs.TrackingHub>("/trackingHub");
app.MapHub<MedLinkPortal.Hubs.SupportHub>("/supportHub");

// Seed Roles and Optional Initial Users
using (var scope = app.Services.CreateScope())
{
    try
    {
        // Ensure Database Schema is up to date
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        dbContext.Database.Migrate();
        await MedLinkPortal.Services.SupportSchemaInitializer.EnsureSupportSchemaAsync(dbContext);

        // Auto-add 2FA columns if not present
        dbContext.Database.ExecuteSqlRaw(@"
            ALTER TABLE ""AspNetUsers""
                ADD COLUMN IF NOT EXISTS ""TwoFactorSecretKey""     TEXT,
                ADD COLUMN IF NOT EXISTS ""TwoFactorSetupComplete""  BOOLEAN NOT NULL DEFAULT FALSE,
                ADD COLUMN IF NOT EXISTS ""TwoFactorRecoveryCodes""  TEXT;
        ");

        // Auto-create AdminRouteKeys table if it doesn't exist (no EF migration needed)
        dbContext.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS ""AdminRouteKeys"" (
                ""Id""            SERIAL PRIMARY KEY,
                ""Key""           VARCHAR(64) NOT NULL,
                ""CreatedAt""     TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
                ""LastRotatedAt"" TIMESTAMP WITHOUT TIME ZONE
            );
        ");

        // ── AdminGate Startup Log ──────────────────────────────────────────────
        // On first boot, auto-generate key and log it so admin can retrieve their secret URL.
        // Also log a passcode hash if ADMIN_GATE_PASSCODE env var is set (one-time setup).
        try
        {
            var existingKey = dbContext.AdminRouteKeys.FirstOrDefault(k => k.Id == 1);
            if (existingKey == null)
            {
                var newKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
                dbContext.AdminRouteKeys.Add(new AdminRouteKey { Id = 1, Key = newKey, CreatedAt = DateTime.UtcNow });
                dbContext.SaveChanges();
                var startupLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
                startupLogger.LogWarning("╔══════════════════════════════════════════════════════╗");
                startupLogger.LogWarning("║  ADMIN GATE — SECRET URL KEY GENERATED               ║");
                startupLogger.LogWarning("║  Key: {Key}", newKey);
                startupLogger.LogWarning("║  URL: /sysgate/{Key}", newKey);
                startupLogger.LogWarning("╚══════════════════════════════════════════════════════╝");
            }
            else
            {
                var startupLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
                startupLogger.LogInformation("[AdminGate] Active key loaded. URL: /sysgate/{Key}", existingKey.Key);
            }

            // If ADMIN_GATE_PASSCODE env var is set, generate and log the hash (one-time setup helper)
            var plainPasscode = Environment.GetEnvironmentVariable("ADMIN_GATE_PASSCODE");
            if (!string.IsNullOrEmpty(plainPasscode))
            {
                var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
                var hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(plainPasscode, salt, 310_000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
                var hashStr = $"310000:{Convert.ToHexString(salt)}:{Convert.ToHexString(hash)}";
                var startupLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
                startupLogger.LogWarning("╔══════════════════════════════════════════════════════╗");
                startupLogger.LogWarning("║  ADMIN GATE — PASSCODE HASH GENERATED                ║");
                startupLogger.LogWarning("║  Set Railway var: ADMIN_PASSCODE_HASH={Hash}", hashStr);
                startupLogger.LogWarning("║  Then REMOVE ADMIN_GATE_PASSCODE variable!            ║");
                startupLogger.LogWarning("╚══════════════════════════════════════════════════════╝");
            }
        }
        catch (Exception ex)
        {
            var startupLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
            startupLogger.LogError(ex, "[AdminGate] Startup key check failed.");
        }

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        // Create roles if they don't exist (idempotent)
        string[] roleNames = { "Admin", "Doctor", "Patient", "Pharmacist", "LabAdmin", "Rider", "SupportAgent" };

        foreach (var roleName in roleNames)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                await roleManager.CreateAsync(new IdentityRole(roleName));
            }
        }

        // Only seed default accounts in Development OR when ENABLE_INITIAL_SEED=true is explicitly set.
        // Existing accounts already in the database remain untouched and continue to work normally.
        var enableInitialSeed = app.Environment.IsDevelopment()
            || string.Equals(Environment.GetEnvironmentVariable("ENABLE_INITIAL_SEED"), "true", StringComparison.OrdinalIgnoreCase);

        if (enableInitialSeed)
        {
            var seedUsers = new (string Email, string? Password, string Role, string FirstName, string LastName, string Phone, string? Specialist)[]
            {
                ("admin@medlink.com",      Environment.GetEnvironmentVariable("SEED_ADMIN_PASSWORD")      ?? (app.Environment.IsDevelopment() ? "Admin@123" : null),      "Admin",      "Admin", "User",       "+1234567890", null),
                ("labadmin@medlink.com",   Environment.GetEnvironmentVariable("SEED_LABADMIN_PASSWORD")   ?? (app.Environment.IsDevelopment() ? "LabAdmin@123" : null),   "LabAdmin",   "Lab",   "Manager",    "+1122334466", null),
                ("doctor@medlink.com",     Environment.GetEnvironmentVariable("SEED_DOCTOR_PASSWORD")     ?? (app.Environment.IsDevelopment() ? "Doctor@123" : null),     "Doctor",     "Doctor","Who",        "+1987654321", "General Practitioner"),
                ("pharmacist@medlink.com", Environment.GetEnvironmentVariable("SEED_PHARMACIST_PASSWORD") ?? (app.Environment.IsDevelopment() ? "Pharmacist@123" : null), "Pharmacist", "Main",  "Pharmacist", "+1122334455", null),
            };

            foreach (var u in seedUsers)
            {
                if (string.IsNullOrWhiteSpace(u.Password)) continue;
                if (await userManager.FindByEmailAsync(u.Email) == null)
                {
                    var user = new ApplicationUser
                    {
                        UserName = u.Email,
                        Email = u.Email,
                        FirstName = u.FirstName,
                        LastName = u.LastName,
                        EmailConfirmed = true,
                        PhoneNumber = u.Phone,
                        Specialist = u.Specialist,
                        IsAvailable = u.Role == "Doctor"
                    };
                    var result = await userManager.CreateAsync(user, u.Password);
                    if (result.Succeeded) await userManager.AddToRoleAsync(user, u.Role);
                }
            }
        }

        // Seed Medicines (only if table is empty)
        if (!dbContext.Medicines.Any())
        {
            dbContext.Medicines.AddRange(new List<Medicine>
            {
                new Medicine { Name = "Panadol", Brand = "GSK", Category = "Painkiller", Price = 50, StockQuantity = 1000, ExpiryDate = DateTime.Now.AddYears(2), PrescriptionRequired = false },
                new Medicine { Name = "Augmentin", Brand = "GSK", Category = "Antibiotic", Price = 450, StockQuantity = 200, ExpiryDate = DateTime.Now.AddYears(1), PrescriptionRequired = true },
                new Medicine { Name = "Arinac", Brand = "Abbott", Category = "Flu/Cold", Price = 80, StockQuantity = 500, ExpiryDate = DateTime.Now.AddYears(2), PrescriptionRequired = false },
                new Medicine { Name = "Lisinopril", Brand = "Pfizer", Category = "Blood Pressure", Price = 300, StockQuantity = 150, ExpiryDate = DateTime.Now.AddYears(1), PrescriptionRequired = true }
            });
            await dbContext.SaveChangesAsync();
        }
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogCritical(ex, "Fatal error occurred while running database migrations or seeding.");
        if (!app.Environment.IsDevelopment())
        {
            throw; // Fail fast in production so orchestrator doesn't route traffic to a broken schema
        }
    }
}

// ── Dev seed endpoint — only available in Development environment ──────────
if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/dev/seed-all", async (IServiceProvider sp) =>
    {
        await MedLinkPortal.Services.DatabaseSeederService.SeedAllAsync(sp);
        return Results.Ok(new { message = "Comprehensive seeding completed successfully!" });
    });
}

if (args.Contains("--seed"))
{
    await MedLinkPortal.Services.DatabaseSeederService.SeedAllAsync(app.Services);
    Console.WriteLine("SEEDING_COMPLETED_SUCCESSFULLY");
    return;
}

var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
// Always bind to 0.0.0.0:PORT — required for Railway container networking.
// Clear any previously set URLs to avoid conflict with ASPNETCORE_URLS env var.
app.Urls.Clear();
app.Urls.Add($"http://0.0.0.0:{port}");

app.Run();
