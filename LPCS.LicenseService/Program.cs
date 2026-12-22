using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using LPCS.LicenseService.Jobs;
using LPCS.LicenseService.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;
using Serilog.Events;
using System.Text;

// ── Bootstrap logger — captures startup errors before full config loads ───────
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

// ── Serilog — reads full config from appsettings.{Environment}.json ───────────
builder.Host.UseSerilog((context, services, config) =>
    config.ReadFrom.Configuration(context.Configuration)
          .ReadFrom.Services(services)
          .Enrich.FromLogContext());

// ── Database ──────────────────────────────────────────────────────────────────
// LicenseService and ImportService share the same PostgreSQL instance.
// LicenseService reads ImportService tables (read-only mirrors via
// ExcludeFromMigrations) and owns the optimization + pricing tables.
builder.Services.AddDbContext<LicenseDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// ── JWT Authentication (validates tokens issued by AuthService) ───────────────
var jwtKey = builder.Configuration["JwtSettings:Key"] ?? throw new InvalidOperationException("JwtSettings:Key is missing.");
var jwtIssuer = builder.Configuration["JwtSettings:Issuer"] ?? "https://api.lpcs.io";
var jwtAudience = builder.Configuration["JwtSettings:Audience"] ?? "LPCS.Client";

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.RequireHttpsMetadata = false;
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
    });

// ── Authorization Policies ────────────────────────────────────────────────────
builder.Services.AddAuthorization(options =>
{
    // ── Hierarchy policies ────────────────────────────────────────────────────
    options.AddPolicy("SuperAdminOnly", p => p.RequireRole("super_admin"));
    options.AddPolicy("ResellerOrAbove", p => p.RequireRole("super_admin", "reseller_admin", "tenant_admin"));
    options.AddPolicy("TenantOrAbove", p => p.RequireRole("super_admin", "reseller_admin", "tenant_admin"));
    options.AddPolicy("TenantAccess", p => p.RequireRole("super_admin", "reseller_admin", "tenant_admin", "tenant_viewer"));
    options.AddPolicy("AnyAuthenticatedUser", p => p.RequireRole(
        "super_admin", "reseller_admin", "reseller_analyst",
        "tenant_admin", "tenant_viewer", "platform_user"));

    // ── Pricing policies — super_admin role satisfies all pricing policies ────
    options.AddPolicy("CanManagePricing", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") ||
        ctx.User.HasClaim("permission", "superadmin:pricing:write")));
    options.AddPolicy("CanViewPricing", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") ||
        ctx.User.HasClaim("permission", "superadmin:pricing:read")));
    options.AddPolicy("CanManageResellerPricing", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") || ctx.User.IsInRole("reseller_admin") ||
        ctx.User.IsInRole("tenant_admin") ||
        ctx.User.HasClaim("permission", "reseller:pricing:write")));
    options.AddPolicy("CanViewResellerPricing", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") || ctx.User.IsInRole("reseller_admin") ||
        ctx.User.HasClaim("permission", "reseller:pricing:read")));

    // ── Optimization / license policies — super_admin satisfies all ───────────
    options.AddPolicy("CanViewLicenses", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") || ctx.User.IsInRole("reseller_admin") ||
        ctx.User.IsInRole("tenant_admin") ||
        ctx.User.HasClaim("permission", "tenant:licenses:read")));
    options.AddPolicy("CanViewOptimization", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") || ctx.User.IsInRole("reseller_admin") ||
        ctx.User.IsInRole("tenant_admin") || ctx.User.IsInRole("tenant_viewer") ||
        ctx.User.HasClaim("permission", "tenant:optimization:read")));
    options.AddPolicy("CanApplyOptimization", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") || ctx.User.IsInRole("reseller_admin") ||
        ctx.User.IsInRole("tenant_admin") ||
        ctx.User.HasClaim("permission", "tenant:optimization:apply")));
    options.AddPolicy("CanViewAnalytics", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole("super_admin") || ctx.User.IsInRole("reseller_admin") ||
        ctx.User.HasClaim("permission", "tenant:analytics:read")));
});

// ── Partner Center HTTP clients ───────────────────────────────────────────────
// "PartnerCenter"     — downloads the price sheet CSV from Partner Center API
// "PartnerCenterAuth" — acquires the OAuth2 Bearer token from AAD
builder.Services.AddHttpClient("PartnerCenter", client =>
{
    client.BaseAddress = new Uri("https://api.partner.microsoft.com/");
    client.Timeout = TimeSpan.FromMinutes(5);   // price sheet CSV can be large
    client.DefaultRequestHeaders.Add("MS-Contract-Version", "v1.0");
    client.DefaultRequestHeaders.Add("Accept", "text/csv, application/zip, application/json");
});

builder.Services.AddHttpClient("PartnerCenterAuth", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});

// ── Services ──────────────────────────────────────────────────────────────────

// Partner Center token — Singleton so the in-memory token cache is reused
// across all requests without re-acquiring a token on every DI resolution.
builder.Services.AddScoped<IPartnerCenterTokenService, PartnerCenterTokenService>();

// Pricing engine
builder.Services.AddScoped<IPriceSheetService, PriceSheetService>();
builder.Services.AddScoped<IPricingService, PricingService>();

// Optimization settings
builder.Services.AddScoped<IOptimizationSettingsService, OptimizationSettingsService>();

// Optimization engine — Steps 1-5
builder.Services.AddScoped<IActivityClassifier, ActivityClassifier>();
builder.Services.AddScoped<IFeatureMapper, FeatureMapper>();
builder.Services.AddScoped<IOptimizationEngine, OptimizationEngine>();
builder.Services.AddScoped<IOptimizationOrchestrator, OptimizationOrchestrator>();
// Product Mapping — LicenseComponentMap CRUD
builder.Services.AddScoped<IProductMappingService, ProductMappingService>();
// Catalog seeder — idempotent, runs once at startup
builder.Services.AddScoped<ILicenseCatalogSeeder, LicenseCatalogSeeder>();
builder.Services.AddScoped<IPriceResolutionService, PriceResolutionService>();

// ── Scheduled Jobs ────────────────────────────────────────────────────────────
// Imports Partner Center price sheet on the 1st of each month automatically.
builder.Services.AddHostedService<ScheduledPriceSheetJob>();
builder.Services.AddHostedService<OptimizationScheduledJob>();


// ── CORS ──────────────────────────────────────────────────────────────────────
builder.Services.AddCors(options =>
    options.AddPolicy("AllowAll", p =>
        p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

// ── Swagger ───────────────────────────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "LPCS License Service",
        Version = "v1",
        Description = "Pricing engine (3-level hierarchy) and license optimization"
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter: Bearer {token}"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {{
        new OpenApiSecurityScheme
        {
            Reference = new OpenApiReference
            {
                Type = ReferenceType.SecurityScheme,
                Id   = "Bearer"
            }
        },
        Array.Empty<string>()
    }});
});

builder.Services.AddControllers();

// ── Pipeline ──────────────────────────────────────────────────────────────────
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "LPCS License Service v1"));
}

// ── Request logging (Serilog) ─────────────────────────────────────────────────
app.UseSerilogRequestLogging(opts =>
{
    opts.MessageTemplate =
        "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
    opts.GetLevel = (ctx, elapsed, ex) =>
        ex is not null || ctx.Response.StatusCode >= 500
            ? LogEventLevel.Error
            : ctx.Response.StatusCode >= 400
                ? LogEventLevel.Warning
                : LogEventLevel.Information;
});


app.UseCors("AllowAll");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// ── Run EF migrations on startup ──────────────────────────────────────────────
// Only migrates tables owned by LicenseService (pricing + optimization).
// Read-only mirrors (ImportService tables) are excluded via ExcludeFromMigrations().
//using (var scope = app.Services.CreateScope())
//{
//    var db = scope.ServiceProvider.GetRequiredService<LicenseDbContext>();
//    var seeder = scope.ServiceProvider.GetRequiredService<ILicenseCatalogSeeder>();
//    await db.Database.MigrateAsync();
//    await seeder.SeedAsync();   // idempotent — skips if catalog already seeded
//}


app.Run();
