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
            var msg = System.Net.WebUtility.HtmlEncode(ps.MaintenanceMessage ?? "MedLink is undergoing scheduled maintenance. Please check back shortly.");
            var html = $@"<!DOCTYPE html>
<html lang=""en"">
<head>
    <meta charset=""utf-8"" />
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"" />
    <title>Scheduled Maintenance — MedLink</title>
    <link rel=""icon"" type=""image/png"" href=""/images/medlink-logo.png"" />
    <style>
        *, *::before, *::after {{ box-sizing: border-box; margin: 0; padding: 0; }}
        html, body {{
            height: 100%;
            font-family: 'Bricolage Grotesque', system-ui, -apple-system, sans-serif;
            background: linear-gradient(180deg, #7BB2E8 0%, #B2D3F2 38%, #E5EFFB 72%, #EEF4FC 100%);
            color: #0f172a;
            overflow-x: hidden;
        }}
        body {{ min-height: 100vh; display: flex; flex-direction: column; justify-content: space-between; position: relative; }}
        .clouds {{ pointer-events: none; position: fixed; inset: 0; overflow: hidden; z-index: 0; }}
        .cloud-puff {{ position: absolute; border-radius: 50%; background: radial-gradient(circle at 50% 50%, rgba(255,255,255,0.55) 0%, rgba(255,255,255,0) 70%); filter: blur(22px); }}
        .cloud-puff:nth-child(1) {{ top: 18%; left: 8%; width: 288px; height: 176px; }}
        .cloud-puff:nth-child(2) {{ top: 12%; right: 10%; width: 320px; height: 192px; }}
        .cloud-puff:nth-child(3) {{ top: 32%; left: 35%; width: 384px; height: 208px; }}
        header {{ position: relative; z-index: 10; width: 100%; max-width: 1280px; margin: 0 auto; padding: 24px 40px 0; display: flex; align-items: center; justify-content: space-between; }}
        .logo-link {{ display: inline-flex; align-items: center; gap: 10px; color: #fff; text-decoration: none; }}
        .logo-link img {{ width: 32px; height: 32px; border-radius: 8px; background: #fff; padding: 2px; object-fit: cover; }}
        .logo-link span {{ font-size: 1.125rem; font-weight: 700; letter-spacing: -0.02em; }}
        .login-btn {{ display: inline-block; padding: 8px 16px; background: #fff; color: #0f172a; font-size: 0.8rem; font-weight: 600; border-radius: 12px; border: 1px solid rgba(226,232,240,.8); box-shadow: 0 1px 3px rgba(0,0,0,.07); text-decoration: none; }}
        main {{ position: relative; z-index: 10; flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 32px 16px; text-align: center; }}
        .badge {{ position: relative; width: 80px; height: 80px; display: flex; align-items: center; justify-content: center; margin: 0 auto 24px; }}
        .pulse-ring {{ position: absolute; inset: 0; border-radius: 50%; border: 2px solid rgba(255,255,255,.6); animation: pulse-ring 1.8s ease-out infinite; }}
        .pulse-ring:nth-child(2) {{ animation-delay: .5s; border-color: rgba(255,255,255,.4); }}
        @keyframes pulse-ring {{ 0% {{ transform: scale(1); opacity: 1; }} 100% {{ transform: scale(1.9); opacity: 0; }} }}
        .badge-circle {{ position: relative; width: 80px; height: 80px; border-radius: 50%; background: rgba(255,255,255,.3); backdrop-filter: blur(8px); border: 1px solid rgba(255,255,255,.5); box-shadow: 0 4px 16px rgba(0,0,0,.1); display: flex; align-items: center; justify-content: center; }}
        .badge-circle svg {{ width: 34px; height: 34px; color: #fff; }}
        .hero-composition {{ position: relative; display: flex; align-items: center; justify-content: center; width: 100%; max-width: 900px; margin: 0 auto 60px; }}
        .num-maint {{ font-size: clamp(3.2rem, 11vw, 8.5rem); font-weight: 800; line-height: .88; letter-spacing: -0.04em; color: rgba(255,255,255,.95); user-select: none; display: flex; align-items: center; justify-content: center; gap: clamp(2px, 1vw, 10px); }}
        .mascot-wrap {{ position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; pointer-events: none; }}
        .mascot-wrap img {{ height: clamp(160px, 26vw, 280px); width: auto; object-fit: contain; user-select: none; filter: drop-shadow(0 18px 24px rgba(15,23,42,.16)); }}
        h1 {{ font-size: clamp(1.4rem, 3.5vw, 2.25rem); font-weight: 700; color: #1E293B; letter-spacing: -0.02em; margin-bottom: 8px; }}
        .subtext {{ font-size: clamp(.85rem, 1.5vw, 1rem); color: #64748b; max-width: 420px; margin: 0 auto; line-height: 1.5; }}
        .status-pill {{ display: inline-flex; align-items: center; gap: 8px; padding: 8px 16px; margin-top: 20px; background: rgba(255,255,255,.5); backdrop-filter: blur(8px); border: 1px solid rgba(255,255,255,.6); border-radius: 999px; }}
        .bars {{ display: flex; align-items: flex-end; gap: 2px; height: 16px; }}
        .bar {{ width: 4px; background: #94a3b8; border-radius: 2px; animation: bar-blink 1.6s ease-in-out infinite; }}
        .bar:nth-child(1) {{ height: 6px; animation-delay: 0s; }}
        .bar:nth-child(2) {{ height: 10px; animation-delay: .2s; }}
        .bar:nth-child(3) {{ height: 16px; animation-delay: .4s; }}
        @keyframes bar-blink {{ 0%, 100% {{ opacity: .2; }} 50% {{ opacity: 1; }} }}
        .status-text {{ font-size: .75rem; font-weight: 600; color: #64748b; }}
        .retry-btn {{ display: inline-flex; align-items: center; gap: 8px; padding: 10px 20px; margin-top: 28px; background: #fff; color: #0f172a; font-family: inherit; font-size: .875rem; font-weight: 600; border-radius: 12px; border: 1px solid rgba(226,232,240,.9); box-shadow: 0 1px 3px rgba(0,0,0,.07); cursor: pointer; }}
        .retry-btn:hover {{ background: #f8fafc; }}
        .retry-btn svg {{ width: 16px; height: 16px; color: #475569; }}
        @media (max-width: 640px) {{ header {{ padding: 20px 24px 0; }} }}
    </style>
</head>
<body>
    <div class=""clouds""><div class=""cloud-puff""></div><div class=""cloud-puff""></div><div class=""cloud-puff""></div></div>
    <header>
        <a href=""/"" class=""logo-link""><img src=""/images/medlink-logo.png"" alt=""MedLink"" /><span>MedLink</span></a>
        <a href=""/Identity/Account/Login"" class=""login-btn"">Log In</a>
    </header>
    <main>
        <div class=""badge"">
            <span class=""pulse-ring""></span><span class=""pulse-ring""></span>
            <div class=""badge-circle"">
                <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""1.8"" stroke-linecap=""round"" stroke-linejoin=""round"">
                    <path d=""M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z""/>
                </svg>
            </div>
        </div>
        <div class=""hero-composition"">
            <div class=""num-maint""><span>M</span><span>A</span><span>I</span><span>N</span><span>T</span><span>E</span><span>N</span><span>A</span><span>N</span><span>C</span><span>E</span></div>
            <div class=""mascot-wrap""><img src=""/images/Worried%20Blue%20Monster%20Doctor.png"" alt=""MedLink mascot"" /></div>
        </div>
        <h1>Scheduled Maintenance</h1>
        <p class=""subtext"">{msg}</p>
        <div class=""status-pill"">
            <div class=""bars""><span class=""bar""></span><span class=""bar""></span><span class=""bar""></span></div>
            <span class=""status-text"">System upgrade in progress…</span>
        </div>
        <button class=""retry-btn"" onclick=""window.location.reload()"">
            <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""2"" stroke-linecap=""round"" stroke-linejoin=""round"">
                <polyline points=""23 4 23 10 17 10""/><polyline points=""1 20 1 14 7 14""/>
                <path d=""M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15""/>
            </svg>
            <span>Check Again</span>
        </button>
    </main>
    <div style=""height:32px;""></div>
</body>
</html>";
            await context.Response.WriteAsync(html);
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
