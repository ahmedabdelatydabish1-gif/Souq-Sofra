using System.Text;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using SouqSofra.Infrastructure.Data;
using SouqSofra.API.Authorization;
using SouqSofra.API.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using SouqSofra.API.Services;
using SouqSofra.Infrastructure.Payments;
using SouqSofra.Infrastructure.CustomerAuth;

var builder = WebApplication.CreateBuilder(args);

// Add services
builder.Services.AddControllers();
builder.Services.AddSingleton<RequestDiagnosticsLogWriter>();
builder.Services.AddHostedService(services => services.GetRequiredService<RequestDiagnosticsLogWriter>());
builder.Services.AddSingleton<SqlDiagnosticsInterceptor>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddEndpointsApiExplorer();

// Swagger with JWT Authorization Support
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Souq & Sofra API (سوق وسفرة)",
        Version = "v1",
        Description = "Restaurant & Bakery Management Web API"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter JWT Bearer token here (e.g. eyJhbGciOi...)"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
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
            Array.Empty<string>()
        }
    });
});

// SQL Server Connection
builder.Services.AddDbContext<AppDbContext>((services, options) =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
        sqlServerOptions => sqlServerOptions.MigrationsAssembly("SouqSofra.Infrastructure"));
    options.AddInterceptors(services.GetRequiredService<SqlDiagnosticsInterceptor>());
});

// JWT Authentication Configuration
// The signing key never lives in appsettings.json: Development reads appsettings.Development.json,
// production must set the Jwt__Key environment variable (at least 32 characters).
var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32)
    throw new InvalidOperationException("Jwt:Key is missing or shorter than 32 characters. Set the Jwt__Key environment variable.");
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "SouqSofraAPI";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "SouqSofraApp";

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtIssuer,
        ValidAudience = jwtAudience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ClockSkew = TimeSpan.Zero
    };
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var userIdText = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var roleClaim = context.Principal?.FindFirst(ClaimTypes.Role)?.Value;
            if (!int.TryParse(userIdText, out var userId) || string.IsNullOrWhiteSpace(roleClaim))
            {
                context.Fail("Invalid user claims.");
                return;
            }

            var cache = context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
            var cacheKey = $"auth-user-role:{userId}";
            if (!cache.TryGetValue(cacheKey, out string? currentRole))
            {
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var user = await db.Users.AsNoTracking()
                    .Where(candidate => candidate.UserId == userId && candidate.IsActive)
                    .Select(candidate => new { candidate.RoleId })
                    .FirstOrDefaultAsync();
                currentRole = user?.RoleId switch { 1 => "Admin", 2 => "User", 3 => "SuperAdmin", _ => "__inactive" };
                cache.Set(cacheKey, currentRole, TimeSpan.FromSeconds(20));
            }

            if (currentRole == "__inactive" || !string.Equals(currentRole, roleClaim, StringComparison.Ordinal))
                context.Fail("The account is inactive or its role has changed. Please sign in again.");
        }
    };
})
// Storefront customers: a separate scheme with its own audience, read only from an HttpOnly cookie.
// Staff tokens (audience SouqSofraApp) are never accepted here, and customer tokens never by staff endpoints.
.AddJwtBearer(CustomerAuthDefaults.Scheme, options =>
{
    var customerAudience = builder.Configuration[$"{CustomerAuthOptions.SectionName}:Audience"] ?? "SouqSofraCustomer";
    options.RequireHttpsMetadata = false;
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtIssuer,
        ValidAudience = customerAudience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ClockSkew = TimeSpan.FromSeconds(30)
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            context.Token = context.Request.Cookies[CustomerAuthDefaults.AccessCookie];
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            // Logout, refresh-token theft detection and disabled accounts take effect within seconds,
            // not when the access token expires.
            if (!Guid.TryParse(context.Principal?.FindFirst(CustomerAuthDefaults.SessionClaim)?.Value, out var sessionId))
            {
                context.Fail("Invalid customer session.");
                return;
            }
            var cache = context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
            var active = await cache.GetOrCreateAsync($"customer-session:{sessionId}", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(20);
                var sessions = context.HttpContext.RequestServices.GetRequiredService<ICustomerSessionService>();
                return await sessions.IsActiveAsync(sessionId, context.HttpContext.RequestAborted);
            });
            if (!active) context.Fail("The session has ended. Please sign in again.");
        }
    };
});

// Customer accounts. Each sign-in method is one ICustomerAuthProvider; add Email/Phone providers here later.
builder.Services.Configure<CustomerAuthOptions>(builder.Configuration.GetSection(CustomerAuthOptions.SectionName));
builder.Services.AddScoped<ICustomerAuthProvider, GoogleCustomerAuthProvider>();
builder.Services.AddScoped<ICustomerAccountService, CustomerAccountService>();
builder.Services.AddScoped<ICustomerSessionService, CustomerSessionService>();
builder.Services.AddSingleton<CustomerTokenService>();
builder.Services.AddScoped<OrderPricingService>();

// Payments (docs/PAYMENT_PLAN.md)
builder.Services.AddScoped<IPaymentMethodHandler, CashPaymentHandler>();
builder.Services.AddScoped<IPaymentMethodHandler, WhatsAppPaymentHandler>();
builder.Services.AddScoped<IPaymentMethodHandler, CardPaymentHandler>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddSingleton<StripeCardGateway>();
builder.Services.AddSingleton<ICardPaymentGateway>(services => services.GetRequiredService<StripeCardGateway>());
builder.Services.AddSingleton<ICustomerNotificationQueue, CustomerNotificationQueue>();
builder.Services.AddHostedService<CustomerEmailWorker>();
builder.Services.AddHostedService<PaymentExpiryJob>();

// Behind IIS / nginx / Cloudflare, read the customer's real IP and scheme from X-Forwarded-* headers,
// so the per-IP rate limits and HTTPS detection work. Only trusted proxies are honoured:
// loopback by default, plus any listed in ForwardedHeaders:KnownProxies.
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
    foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? Array.Empty<string>())
        if (System.Net.IPAddress.TryParse(proxy, out var address)) options.KnownProxies.Add(address);
    if (builder.Configuration.GetValue<bool>("ForwardedHeaders:TrustAllProxies"))
    {
        // Only for hosts where the app is unreachable except through the proxy (e.g. Azure App Service).
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    }
});

builder.Services.AddRateLimiter(options =>
{
    // Public order submission: 5 orders per 10 minutes per IP address.
    options.AddPolicy("orders", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy("pageviews", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 300,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    // Customer sign-in / token refresh: 30 per minute per IP address.
    options.AddPolicy("customer-auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddAuthorization(options =>
{
    foreach (var permission in SouqSofra.Domain.Authorization.PermissionCatalog.All)
        options.AddPolicy(PermissionPolicy.For(permission), policy => policy.Requirements.Add(new PermissionRequirement(permission)));
});

// Robust CORS Policy for Angular Frontend & Localhost
// Allowed sites come from Cors:AllowedOrigins (e.g. Cors__AllowedOrigins__0=https://shop.example).
// Localhost is allowed only in Development.
var allowedOrigins = (builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>())
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .Select(o => o.Trim().TrimEnd('/'))
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
var allowLocalhost = builder.Environment.IsDevelopment();
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy =>
    {
        policy.SetIsOriginAllowed(origin =>
            {
                if (string.IsNullOrWhiteSpace(origin)) return false;
                if (allowedOrigins.Contains(origin.TrimEnd('/'))) return true;
                if (!allowLocalhost) return false;
                try
                {
                    var uri = new Uri(origin);
                    return uri.Host == "localhost" || uri.Host == "127.0.0.1";
                }
                catch
                {
                    return false;
                }
            })
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();

// Auto-run EF Core Migrations and Seed Database on Startup
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var context = services.GetRequiredService<AppDbContext>();
        await DbInitializer.InitializeAsync(context, app.Configuration);
    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        logger.LogCritical(ex, "Database migration or initialization failed. The API cannot start until the database is reachable and migrations succeed.");
        throw;
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Souq & Sofra API v1");
    });
}

// 1. CORS Middleware MUST be placed at the very top of request pipeline
app.UseForwardedHeaders();
app.UseRouting();
app.UseMiddleware<RequestDiagnosticsMiddleware>();
app.UseRateLimiter();
app.UseCors("AllowAngular");
var wwwrootPath = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
if (!Directory.Exists(wwwrootPath))
{
    Directory.CreateDirectory(wwwrootPath);
}

app.UseStaticFiles();

// Only redirect to HTTPS in production (preserves local HTTP port 2811 for Angular)
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
