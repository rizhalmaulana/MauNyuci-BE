using MauNyuci.Api.Data;
using MauNyuci.Api.Middleware;
using MauNyuci.Api.Repositories.Implementations;
using MauNyuci.Api.Repositories.Interfaces;
using MauNyuci.Api.Services.Implementations;
using MauNyuci.Api.Services.Interfaces;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System.Security.Claims;
using System.Text;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Localization;
using Hangfire;
using Hangfire.PostgreSql;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);

// Structured Logging dengan Serilog (Console + Rolling File harian retensi 14 hari)
var logDirectory = builder.Configuration["Logging:FilePath"] ?? Path.Combine(AppContext.BaseDirectory, "logs");
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        path: Path.Combine(logDirectory, "maunyuci-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        fileSizeLimitBytes: 50 * 1024 * 1024,
        rollOnFileSizeLimit: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj} {Properties:j}{NewLine}{Exception}"));

// Firebase Admin SDK Init (gunakan CredentialFactory khusus ServiceAccountCredential agar lebih aman)
var firebaseCredPath = Path.Combine(AppContext.BaseDirectory, "firebase-service-account.json");
if (FirebaseApp.DefaultInstance == null && File.Exists(firebaseCredPath))
{
    var credential = CredentialFactory.FromFile<ServiceAccountCredential>(firebaseCredPath).ToGoogleCredential();
    FirebaseApp.Create(new AppOptions { Credential = credential });
}

// Konfigurasi Forwarded Headers agar IP client & HTTPS terbaca benar di balik Reverse Proxy (Caddy)
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Rate Limiting untuk melindungi endpoint sensitif (login, register, check-exists) dari brute-force
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            success = false,
            message = "Terlalu banyak permintaan. Silakan coba lagi dalam beberapa saat."
        }, cancellationToken);
    };

    options.AddPolicy("auth", httpContext =>
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0
        });
    });
});

// 1. Registrasi Database & Services
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        o => {
            o.UseNetTopologySuite();
            o.EnableRetryOnFailure(
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(30),
                errorCodesToAdd: null);
        }
    ));

// Konfigurasi Hangfire
builder.Services.AddHangfire(configuration => configuration
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(c => c.UseNpgsqlConnection(builder.Configuration.GetConnectionString("DefaultConnection"))));
builder.Services.AddHangfireServer();

// Mendaftarkan Repositories
builder.Services.AddScoped<IStoreRepository, StoreRepository>();
builder.Services.AddScoped<IStoreBankAccountRepository, StoreBankAccountRepository>();

// Mendaftarkan Services
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ITokenRevocationService, TokenRevocationService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IStoreService, StoreService>();
builder.Services.AddScoped<IStoreBankAccountService, StoreBankAccountService>();
builder.Services.AddScoped<IStoreCatalogRepository, StoreCatalogRepository>();
builder.Services.AddScoped<IStoreCatalogService, StoreCatalogService>();
builder.Services.AddScoped<IOrderRepository, OrderRepository>();
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<IReviewService, ReviewService>();
builder.Services.AddSingleton<IMediaService, MediaService>();
builder.Services.AddScoped<IDriverService, DriverService>();
builder.Services.AddScoped<IMenuRepository, MenuRepository>();
builder.Services.AddScoped<IMenuService, MenuService>();
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<IFCMService, FCMService>();
builder.Services.AddScoped<INotificationDispatcher, NotificationDispatcher>();
builder.Services.AddScoped<IReminderJobService, ReminderJobService>();

builder.Services.AddScoped<IStorePromoService, StorePromoService>();
builder.Services.AddScoped<IStoreExpenseService, StoreExpenseService>();
builder.Services.AddScoped<IStoreStaffService, StoreStaffService>();
builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<IStoreAnalyticsService, StoreAnalyticsService>();

builder.Services.AddSignalR();

// 2. Registrasi JWT Authentication (Mengajari .NET cara baca token)
var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException("Konfigurasi Jwt:Key wajib diisi minimal 32 karakter.");
}

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
}).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
    };

    // Mendukung pengiriman JWT melalui query string (?access_token=...) untuk koneksi WebSocket SignalR
    // serta validasi instant revocation (TokenVersion & IsActive) pada setiap request terautentikasi
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/orderHub"))
            {
                context.Token = accessToken;
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            var userIdClaim = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var tokenVersionClaim = context.Principal?.FindFirst("token_version")?.Value;

            if (!Guid.TryParse(userIdClaim, out var userId))
            {
                context.Fail("Token tidak memiliki identitas user yang valid.");
                return;
            }

            if (int.TryParse(tokenVersionClaim, out var tokenVersion))
            {
                var revocationService = context.HttpContext.RequestServices.GetRequiredService<ITokenRevocationService>();
                var isValid = await revocationService.IsTokenVersionValidAsync(userId, tokenVersion, context.HttpContext.RequestAborted);
                if (!isValid)
                {
                    context.Fail("Sesi telah berakhir atau akun dinonaktifkan. Silakan login kembali.");
                }
            }
        }
    };
});

builder.Services.AddAuthorization();
builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .Where(m => !string.IsNullOrEmpty(m));
            return new BadRequestObjectResult(new
            {
                success = false,
                message = "Validasi gagal",
                errors = errors
            });
        };
    });
builder.Services.AddEndpointsApiExplorer();

// 3. Konfigurasi Swagger (Menambahkan tombol Gembok)
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "MauNyuci API", Version = "v1" });

    // Mendefinisikan format input Token
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "Masukkan token JWT dengan format: Bearer {token_anda}",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });

    // Memaksa Swagger untuk mengirim token di setiap request yang terkunci
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] {}
        }
    });
});

var app = builder.Build();

// --- 3.1. Auto-Migrate Database (Khusus Production/VPS Baru) ---
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        // Pastikan tabel dibuat jika belum ada
        dbContext.Database.Migrate();
        logger.LogInformation("Database Migration Berhasil Diaplikasikan!");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Error saat menjalankan Database Migration saat startup.");
    }
}
// ----------------------------------------------------------------

// Wajib dipasang paling awal agar RemoteIpAddress & Scheme akurat di balik Caddy Reverse Proxy
app.UseForwardedHeaders();

// Structured HTTP request logging (lewati /health di level Info agar log tidak bising)
app.UseSerilogRequestLogging(options =>
{
    options.GetLevel = (httpContext, elapsed, ex) =>
    {
        if (ex != null || httpContext.Response.StatusCode >= 500) return LogEventLevel.Error;
        if (httpContext.Request.Path.StartsWithSegments("/health")) return LogEventLevel.Debug;
        return LogEventLevel.Information;
    };
});

var enableSwagger = app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled", false);
if (enableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "MauNyuci API v1");
        c.RoutePrefix = "swagger";
    });

    // Otomatis redirect saat membuka root URL ("/") ke "/swagger"
    app.MapGet("/", () => Results.Redirect("/swagger"));
}

// 3.5. Force Culture to en-US to fix double/decimal parsing (dot vs comma)
var defaultCulture = new CultureInfo("en-US");
var localizationOptions = new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture(defaultCulture),
    SupportedCultures = new List<CultureInfo> { defaultCulture },
    SupportedUICultures = new List<CultureInfo> { defaultCulture }
};
app.UseRequestLocalization(localizationOptions);

// Catatan: Di Production (Docker), terminasi & redirect HTTPS ditangani penuh oleh Caddy Reverse Proxy.
// UseHttpsRedirection hanya dijalankan jika HTTPS port benar-benar dikonfigurasi di Kestrel.
if (!app.Environment.IsDevelopment() && !string.IsNullOrEmpty(app.Configuration["ASPNETCORE_HTTPS_PORT"]))
{
    app.UseHttpsRedirection();
}

app.UseMiddleware<MauNyuci.Api.Middleware.ExceptionHandlingMiddleware>();
app.UseRateLimiter();

// 4. Mengaktifkan Middleware (URUTAN INI SANGAT PENTING!)
app.UseAuthentication(); // Siapa kamu? (Cek KTP/Token)
app.UseAuthorization();  // Boleh masuk ruangan ini tidak? (Cek Hak Akses)

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = new[] { new HangfireAuthFilter(app.Configuration, app.Environment) }
});

// Endpoint Health Check untuk monitoring VPS & Uptime Monitor
var appStartedUtc = DateTime.UtcNow;
app.MapGet("/health", async (AppDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    var payload = new
    {
        status = canConnect ? "healthy" : "unhealthy",
        database = canConnect ? "connected" : "disconnected",
        firebase = FirebaseApp.DefaultInstance != null ? "initialized" : "not_configured",
        uptimeSeconds = (long)(DateTime.UtcNow - appStartedUtc).TotalSeconds,
        timestampUtc = DateTime.UtcNow
    };

    return canConnect
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.MapControllers();
app.MapHub<MauNyuci.Api.Hubs.OrderHub>("/orderHub");

app.Run();