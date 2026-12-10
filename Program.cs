using FiveThreeOneTracker.Components;
using FiveThreeOneTracker.Data;
using FiveThreeOneTracker.Models;
using FiveThreeOneTracker.Services;
using FiveThreeOneTracker.Services.Export;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MudBlazor.Services;
using Npgsql.EntityFrameworkCore.PostgreSQL;
using System.Security.Claims;
using System.Net.Http.Headers;

const string AdminRole  = "Admin";

var builder = WebApplication.CreateBuilder(args);

// PORT — Digital Ocean injects a PORT env var; bind to it so traffic is routed correctly.
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// Trust the X-Forwarded-Proto header from Digital Ocean's load balancer so
// OAuth redirect URIs are built with https:// instead of http://.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddScoped<IWorkoutExportService, WorkoutExportService>();
builder.Services.AddScoped<IAdditionalSessionService, AdditionalSessionService>();
builder.Services.AddScoped<IDashboardAnalyticsService, DashboardAnalyticsService>();
builder.Services.AddScoped<IExerciseHistoryService, ExerciseHistoryService>();
builder.Services.AddScoped<IExerciseLibraryService, ExerciseLibraryService>();
builder.Services.AddScoped<GymEquipmentService>();
builder.Services.Configure<ProgressPhotoOptions>(builder.Configuration.GetSection(ProgressPhotoOptions.SectionName));
builder.Services.AddSingleton<IProgressPhotoProcessor, ProgressPhotoProcessor>();
builder.Services.AddScoped<IBodyMetricService, BodyMetricService>();
builder.Services.AddScoped<IManualOneRepMaxService, ManualOneRepMaxService>();
builder.Services.AddScoped<IWorkoutExportRenderer, MarkdownWorkoutExporter>();
builder.Services.AddScoped<IWorkoutExportRenderer, PdfWorkoutExporter>();

var adminEmail = builder.Configuration["App:AdminEmail"] ?? "";

// Database — use PostgreSQL when DATABASE_URL is set (production / Digital Ocean),
// otherwise fall back to SQLite for local development.
var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? builder.Configuration.GetConnectionString("Postgres");

void ConfigureDatabase(DbContextOptionsBuilder options)
{
    if (!string.IsNullOrEmpty(databaseUrl))
    {
        var pgConnection = FiveThreeOneTracker.Data.AppDbContextFactory.ConvertDatabaseUrl(databaseUrl);
        options.UseNpgsql(pgConnection);
    }
    else
    {
        var dbPath = Path.Combine(builder.Environment.ContentRootPath, "fivethreeone.db");
        var sqliteConnection = builder.Configuration.GetConnectionString("DefaultConnection")
            ?? $"Data Source={dbPath}";
        if (sqliteConnection == "Data Source=fivethreeone.db")
            sqliteConnection = $"Data Source={dbPath}";
        // The shared migration snapshot is scaffolded against PostgreSQL.
        options.UseSqlite(sqliteConnection)
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning));
    }
}

// The scoped DbContext and the factory share one options instance, so the options must be
// registered as a singleton — a singleton factory cannot consume scoped options.
builder.Services.AddDbContext<AppDbContext>(ConfigureDatabase, optionsLifetime: ServiceLifetime.Singleton);
builder.Services.AddDbContextFactory<AppDbContext>(ConfigureDatabase);

// Data Protection \u2014 persist keys to DB so they survive container restarts on DO App Platform.
// Without this, every redeploy generates new keys and invalidates all auth cookies/OAuth state.
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<AppDbContext>()
    .SetApplicationName("FiveThreeOneTracker");

// Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.SignIn.RequireConfirmedAccount = false;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// Google OAuth
builder.Services.AddAuthentication()
    .AddGoogle(options =>
    {
        options.ClientId     = builder.Configuration["Authentication:Google:ClientId"]     ?? "";
        options.ClientSecret = builder.Configuration["Authentication:Google:ClientSecret"] ?? "";
        options.CallbackPath = "/signin-google";

        options.Events.OnRedirectToAuthorizationEndpoint = ctx =>
        {
            var log = ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Auth.Google");
            log.LogInformation("[AUTH] Redirecting to Google authorization endpoint: {Uri}", ctx.RedirectUri);
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };

        options.Events.OnTicketReceived = async ctx =>
        {
            var log = ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Auth.Google");
            log.LogInformation("[AUTH] OnTicketReceived fired");

            var userManager   = ctx.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
            var signInManager = ctx.HttpContext.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>();

            var email       = ctx.Principal?.FindFirstValue(ClaimTypes.Email) ?? "";
            var name        = ctx.Principal?.FindFirstValue(ClaimTypes.Name) ?? email;
            var picture     = ctx.Principal?.FindFirstValue("picture") ?? "";
            var providerKey = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

            log.LogInformation("[AUTH] Google claims — email: {Email}, name: {Name}, providerKey: {Key}",
                string.IsNullOrEmpty(email) ? "(empty)" : email,
                string.IsNullOrEmpty(name)  ? "(empty)" : name,
                string.IsNullOrEmpty(providerKey) ? "(empty)" : providerKey);

            if (string.IsNullOrEmpty(email))
            {
                log.LogWarning("[AUTH] No email in Google principal — aborting sign-in");
                ctx.Fail("No email returned from Google.");
                return;
            }

            // Find or create the user
            var user = await userManager.FindByEmailAsync(email);
            log.LogInformation("[AUTH] FindByEmail result: {Found}", user is null ? "not found — will create" : $"found id={user.Id}");
            if (user is null)
            {
                log.LogInformation("[AUTH] Creating new user for email: {Email}", email);
                user = new ApplicationUser
                {
                    UserName          = email,
                    Email             = email,
                    DisplayName       = name,
                    ProfilePictureUrl = picture,
                    EmailConfirmed    = true,
                    IsEnabled         = true
                };
                var createResult = await userManager.CreateAsync(user);
                if (!createResult.Succeeded)
                {
                    var errors = string.Join(", ", createResult.Errors.Select(e => e.Description));
                    log.LogError("[AUTH] Failed to create user: {Errors}", errors);
                    ctx.Fail("Failed to create user account.");
                    return;
                }
                log.LogInformation("[AUTH] User created successfully, id: {Id}", user.Id);
                var loginResult = await userManager.AddLoginAsync(user, new UserLoginInfo("Google", providerKey, "Google"));
                log.LogInformation("[AUTH] AddLoginAsync succeeded: {Ok}", loginResult.Succeeded);
            }
            else if (!user.IsEnabled)
            {
                log.LogWarning("[AUTH] User {Email} is disabled — sign-in refused", email);
                ctx.Fail("Your account has been disabled. Contact the administrator.");
                return;
            }
            else
            {
                log.LogInformation("[AUTH] Existing user found, IsEnabled: {Enabled}", user.IsEnabled);
                var existingGoogleLogin = (await userManager.GetLoginsAsync(user))
                    .SingleOrDefault(login => login.LoginProvider == "Google");
                if (existingGoogleLogin is not null && !string.Equals(existingGoogleLogin.ProviderKey, providerKey, StringComparison.Ordinal))
                {
                    log.LogWarning("[AUTH] Google subject mismatch for existing user {Email}", email);
                    ctx.Fail("This Google account is not linked to the application account.");
                    return;
                }
                if (existingGoogleLogin is null)
                    await userManager.AddLoginAsync(user, new UserLoginInfo("Google", providerKey, "Google"));
            }

            // Ensure Admin role is assigned if this is the admin account.
            // Doing it here (before SignInAsync) guarantees the role claim lands in the
            // cookie on every login — even if the startup seed ran before this user existed.
            if (!string.IsNullOrEmpty(adminEmail) &&
                string.Equals(email, adminEmail, StringComparison.OrdinalIgnoreCase) &&
                !await userManager.IsInRoleAsync(user, AdminRole))
            {
                await userManager.AddToRoleAsync(user, AdminRole);
                log.LogInformation("[AUTH] Admin role assigned to {Email}", email);
            }

            // Sign in with Identity (issues the application cookie)
            log.LogInformation("[AUTH] Calling SignInAsync for user: {Email}", email);
            await signInManager.SignInAsync(user, isPersistent: true);
            log.LogInformation("[AUTH] SignInAsync completed");

            // We've handled this — redirect to the return URL
            var redirectUri = ctx.Properties?.RedirectUri ?? "/";
            log.LogInformation("[AUTH] Calling HandleResponse and redirecting to: {Uri}", redirectUri);
            ctx.HandleResponse();
            ctx.Response.Redirect(redirectUri);
        };
    });

// Cookie paths for Blazor Server
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath  = "/login";
    options.LogoutPath = "/logout";
});

// Blazor auth
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorizationCore(options =>
{
    options.AddPolicy(ContentEditorPolicy.Name, policy =>
        policy.RequireAssertion(context => ContentEditorPolicy.IsAuthorized(context.User)));
});

// Application services
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<IUserInitService, UserInitService>();
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IBbbMappingService, BbbMappingService>();
builder.Services.AddScoped<IWeightCalculator, WeightCalculator>();
builder.Services.AddScoped<IEstimatedStrengthService, EstimatedStrengthService>();
builder.Services.AddScoped<ICycleService, CycleService>();
builder.Services.AddScoped<ICycleDateResolver, CycleDateResolver>();
builder.Services.Configure<GoogleHealthOptions>(builder.Configuration.GetSection(GoogleHealthOptions.SectionName));
builder.Services.PostConfigure<GoogleHealthOptions>(options =>
{
    options.ClientId = string.IsNullOrWhiteSpace(options.ClientId)
        ? builder.Configuration["Authentication:Google:ClientId"] ?? string.Empty
        : options.ClientId;
    options.ClientSecret = string.IsNullOrWhiteSpace(options.ClientSecret)
        ? builder.Configuration["Authentication:Google:ClientSecret"] ?? string.Empty
        : options.ClientSecret;
});
builder.Services.AddHttpClient("GoogleHealth", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
});
builder.Services.AddScoped<IGoogleHealthAuthorizationService, GoogleHealthAuthorizationService>();
builder.Services.AddScoped<IGoogleHealthApiClient, GoogleHealthApiClient>();
builder.Services.AddScoped<IGoogleHealthSyncService, GoogleHealthSyncService>();
builder.Services.AddScoped<IGoogleHealthConnectionStatusService, GoogleHealthConnectionStatusService>();
builder.Services.AddHostedService<GoogleHealthSyncHostedService>();
builder.Services.AddScoped<IWorkoutService, WorkoutService>();
builder.Services.AddScoped<IProtocolService, ProtocolService>();
builder.Services.AddScoped<IAccessoryService, AccessoryService>();
builder.Services.AddScoped<ILiftService, LiftService>();
builder.Services.AddScoped<IPlateCalculatorService, PlateCalculatorService>();
builder.Services.AddScoped<IPplProgramService, PplProgramService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<PplReminderService>();
builder.Services.AddScoped<WorkoutPushService>();
builder.Services.AddScoped<PplReminderDispatcher>();
builder.Services.AddHostedService<PplReminderHostedService>();
builder.Services.AddHttpClient(PplReminderDispatcher.PushClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddScoped<IPplSessionService, PplSessionService>();
builder.Services.AddScoped<IPplProgressionService, PplProgressionService>();
builder.Services.AddScoped<IPplExerciseSwapService, PplExerciseSwapService>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        // DetailedErrors surfaces the real exception message/stack in circuit logs instead
        // of the generic "An unhandled error has occurred" message. Gate behind an env var
        // so it can be toggled on in production temporarily for diagnosis without a code change.
        options.DetailedErrors = builder.Environment.IsDevelopment()
            || Environment.GetEnvironmentVariable("BLAZOR_DETAILED_ERRORS") == "true";
    });

builder.Services.AddScoped<CircuitHandler, LoggingCircuitHandler>();

builder.Services.AddMudServices();

var app = builder.Build();

// Startup seed: migrate, enable existing users, seed Admin role + owner
using (var scope = app.Services.CreateScope())
{
    var db          = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

    await db.Database.MigrateAsync();
    await PplUpperLowerExerciseCarryover.BackfillAsync(db);

    // Ensure all existing users are enabled (fixes rows defaulted to 0 by migration)
    var disabledUsers = db.Users.Where(u => !u.IsEnabled).ToList();
    foreach (var u in disabledUsers) { u.IsEnabled = true; }
    await db.SaveChangesAsync();

    // Backfill the date anchor for cycles created before health date mapping existed.
    var cyclesWithoutStartDate = await db.Cycles
        .Include(c => c.Weeks)
            .ThenInclude(w => w.Workouts)
        .Where(c => c.StartDate == null)
        .ToListAsync();
    foreach (var cycle in cyclesWithoutStartDate)
        cycle.StartDate = cycle.Weeks.SelectMany(w => w.Workouts).Select(w => w.OccurredOn.Date).OrderBy(d => d).FirstOrDefault(cycle.CreatedAt.Date);
    if (cyclesWithoutStartDate.Count > 0)
        await db.SaveChangesAsync();

    // Seed Admin role
    if (!await roleManager.RoleExistsAsync(AdminRole))
        await roleManager.CreateAsync(new IdentityRole(AdminRole));

    // Assign Admin role to owner if they exist
    var adminUser = await userManager.FindByEmailAsync(adminEmail);
    if (adminUser is not null && !await userManager.IsInRoleAsync(adminUser, AdminRole))
        await userManager.AddToRoleAsync(adminUser, AdminRole);
}

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapGet("/robots.txt", (HttpContext context, IConfiguration configuration) =>
{
    var baseUrl = SiteContentSeo.ResolveBaseUrl(
        configuration["Seo:BaseUrl"],
        $"{context.Request.Scheme}://{context.Request.Host}");
    return Results.Text(SiteContentSeo.BuildRobotsTxt(baseUrl), "text/plain");
});

app.MapGet("/sitemap.xml", async (
    HttpContext context, IConfiguration configuration, AppDbContext db, CancellationToken cancellationToken) =>
{
    var baseUrl = SiteContentSeo.ResolveBaseUrl(
        configuration["Seo:BaseUrl"],
        $"{context.Request.Scheme}://{context.Request.Host}");
    var publishedContent = await db.SiteContents.AsNoTracking()
        .Where(item => item.Status == SiteContentStatus.Published)
        .ToListAsync(cancellationToken);
    return Results.Content(SiteContentSitemap.Build(baseUrl, publishedContent), "application/xml", System.Text.Encoding.UTF8);
});

app.MapStaticAssets();
app.MapPost("/api/workout-reminders/action", async (WorkoutPushAction request, PplReminderService reminders, CancellationToken cancellationToken) =>
{
    // The random occurrence ID is delivered only in the encrypted push and expires with the local workout day.
    if (request.OccurrenceId == Guid.Empty || request.Action is not ("dismiss" or "keep"))
        return Results.BadRequest("Invalid workout reminder action.");

    return await reminders.ChangeFromPushAsync(request.OccurrenceId, request.Action == "keep", cancellationToken)
        ? Results.NoContent() : Results.NotFound("This workout reminder has expired.");
}).AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Auth endpoints

// Kick off the Google OAuth flow — sign-in completion is handled inside OnTicketReceived
app.MapGet("/challenge/{provider}", async (string provider, string? returnUrl, HttpContext ctx, ILoggerFactory lf) =>
{
    var log = lf.CreateLogger("Auth.Challenge");
    returnUrl ??= "/";
    log.LogInformation("[AUTH] /challenge/{Provider} called, returnUrl={ReturnUrl}, scheme={Scheme}",
        provider, returnUrl, ctx.Request.Scheme);
    var props = new AuthenticationProperties { RedirectUri = returnUrl };
    await ctx.ChallengeAsync(provider, props);
    log.LogInformation("[AUTH] ChallengeAsync issued, response status: {Status}", ctx.Response.StatusCode);
});

app.MapGet("/health/google/connect", (HttpContext ctx, IGoogleHealthAuthorizationService healthAuth) =>
{
    var userId = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (userId is null)
        return Results.Challenge(new AuthenticationProperties { RedirectUri = "/health/google/connect" });

    var returnUrl = ctx.Request.Query["returnUrl"].ToString();
    return Results.Redirect(healthAuth.CreateAuthorizationUrl(ctx, userId, returnUrl));
}).RequireAuthorization();

app.MapGet("/health/google/callback", async (HttpContext ctx, string? code, string? state,
    IGoogleHealthAuthorizationService healthAuth, ILoggerFactory lf) =>
{
    var failureReference = Guid.NewGuid().ToString("N")[..12];
    var log = lf.CreateLogger("GoogleHealth.OAuth");
    try
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            throw new InvalidOperationException("Google did not return a valid authorization response.");

        if (ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is null)
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/health/google/connect" });

        await healthAuth.CompleteAsync(ctx, code, state);
        return Results.Redirect("/settings");
    }
    catch (Exception ex)
    {
        log.LogError(ex, "Google Health authorization failed. FailureReference={FailureReference}", failureReference);
        return Results.Redirect($"/settings?healthError=authorization_failed&healthErrorRef={failureReference}");
    }
}).RequireAuthorization();

app.MapGet("/logout", async (SignInManager<ApplicationUser> signInManager, HttpContext ctx) =>
{
    await signInManager.SignOutAsync();
    ctx.Response.Redirect("/login");
});

// Progress photos live in the database. This is a plain HTTP endpoint rather than a Razor
// component, so the owner is read from the request principal, not the component auth state.
app.MapGet("/api/progress-photos/{id:int}", async (
    int id, bool? thumb, HttpContext ctx, IBodyMetricService bodyMetrics, CancellationToken ct) =>
{
    var userId = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

    var photo = await bodyMetrics.OpenPhotoAsync(id, thumb ?? false, userId, ct);
    return photo is null
        ? Results.NotFound()
        : Results.Bytes(photo.Value.Content, photo.Value.ContentType);
}).RequireAuthorization();

// Client-side error reporting — mobile browsers have no accessible console, so JS errors
// (window.onerror / unhandledrejection) are POSTed here and logged server-side.
app.MapPost("/api/client-log", (ClientLogEntry entry, HttpContext ctx, ILoggerFactory lf) =>
{
    var log = lf.CreateLogger("Client.Error");
    var ua = ctx.Request.Headers.UserAgent.ToString();
    log.LogError(
        "[CLIENT] {Message} | Source={Source} Line={Line}:{Col} | Url={Url} | UA={UserAgent} | Stack={Stack}",
        entry.Message, entry.Source, entry.Line, entry.Column, entry.Url, ua, entry.Stack);
    return Results.Ok();
});

app.Run();

record ClientLogEntry(string Message, string? Source, int? Line, int? Column, string? Url, string? Stack);
