using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Threading.RateLimiting;
using BlotterSync.Agent;
using BlotterSync.Audit;
using Microsoft.AspNetCore.RateLimiting;
using System.Text;
using BlotterSync.Models;
using BlotterSync.Mediation;
using BlotterSync.Profiles;
using BlotterSync.PublicAnalytics;
using BlotterSync.ResidentIntake;
using BlotterSync.Sync;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

var rawConnectionString = DatabaseConnection.ResolveCloudConnectionString(builder.Configuration);

var configuredProvider = builder.Configuration.GetValue<string>("DatabaseProvider");
bool isPostgreSql = DatabaseConnection.IsPostgreSql(configuredProvider, rawConnectionString);

var fixturePreview = builder.Configuration.GetValue<bool>("FixturePreview:Enabled");
if (fixturePreview && !isPostgreSql)
    throw new InvalidOperationException("The fixture preview requires PostgreSQL.");

var demoEnabled = builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Demo:Enabled");
if (demoEnabled && !string.Equals(configuredProvider, "SQLite", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Development demo requires the SQLite provider to keep sample records separate from cloud data.");

if (string.Equals(configuredProvider, "SQLite", StringComparison.OrdinalIgnoreCase))
{
    var localConnection = DatabaseConnection.ResolveLocalConnectionString(builder.Configuration, builder.Environment.ContentRootPath);
    builder.Services.AddDbContext<BlotterSyncContext>(options => options.UseSqlite(localConnection));
    builder.Services.AddSingleton<SyncStatus>();
}
else if (isPostgreSql)
{
    // Offline fail-safe: the API always uses a local SQLite database on this server,
    // and CloudSyncService copies every change to Supabase whenever the internet is up.
    var localConnectionString = DatabaseConnection.ResolveLocalConnectionString(
        builder.Configuration, builder.Environment.ContentRootPath);
    var pgConnectionString = DatabaseConnection.FormatNpgsqlConnectionString(rawConnectionString!);

    if (fixturePreview) FixturePreview.ValidateConnection(pgConnectionString);

    builder.Services.AddDbContext<LocalBlotterSyncContext>(options => options.UseSqlite(localConnectionString));
    builder.Services.AddScoped<BlotterSyncContext>(sp => sp.GetRequiredService<LocalBlotterSyncContext>());
    builder.Services.AddDbContextFactory<CloudBlotterSyncContext>(options => 
        options.UseNpgsql(pgConnectionString, pgOptions => pgOptions.CommandTimeout(120)));

    builder.Services.AddSingleton<SyncStatus>();
    builder.Services.AddSingleton<CloudSyncService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<CloudSyncService>());
}
else
{
    builder.Services.AddDbContext<BlotterSyncContext>(options =>
        options.UseSqlServer(rawConnectionString));
    builder.Services.AddSingleton<SyncStatus>();
}

builder.Services.AddAutoMapper(config =>
{
    config.AddProfile<BlotterProfile>();
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policyBuilder =>
        policyBuilder.AllowAnyOrigin()
                     .AllowAnyMethod()
                     .AllowAnyHeader());
});

var jwtSettings = builder.Configuration.GetSection("Jwt");
using var jwtSecrets = new ConfigurationManager();
if (builder.Environment.IsDevelopment())
{
    jwtSecrets.AddUserSecrets<Program>(optional: true);
}
jwtSecrets.AddEnvironmentVariables();
var jwtKey = jwtSecrets["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException(
        "Configure Jwt__Key or Development user secret Jwt:Key with at least 32 UTF-8 bytes.");
}
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
builder.Services.AddSingleton(new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256));

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtSettings["Issuer"],
        ValidAudience = jwtSettings["Audience"],
        IssuerSigningKey = signingKey,
        ClockSkew = TimeSpan.FromMinutes(1)
    };
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var principal = context.Principal;
            if (principal?.HasClaim(ResidentIntakeController.AccountTypeClaim, ResidentIntakeController.ResidentAccountType) == true)
            {
                if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out _))
                {
                    context.Fail("Invalid resident identity.");
                }
                return;
            }

            var role = principal?.FindFirstValue(ClaimTypes.Role);
            if (!int.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var officerId))
            {
                context.Fail("Invalid staff identity.");
                return;
            }

            var db = context.HttpContext.RequestServices.GetRequiredService<BlotterSyncContext>();
            var officer = await db.Officers.AsNoTracking()
                .Where(o => o.OfficerId == officerId)
                .Select(o => new { o.ActiveStatus, o.Role })
                .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
            if (officer?.ActiveStatus != true || !string.Equals(officer.Role, role, StringComparison.Ordinal))
            {
                context.Fail("Staff account is inactive or its role has changed.");
            }
        }
    };
});

builder.Services.AddScoped<BlotterRecordStorage>();
builder.Services.AddScoped<AnnouncementStorage>();
builder.Services.AddScoped<MediationStorage>();
builder.Services.AddScoped<IPasswordHasher<Officer>, PasswordHasher<Officer>>();
builder.Services.AddScoped<IPasswordHasher<ResidentProfile>, PasswordHasher<ResidentProfile>>();

var residentIntakePath = Path.GetFullPath(
    builder.Configuration["ResidentIntake:DatabasePath"] ?? "App_Data/resident-intake.db",
    builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(residentIntakePath)!);
builder.Services.AddDbContext<ResidentIntakeDbContext>(options => options.UseSqlite(
    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = residentIntakePath, ForeignKeys = true }.ConnectionString));

var agentPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", demoEnabled ? "agent-demo.db" : "agent-runs.db");
Directory.CreateDirectory(Path.GetDirectoryName(agentPath)!);
builder.Services.AddDbContext<AgentStore>(options => options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = agentPath }.ConnectionString));
builder.Services.AddScoped<AgentTools>();
builder.Services.AddScoped<AgentHarness>();
builder.Services.AddScoped<CodexAgent>();
builder.Services.AddHttpClient<OpenAiAgent>(client => client.Timeout = TimeSpan.FromSeconds(55))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<ChatGptAuth>(client => client.Timeout = TimeSpan.FromSeconds(30));
// Officers' ChatGPT tokens are encrypted with these keys; keep them with the agent store so sign-ins survive restarts.
builder.Services.AddDataProtection().SetApplicationName("BlotterSync")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(agentPath)!, "keys")));
builder.Services.AddRateLimiter(options => {
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("resident-onboarding", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("agent", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 6, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("BlotterStaff", policy => policy.RequireRole("Officer", "Admin"));
    options.AddPolicy("StaffAccount", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        !context.User.HasClaim(ResidentIntakeController.AccountTypeClaim, ResidentIntakeController.ResidentAccountType)));
    options.AddPolicy("ResidentAccount", policy => policy.RequireClaim(
        ResidentIntakeController.AccountTypeClaim, ResidentIntakeController.ResidentAccountType));
});
var administrativeAuditPath = Path.GetFullPath(
    builder.Configuration["AdministrativeAudit:DatabasePath"] ?? "App_Data/administrative-audit.db",
    builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(administrativeAuditPath)!);
builder.Services.AddDbContext<AdministrativeAuditStore>(options => options.UseSqlite(
    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = administrativeAuditPath }.ConnectionString));
builder.Services.AddSingleton(PublicAnalyticsPolicy.Load(builder.Configuration, demoEnabled));
var publicAnalyticsPath = Path.GetFullPath(
    builder.Configuration["PublicAnalytics:DatabasePath"] ?? "App_Data/public-analytics.db",
    builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(publicAnalyticsPath)!);
builder.Services.AddDbContext<PublicAnalyticsStore>(options => options.UseSqlite(
    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = publicAnalyticsPath }.ConnectionString));
var warehousePath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "incident-warehouse.db");
builder.Services.AddDbContext<IncidentWarehouse>(options => options.UseSqlite(
    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = warehousePath, ForeignKeys = true }.ConnectionString));
builder.Services.AddControllers(options => options.Filters.Add<AdministrativeAuditFilter>());
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "BlotterSync API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "Enter JWT Bearer token here",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var residentIntake = scope.ServiceProvider.GetRequiredService<ResidentIntakeDbContext>();
    await residentIntake.InitializeAsync();
    await scope.ServiceProvider.GetRequiredService<AdministrativeAuditStore>().InitializeAsync();
    await scope.ServiceProvider.GetRequiredService<PublicAnalyticsStore>().InitializeAsync();
    await scope.ServiceProvider.GetRequiredService<IncidentWarehouse>().Database.EnsureCreatedAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (isPostgreSql)
{
    await app.Services.GetRequiredService<CloudSyncService>().InitializeLocalStoreAsync(CancellationToken.None);
}

if (app.Configuration.GetValue<bool>("Database:EnsureCreated", false))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<BlotterSyncContext>();

    try
    {
        db.Database.EnsureCreated();

        var duplicatesToMerge = new (string CanonicalName, int CanonicalSeverity, string[] DuplicateNames)[]
        {
            ("Theft / Robbery", 3, new[] { "Theft", "Theft / Robbery" }),
            ("Physical Injury / Assault", 4, new[] { "Physical Assault", "Physical Injury / Assault" }),
            ("Vandalism / Property Damage", 2, new[] { "Vandalism & Property Damage", "Vandalism / Property Damage" }),
            ("Disturbance of Peace / Noise", 1, new[] { "Noise Complaint", "Disturbance of Peace / Noise" })
        };

        foreach (var (canonicalName, severity, dupNames) in duplicatesToMerge)
        {
            var matching = db.Categories.Where(c => dupNames.Contains(c.Name)).ToList();
            if (matching.Count > 1)
            {
                var keep = matching.First();
                keep.Name = canonicalName;
                keep.SeverityLevel = severity;
                var toRemove = matching.Skip(1).ToList();

                foreach (var rem in toRemove)
                {
                    var recordsToReassign = db.BlotterRecords.Where(r => r.CategoryId == rem.CategoryId).ToList();
                    foreach (var rec in recordsToReassign)
                    {
                        rec.CategoryId = keep.CategoryId;
                    }
                    db.Categories.Remove(rem);
                }

                db.SaveChanges();
            }
            else if (matching.Count == 1 && matching[0].Name != canonicalName)
            {
                matching[0].Name = canonicalName;
                matching[0].SeverityLevel = severity;
                db.SaveChanges();
            }
        }

        var standardCategories = new (string Name, int Severity)[]
        {
            ("Theft / Robbery", 3),
            ("Physical Injury / Assault", 4),
            ("Domestic Dispute", 3),
            ("Vandalism / Property Damage", 2),
            ("Disturbance of Peace / Noise", 1),
            ("Harassment", 2),
            ("Trespassing", 2),
            ("Fraud / Estafa", 2),
            ("Lost and Found", 1),
            ("Boundary Dispute", 1),
            ("Cyberbullying / Online Threats", 2),
            ("Other / Miscellaneous", 1)
        };

        var existingCategoryNames = db.Categories.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool addedAny = false;

        foreach (var cat in standardCategories)
        {
            if (!existingCategoryNames.Contains(cat.Name))
            {
                db.Categories.Add(new Category { Name = cat.Name, SeverityLevel = cat.Severity });
                addedAny = true;
            }
        }

        if (addedAny)
        {
            db.SaveChanges();
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Database seeding failed.");
    }
}

using (var scope = app.Services.CreateScope())
{
    var audit = scope.ServiceProvider.GetRequiredService<AgentStore>();
    await audit.InitializeAsync();
    await audit.Runs.Where(r => r.Status == "running").ExecuteUpdateAsync(set => set
        .SetProperty(r => r.Status, "cancelled").SetProperty(r => r.Error, "The server restarted before this run finished. Please retry."));
}
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<BlotterRecordStorage>().InitializeAsync();
    if (!isPostgreSql)
    {
        await scope.ServiceProvider.GetRequiredService<AnnouncementStorage>().InitializeAsync();
    }
    await scope.ServiceProvider.GetRequiredService<MediationStorage>().InitializeAsync();
}
if (demoEnabled) await DemoData.SeedAsync(app.Services);
if (BlotterSync.Operations.AdminProvisioning.Requested(args))
{
    Environment.ExitCode = await BlotterSync.Operations.AdminProvisioning.RunAsync(app.Services, args);
    return;
}

if (fixturePreview)
{
    await FixturePreview.InitializeAsync(app);
    app.MapGet("/api/fixture/status", async (BlotterSyncContext db) =>
    {
        var caseCount = await db.BlotterRecords.CountAsync();
        return caseCount == FixturePreview.ExpectedCases
            ? Results.Ok(new { caseCount })
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }).AllowAnonymous();

    var syntheticIntakeEnabled = !string.IsNullOrWhiteSpace(app.Configuration["FixturePreview:ResidentPassword"]);
    app.Use(async (context, next) =>
    {
        var method = context.Request.Method;
        var path = context.Request.Path;
        var allowedPost = path.Equals("/api/Auth/Login", StringComparison.OrdinalIgnoreCase)
            || (syntheticIntakeEnabled && (path.Equals("/api/resident/login", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/api/resident/incident-reports", StringComparison.OrdinalIgnoreCase)));
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)
            || (HttpMethods.IsPost(method) && allowedPost))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
    });
}
else if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
// The public safety portal is the landing page; staff and administrators work at /dashboard.html.
// Without a portal build, / keeps serving the staff workspace.
var portalBuilt = File.Exists(Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "portal", "index.html"));
app.Use(async (context, next) =>
{
    if (portalBuilt && context.Request.Path == "/" && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
    {
        context.Response.Redirect("/portal/");
        return;
    }
    await next();
});
var defaults = new DefaultFilesOptions();
defaults.DefaultFileNames.Clear();
defaults.DefaultFileNames.Add("dashboard.html");
defaults.DefaultFileNames.Add("index.html");
app.UseDefaultFiles(defaults);
app.UseStaticFiles();
app.UseCors("AllowAll");
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();
app.Run();
