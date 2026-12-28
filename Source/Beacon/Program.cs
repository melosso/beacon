using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.RateLimiting;
using Beacon;
using Beacon.Api;
using Beacon.Configuration;
using Beacon.Core.Security;
using Beacon.Core.Services;
using Beacon.Middleware;
using Beacon.Security;
using Beacon.Storage;
using Beacon.Tokens;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Serilog;

// Ensure log directory exists
var logDirectory = Path.Combine(Directory.GetCurrentDirectory(), "log");
if (!Directory.Exists(logDirectory))
{
    Directory.CreateDirectory(logDirectory);
}

// Configure Serilog from appsettings.json
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .SetBasePath(Directory.GetCurrentDirectory())
        .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
        .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production"}.json", optional: true)
        .Build())
    .CreateLogger();

try
{
    var version = typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion?.Split('+')[0] ?? "0.0.0";
    var isCli = Beacon.Cli.BeaconCli.IsCommand(args);
    if (!isCli)
    {
        Log.Information("");
        Log.Information("Beacon {Version} - Consent and opt-out management built on .NET", version);
        Log.Information("");
        Log.Debug("Host {Host} ({OS}, .NET {DotNet})", Environment.MachineName, Environment.OSVersion.Platform, Environment.Version);
    }

    // Real environment variables win over .env; .env wins over appsettings.json.
    foreach (var dir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }.Distinct())
        EnvironmentSetting.LoadEnvFile(Path.Combine(dir, ".env"));

    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();

    // Initialize EncryptionService first (reads ENCRYPTION_KEY from environment)
    var encryptionService = new EncryptionService(builder.Environment.ContentRootPath);

    builder.Configuration.AddInMemoryCollection(ResolveSettingAliases(builder.Configuration));

    // Read only; nothing is written back until the keys below pass validation.
    var config = builder.Configuration.GetSection("Beacon");
    var databaseProvider = config["DatabaseProvider"] ?? "sqlite";
    var decryptedConfig = ConfigurationEncryptor.ReadSensitiveValues(builder.Configuration, encryptionService, databaseProvider);

    // Read configuration values (use decrypted values where available)
    var connectionString = decryptedConfig.GetValueOrDefault("ConnectionString", config["ConnectionString"] ?? "Data Source=Beacon.db");
    if (isCli)
        return await Beacon.Cli.BeaconCli.RunAsync(args, databaseProvider, connectionString);
    var signingKey = decryptedConfig.GetValueOrDefault("SigningKey") ?? throw new InvalidOperationException("SIGNING_KEY is not set.");
    var encryptionKey = decryptedConfig.GetValueOrDefault("EncryptionKey") ?? throw new InvalidOperationException("ENCRYPTION_KEY is not set.");
    var pepper = decryptedConfig.GetValueOrDefault("Pepper") ?? throw new InvalidOperationException("PEPPER is not set.");
    var adminApiKey = decryptedConfig.GetValueOrDefault("AdminApiKey") ?? throw new InvalidOperationException("ADMIN_API_KEY is not set.");
    var tokenExpiryDays = int.TryParse(config["TokenExpiryDays"], out var days) ? days : 30;
    var trustForwardedHeaders = config.GetValue<bool>("TrustForwardedHeaders", false);
    var enforceHttps = config.GetValue<bool>("EnforceHttps", false);
    var disableEmailNotifications = config.GetValue<bool>("DisableEmailNotifications", false);
    var publicUrl = config["PublicUrl"];
    var userAuthentication = config["UserAuthentication"] ?? "";

    // Host routing configuration
    var hostOptions = HostRoutingOptionsFactory.Create(builder.Configuration);
    builder.Services.AddSingleton(hostOptions);

    // Resolves public base URL for absolute email links. Priority: Beacon:PublicUrl > Beacon:ApiHosts (https) > request-derived.
    var resolvedPublicUrl = !string.IsNullOrWhiteSpace(publicUrl)
        ? publicUrl.TrimEnd('/')
        : hostOptions.ApiHosts.FirstOrDefault() is { } apiHost
            ? $"https://{apiHost.TrimEnd('/')}"
            : null;

    // Instance-level options (sourced from appsettings, not the db)
    var instanceOptions = new Beacon.Core.Services.InstanceOptions
    {
        DisableEmailNotifications = disableEmailNotifications,
        DemoMode = config.GetValue<bool>("DemoMode", false),
        PublicUrl = resolvedPublicUrl
    };
    builder.Services.AddSingleton(instanceOptions);

    var hasPlaceholderKeys = new[] { signingKey, encryptionKey, pepper, adminApiKey }.Any(IsInsecureDefault);

    // Configure Kestrel to listen on both API and Admin ports
    builder.WebHost.ConfigureKestrel(options =>
    {
        // The Server header discloses the web server.
        options.AddServerHeader = false;
        foreach (var port in new[] { hostOptions.ApiPort, hostOptions.AdminPort })
        {
            if (hasPlaceholderKeys) options.ListenLocalhost(port);
            else options.ListenAnyIP(port);
        }
    });

    // Security validation
    if (!builder.Environment.IsDevelopment())
    {
        // Configuration mistake, not a crash: report every bad key
        var keyProblems = new[]
        {
            DescribeKeyProblem(signingKey, "SIGNING_KEY"),
            DescribeKeyProblem(encryptionKey, "ENCRYPTION_KEY"),
            DescribeKeyProblem(pepper, "PEPPER"),
            DescribeKeyProblem(adminApiKey, "ADMIN_API_KEY"),
        }.OfType<string>().ToArray();

        if (keyProblems.Length > 0)
        {
            Log.Fatal("Startup aborted. Invalid keys:");
            foreach (var problem in keyProblems)
                Log.Fatal("  - {Problem}", problem);
            Log.Fatal("Generate each key with: openssl rand -base64 32");
            return 1;
        }

        // A request-derived link base is set by the client's Host header.
        if (resolvedPublicUrl is null)
        {
            Log.Fatal("Startup aborted. Set PUBLIC_URL or API_HOSTS: email links require a fixed base URL.");
            return 1;
        }
    }
    else if (hasPlaceholderKeys)
    {
        Log.Warning("Keys contain placeholder values. Beacon accepts connections from this machine only. Set the keys in .env to allow other machines.");
    }

    string[] publicUrlHost = Uri.TryCreate(resolvedPublicUrl, UriKind.Absolute, out var publicUri) ? [publicUri.Host] : [];
    string[] allowedHosts = builder.Configuration["AllowedHosts"] is { Length: > 0 } configuredHosts and not "*"
        ? configuredHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : [.. hostOptions.ApiHosts.Concat(hostOptions.AdminHosts).Concat(publicUrlHost).Concat(["localhost", "127.0.0.1", "[::1]"]).Distinct(StringComparer.OrdinalIgnoreCase)];
    // Reject other hosts before a handler reads Request.Host.
    builder.Services.PostConfigure<Microsoft.AspNetCore.HostFiltering.HostFilteringOptions>(o =>
    {
        o.AllowedHosts = allowedHosts;
        // The default rejection page is an ASP.NET signature: rejected hosts get an empty 400.
        o.IncludeFailureMessage = false;
    });

    // Encryption at rest is a production concern; in Development it only dirties the working tree.
    if (!builder.Environment.IsDevelopment())
        ConfigurationEncryptor.PersistEncrypted(
            builder.Environment.ContentRootPath, encryptionService, decryptedConfig);

    var normalizedSigningKey = NormalizeKey(signingKey, 32);
    JwtAuthHandler.UseInstanceCookieName(Convert.FromBase64String(normalizedSigningKey), !builder.Environment.IsDevelopment());
    // Session JWTs get their own key: consent links sign with the raw key, and an HMAC must not verify in both formats.
    var sessionSigningKey = System.Security.Cryptography.HMACSHA256.HashData(Convert.FromBase64String(normalizedSigningKey), "beacon-session"u8);
    var normalizedEncryptionKey = NormalizeKey(encryptionKey, 32);

    builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(o =>
        o.ShutdownTimeout = TimeSpan.FromSeconds(30));

    // Service Registration
    builder.Services.AddBeaconStorage(databaseProvider, connectionString);

    builder.Services.AddSingleton(new TokenOptions
    {
        SigningKey = normalizedSigningKey,
        ExpiryDays = tokenExpiryDays,
        PayloadEncryptionKey = normalizedEncryptionKey
    });

    builder.Services.AddSingleton<TokenGenerator>(sp =>
        new TokenGenerator(sp.GetRequiredService<TokenOptions>()));

    builder.Services.AddSingleton<TokenValidator>(sp =>
        new TokenValidator(sp.GetRequiredService<TokenOptions>()));

    builder.Services.AddSingleton(new Encryptor(normalizedEncryptionKey));
    builder.Services.AddSingleton<EncryptionService>(encryptionService);
    builder.Services.AddSingleton(new EmailHasher(pepper));

    builder.Services.AddScoped<UserRepository>();
    builder.Services.AddScoped<BucketRepository>();
    builder.Services.AddScoped<IConsentRepository, ConsentRepository>();
    builder.Services.AddScoped<ConsentService>();
    builder.Services.AddScoped<TokenUsageRepository>();
    builder.Services.AddScoped<IWebhookRepository, WebhookRepository>();
    builder.Services.AddSingleton<AdminNotificationService>();
    builder.Services.AddSingleton<WebhookDeliveryQueue>();
    builder.Services.AddScoped<IWebhookService, WebhookService>();
    builder.Services.AddHostedService<Beacon.Api.WebhookDeliveryService>();

    builder.Services.AddScoped<ISubmissionFormRepository, SubmissionFormRepository>();
    builder.Services.AddScoped<SubmissionFormService>();
    builder.Services.AddSingleton<SubmissionRateLimiter>();
    builder.Services.AddSingleton<LoginLockout>();
    var outboundNetwork = new OutboundNetwork(config.GetValue<bool>("AllowPrivateNetwork", false));
    builder.Services.AddSingleton(outboundNetwork);
    builder.Services.AddSingleton(new OidcClient(outboundNetwork.AllowPrivateNetwork));

    // Keyed on RemoteIpAddress, which UseForwardedHeaders resolves from trusted proxies only.
    // Reading X-Forwarded-For here would let any client pick its own bucket.
    var requestsPerMinute = config.GetValue("RateLimitPerMinute", 1500) is > 0 and var limit ? limit : 1500;
    // Global per-client budget. The RateLimit response headers read its statistics.
    var globalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => Partition(context, "global", requestsPerMinute));
    builder.Services.AddRateLimiter(rateLimiter =>
    {
        rateLimiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        rateLimiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
            globalLimiter,
            PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Request.Path.StartsWithSegments("/api/admin/auth", StringComparison.OrdinalIgnoreCase)
                    ? Partition(context, "auth", 10)
                    : RateLimitPartition.GetNoLimiter("auth:skip")));

        // Bulk reads decrypt whole buckets: endpoints opt in with RequireRateLimiting("export").
        rateLimiter.AddPolicy("export", context => Partition(context, "export", 10));
        // Record reads decrypt at most one page of 1000.
        rateLimiter.AddPolicy("records", context => Partition(context, "records-page", 120));
        rateLimiter.AddPolicy("batch", context => Partition(context, "batch", 60));

        rateLimiter.OnRejected = async (context, ct) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();
            AddRateLimitHeaders(context.HttpContext);

            await context.HttpContext.Response.WriteAsJsonAsync(ApiError.ForStatus(StatusCodes.Status429TooManyRequests), ct);
        };
    });

    RateLimitPartition<string> Partition(HttpContext context, string scope, int permitLimit)
    {
        var clientIp = context.Connection.RemoteIpAddress;

        // A same-host reverse proxy makes every request look like loopback, so only skip in Development.
        if (builder.Environment.IsDevelopment() && (clientIp is null || IPAddress.IsLoopback(clientIp)))
            return RateLimitPartition.GetNoLimiter($"{scope}:loopback");

        return RateLimitPartition.GetFixedWindowLimiter(
            $"{scope}:{SubmissionRateLimiter.GetClientIp(context)}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1)
            });
    }

    // IETF RateLimit fields (draft-ietf-httpapi-ratelimit-headers) for the global per-client budget.
    void AddRateLimitHeaders(HttpContext context)
    {
        // Development loopback requests have no limiter: its statistics report long.MaxValue permits.
        if (globalLimiter.GetStatistics(context) is not { CurrentAvailablePermits: var remaining } || remaining > requestsPerMinute) return;
        context.Response.Headers["RateLimit-Policy"] = $"\"global\";q={requestsPerMinute};w=60";
        context.Response.Headers["RateLimit"] = $"\"global\";r={remaining}";
    }

    // SystemConfiguration: singleton cache loaded lazily from DB on first use
    builder.Services.AddSingleton<ISystemConfigurationService>(sp =>
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        var entity = db.SystemConfigurations.Find(1);
        var systemConfig = entity is not null
            ? SystemConfigStore.Read(entity.Configuration)
            : new SystemConfig();
        return new SystemConfigurationService(sp.GetRequiredService<IServiceScopeFactory>(), systemConfig);
    });

    // BrandIdentities: singleton cache loaded from DB on startup
    builder.Services.AddSingleton<BrandIdentityService>(sp =>
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        var service = new BrandIdentityService(sp.GetRequiredService<IServiceScopeFactory>());
        var identities = db.BrandIdentities
            .Include(i => i.BucketMappings)
            .OrderBy(i => i.IsDefault ? 0 : 1)
            .ThenBy(i => i.Name)
            .ToList();
        service.LoadInitialCache(identities);
        return service;
    });

    // Caching: resolved after SystemConfiguration is registered
    builder.Services.AddSingleton<IBeaconCacheService>(sp =>
    {
        var sysConfig = sp.GetRequiredService<ISystemConfigurationService>().Get();
        if (sysConfig.EnableCaching)
        {
            var memCache = sp.GetRequiredService<IMemoryCache>();
            return new Beacon.Services.MemoryBeaconCacheService(
                memCache,
                TimeSpan.FromSeconds(sysConfig.CacheTtlSeconds));
        }
        return new NullBeaconCacheService();
    });

    builder.Services.AddResponseCompression(options => options.EnableForHttps = true);
    builder.Services.AddMemoryCache(options => options.SizeLimit = 10_000);

    // Object storage: factory selects provider based on SystemConfiguration
    builder.Services.AddSingleton<IObjectStorageService>(sp =>
    {
        var sysConfig = sp.GetRequiredService<ISystemConfigurationService>().Get();
        return sysConfig is { ObjectStorage: true, ObjectStorageProvider: "s3" or "r2" or "minio" }
            ? ActivatorUtilities.CreateInstance<Beacon.Storage.S3ObjectStorageService>(sp)
            : ActivatorUtilities.CreateInstance<Beacon.Storage.LocalObjectStorageService>(sp);
    });

    builder.Services.AddHttpClient();
    builder.Services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = "CompositeScheme";
            options.DefaultChallengeScheme = "CompositeScheme";
            options.DefaultForbidScheme = "CompositeScheme";
        })
        .AddApiKeyAuth(options =>
        {
            options.AdminApiKey = adminApiKey;
            options.UserAuthentication = userAuthentication;
        })
        .AddJwtAuth(options =>
        {
            options.SigningKey = sessionSigningKey;
            options.UserAuthentication = userAuthentication;
        })
        .AddPolicyScheme("CompositeScheme", "API Key or JWT", options =>
        {
            options.ForwardDefaultSelector = JwtAuthExtensions.SelectScheme;
        });

    // Antiforgery tokens on open preference pages survive restarts and work across instances that share .core.
    builder.Services.AddDataProtection()
        .SetApplicationName("Beacon")
        .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(encryptionService.CertificatesPath, "keys")));
    builder.Services.AddAntiforgery();
    builder.Services.AddAuthorization(options =>
    {
        options.AddPolicy("Admin", policy => policy.RequireAssertion(ctx =>
            ctx.User.IsInRole("admin") || ctx.User.HasClaim("beacon:permission", "_all")));

        foreach (var (policyName, scope) in new[]
        {
            ("ConsentRead",      "consent:read"),
            ("ConsentWrite",     "consent:write"),
            ("TokensWrite",      "tokens:write"),
            ("BucketsRead",      "buckets:read"),
            ("BucketsWrite",     "buckets:write"),
            ("SubmissionsRead",  "submissions:read"),
            ("SubmissionsWrite", "submissions:write"),
            ("AuditRead",        "audit:read"),
            ("WebhooksRead",     "webhooks:read"),
            ("WebhooksWrite",    "webhooks:write"),
        })
        {
            var capturedScope = scope;
            options.AddPolicy(policyName, p => p.RequireAssertion(ctx =>
                ctx.User.IsInRole("admin") ||
                ctx.User.IsInRole("user") ||
                ctx.User.HasClaim("beacon:permission", "_all") ||
                ctx.User.HasClaim("beacon:permission", capturedScope)));
        }

        options.AddPolicy("ConsentExport", p => p.RequireAssertion(ctx => ApiKeyEndpoints.CanExportConsent(ctx.User)));
    });
    builder.Services.AddEndpointsApiExplorer();

    builder.Services.AddBeaconOpenApi();

    // CORS Configuration
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("Default", policy =>
        {
            var origins = new List<string>
            {
                // Localhost origins (development)
                "http://localhost:5000",
                "http://localhost:5001",
                "http://127.0.0.1:5000",
                "http://127.0.0.1:5001"
            };

            // Add configured allowed origins
            var allowedOrigins = config["AllowedOrigins"];
            if (!string.IsNullOrWhiteSpace(allowedOrigins))
            {
                foreach (var origin in allowedOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    origins.Add(origin);
                }
            }

            // Add admin hosts as origins (https by default)
            var adminHosts = config["AdminHosts"];
            if (!string.IsNullOrWhiteSpace(adminHosts))
            {
                foreach (var host in adminHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    origins.Add($"https://{host}");
                    // Credentialed plain-http origins are Development-only; list others in AllowedOrigins.
                    if (builder.Environment.IsDevelopment()) origins.Add($"http://{host}");
                }
            }

            // Add API hosts as origins
            var apiHosts = config["ApiHosts"];
            if (!string.IsNullOrWhiteSpace(apiHosts))
            {
                foreach (var host in apiHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    origins.Add($"https://{host}");
                    if (builder.Environment.IsDevelopment()) origins.Add($"http://{host}");
                }
            }

            policy.WithOrigins(origins.Distinct().ToArray())
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials(); // Required for cross-origin cookie (admin port → API port)
        });

        // Permissive policy for public submission endpoints (it'll validate origins by checking the submission form's allowed origins)
        options.AddPolicy("PublicSubmission", policy =>
        {
            policy.AllowAnyOrigin()
                  .AllowAnyMethod()
                  .AllowAnyHeader();
        });
    });

    // Forwarded Headers configuration (for reverse proxy)
    if (trustForwardedHeaders)
    {
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor |
                                    ForwardedHeaders.XForwardedProto |
                                    ForwardedHeaders.XForwardedHost;

            options.AllowedHosts = allowedHosts;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            var knownProxies = config["KnownProxies"];
            if (!string.IsNullOrWhiteSpace(knownProxies))
            {
                foreach (var entry in knownProxies.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (System.Net.IPNetwork.TryParse(entry, out var network))
                        options.KnownIPNetworks.Add(network);
                    else if (System.Net.IPAddress.TryParse(entry, out var address))
                        options.KnownProxies.Add(address);
                    else
                        Log.Warning("Ignoring unparseable Beacon:KnownProxies entry {Entry}", entry);
                }
            }
            else
            {
                // Default to private/loopback peers: a proxy on the same host or docker network.
                // Without this any client could spoof X-Forwarded-For and X-Forwarded-Host.
                foreach (var cidr in new[]
                    { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "::1/128", "fc00::/7" })
                {
                    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
                }
                Log.Information("Beacon:KnownProxies is unset; trusting forwarded headers from private and loopback peers only");
            }
        });
    }

    var app = builder.Build();

    // Database Initialization
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        DatabaseMigrator.Initialize(db);
    }
    Log.Information("Database: {Provider} ({Target})", databaseProvider, DescribeDatabaseTarget(connectionString));

    // Add Serilog request logging
    app.UseSerilogRequestLogging();

    // Exception handler runs before CORS so error responses still get CORS headers
    app.UseExceptionHandler(error => error.Run(async context =>
    {
        // Malformed request bodies are client errors; Development rethrows them from parameter binding.
        var badRequest = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error
            as Microsoft.AspNetCore.Http.BadHttpRequestException;
        if (badRequest is null)
        {
            if (context.Request.Path.StartsWithSegments("/api"))
                await ApiError.WriteServerErrorAsync(context);
            else
                await ErrorPage.WriteAsync(context, StatusCodes.Status500InternalServerError);
            return;
        }
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await ErrorPage.WriteAsync(context, badRequest.StatusCode);
            return;
        }
        context.Response.StatusCode = badRequest.StatusCode;
        await context.Response.WriteAsJsonAsync(new ApiError(ApiErrorCode.InvalidRequest, "Invalid request body. Send valid JSON or form data."));
    }));

    // Error statuses without a body: an ApiError on API paths, the error page elsewhere.
    app.UseStatusCodePages(async context =>
    {
        var http = context.HttpContext;
        if (http.Request.Path.StartsWithSegments("/api"))
        {
            // Unauthenticated requests to unknown API paths or methods return 401 to prevent route enumeration.
            var unmatched = http.GetEndpoint() is null || http.Response.StatusCode == StatusCodes.Status405MethodNotAllowed;
            if (unmatched && http.User.Identity?.IsAuthenticated != true)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                http.Response.Headers.Remove("Allow");
                http.Response.Headers.WWWAuthenticate = "Bearer";
            }
            await http.Response.WriteAsJsonAsync(ApiError.ForStatus(http.Response.StatusCode));
            return;
        }
        await ErrorPage.WriteAsync(http, http.Response.StatusCode);
    });

    // Must run before rate limiting and host routing: both key off the resolved client IP / host.
    if (trustForwardedHeaders)
    {
        app.UseForwardedHeaders();
    }
    else
    {
        var proxyWarned = 0;
        app.Use((context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Forwarded-For") && Interlocked.Exchange(ref proxyWarned, 1) == 0)
                Log.Warning("Requests include X-Forwarded-For and TRUST_FORWARDED_HEADERS is off. Clients behind a proxy share one rate limit. Set TRUST_FORWARDED_HEADERS=true and KNOWN_PROXIES.");
            return next(context);
        });
    }

    // Baseline security headers. Admin UI pages add AdminCsp; the submission embed sets its own frame-ancestors.
    app.Use(async (context, next) =>
    {
        var headers = context.Response.Headers;
        headers.TryAdd("X-Content-Type-Options", "nosniff");
        headers.TryAdd("Referrer-Policy", "no-referrer");
        headers.TryAdd("X-Frame-Options", "DENY");
        headers.TryAdd("Permissions-Policy", "geolocation=(), microphone=(), camera=()");
        // API responses contain personal data: no browser or proxy cache.
        if (context.Request.Path.StartsWithSegments("/api"))
            headers.TryAdd("Cache-Control", "no-store");
        await next();
    });

    app.UseCors("Default");

    app.UseRateLimiter();
    app.Use((context, next) =>
    {
        AddRateLimitHeaders(context);
        return next(context);
    });

    // Middleware pipeline
    if (enforceHttps)
    {
        app.UseHttpsRedirection();
        app.UseHsts();
    }

    app.UseHostRouting();
    // Files and the /admin shell only: compressing a response with a secret leaks it over HTTPS (BREACH).
    app.UseWhen(
        context => context.Request.Path is var path && (path == "/admin" || path.StartsWithSegments("/js") || path.StartsWithSegments("/css") || path.StartsWithSegments("/lib")),
        branch => branch.UseResponseCompression());
    app.UseStaticFiles(new StaticFileOptions
    {
        ContentTypeProvider = Beacon.Middleware.StaticAssets.ContentTypes,
        OnPrepareResponse = ctx =>
        {
            var ext = Path.GetExtension(ctx.File.Name).ToLowerInvariant();
            if (ext is ".js" or ".css" or ".html")
                ctx.Context.Response.Headers.CacheControl = "no-cache";
        }
    });
    app.UseAuthentication();
    var trustedOrigins = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>>()
        .Value.GetPolicy("Default")!.Origins;
    app.Use((context, next) =>
    {
        if (OriginGuard.Allows(context.Request, trustedOrigins))
            return next(context);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return context.Response.WriteAsJsonAsync(ApiError.ForStatus(StatusCodes.Status403Forbidden));
    });
    app.UseAuthorization();

    app.UseAntiforgery();

    // Endpoint Mapping
    app.MapOpenApi(); // Maps /openapi/v1.json
    app.MapConsentEndpoints();
    app.MapAdminEndpoints();
    app.MapAuthEndpoints();
    app.MapOidcEndpoints();
    app.MapUserEndpoints();
    app.MapApiKeyEndpoints();
    app.MapSubmissionEndpoints();

    // Health check endpoint
    app.MapGet("/health", async (BeaconDbContext db) =>
    {
        try
        {
            // Test database connectivity
            await db.Database.CanConnectAsync();
            return Results.Ok(new { status = "healthy", timestamp = DateTime.UtcNow });
        }
        catch
        {
            return Results.Json(new { status = "unhealthy", timestamp = DateTime.UtcNow }, statusCode: 503);
        }
    }).ExcludeFromDescription();

    var jwtSigningKeyBytes = sessionSigningKey;

    var webRoot = app.Environment.WebRootPath;
    app.MapGet("/robots.txt", () => Results.File(Path.Combine(webRoot, "robots.txt"), "text/plain"))
        .ExcludeFromDescription();

    // UI Endpoints (access controlled by HostRoutingMiddleware)
    app.MapGet("/admin", async context =>
    {
        if (!IsAuthenticated(context, jwtSigningKeyBytes))
        {
            context.Response.Redirect("/admin/login");
            return;
        }
        context.Response.ContentType = "text/html";
        context.Response.Headers.ContentSecurityPolicy = AdminCsp(context);
        var adminDir = Path.Combine(webRoot, "admin");
        string[] parts =
        [
            "_shell.html",
            "views/overview.html",
            "views/subscriptions.html",
            "views/bucket.html",
            "views/new-token.html",
            "views/new-bucket.html",
            "views/submissions.html",
            "views/submission-create.html",
            "views/submission-preview.html",
            "views/workflow.html",
            "views/audit.html",
            "views/settings.html",
            "modals/bucket-settings.html",
            "modals/bucket-mgmt.html",
            "modals/permissions.html",
            "modals/system-settings.html",
            "modals/share-audit.html",
            "modals/users-apikeys.html",
            "modals/brand-identity.html",
            "_footer.html",
        ];
        var ct = context.RequestAborted;
        foreach (var part in parts)
            await context.Response.WriteAsync(
                await File.ReadAllTextAsync(Path.Combine(adminDir, part), ct), ct);
    }).ExcludeFromDescription();

    async Task ServeLoginPage(HttpContext context, ISystemConfigurationService configService)
    {
        var ct = context.RequestAborted;
        var html = await File.ReadAllTextAsync(Path.Combine(webRoot, "login.html"), ct);
        var cfg = configService.Get();
        if (cfg.LoginFooterEnabled && !string.IsNullOrWhiteSpace(cfg.LoginFooter))
            html = html.Replace("<!-- LOGIN_FOOTER_PLACEHOLDER -->", LoginFooterParser.ParseMarkdown(cfg.LoginFooter));
        html = html.Replace("<!-- LOGIN_PROMO_BAR_PLACEHOLDER -->",
            cfg.PromoBarEnabled && cfg.PromoBarShowOnLogin && !string.IsNullOrWhiteSpace(cfg.PromoBar)
                ? $"<div class=\"promo-bar\" id=\"promoBar\" role=\"region\" aria-label=\"Announcement\"><div class=\"promo-bar-inner\"><div class=\"promo-bar-content\">{LoginFooterParser.ParseMarkdown(cfg.PromoBar)}</div>" +
                  (cfg.PromoBarDismissable
                      ? "<button type=\"button\" class=\"promo-bar-close\" aria-label=\"Dismiss announcement\" data-click=\"dismissPromoBar\"><svg viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" aria-hidden=\"true\"><path d=\"M18 6L6 18M6 6l12 12\"/></svg></button>"
                      : "") +
                  "</div></div>"
                : string.Empty);
        context.Response.ContentType = "text/html";
        context.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
        context.Response.Headers.Append("Pragma", "no-cache");
        context.Response.Headers.ContentSecurityPolicy = AdminCsp(context);
        await context.Response.WriteAsync(html, ct);
    }

    app.MapGet("/admin/login", async (HttpContext context, ISystemConfigurationService configService) =>
    {
        if (IsAuthenticated(context, jwtSigningKeyBytes))
        {
            context.Response.Redirect("/admin");
            return;
        }
        await ServeLoginPage(context, configService);
    }).ExcludeFromDescription();

    app.MapGet("/admin/logout", ServeLoginPage).ExcludeFromDescription();

    app.MapGet("/admin/config.js", (HttpContext context) =>
    {
        var (apiBase, publicUrl) = ResolveApiOrigins(context);
        var config = context.RequestServices.GetRequiredService<ISystemConfigurationService>().Get();
        var js = string.Join("\n", [
            $"const API_BASE = {JsonSerializer.Serialize(apiBase)};",
            $"const PUBLIC_URL = {JsonSerializer.Serialize(publicUrl)};",
            $"const DEFAULT_EXPIRY_DAYS = {tokenExpiryDays};",
            $"const DEFAULT_LANGUAGE = {JsonSerializer.Serialize(config.DefaultLanguage)};",
            $"const DISABLE_EMAIL_NOTIFICATIONS = {(disableEmailNotifications ? "true" : "false")};",
            $"const USER_AUTH_METHOD = {JsonSerializer.Serialize(config.RequireUserSignIn && userAuthentication == "both" ? "user" : userAuthentication)};"
        ]);

        context.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
        context.Response.Headers.Append("Expires", "0");
        context.Response.Headers.Append("X-Content-Type-Options", "nosniff");

        return Results.Content(js, "application/javascript");
    }).ExcludeFromDescription();

    // Only routes whose path differs from the file on disk. Everything else under wwwroot
    // (favicon, robots.txt, css, fonts, js/*.js) is already served by UseStaticFiles above.
    app.MapGet("/openapi", ctx =>
    {
        ctx.Response.Headers.ContentSecurityPolicy = AdminCsp(ctx, allowInlineStyles: true, trustedTypes: false);
        return ServeFile(ctx, Path.Combine(webRoot, "openapi.html"), "text/html");
    }).ExcludeFromDescription();

    app.MapGet("/js/admin.js", async (HttpContext context) =>
    {
        var parts = new[]
        {
            "core", "sidebar", "views", "records", "tokens",
            "webhooks", "submissions", "settings", "data-policies",
            "system-modals", "branding",
        };
        var ct = context.RequestAborted;
        context.Response.ContentType = "application/javascript";
        context.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
        foreach (var part in parts)
        {
            var path = Path.Combine(webRoot, "js", "admin", $"{part}.js");
            await context.Response.WriteAsync(await File.ReadAllTextAsync(path, ct), ct);
        }
    }).ExcludeFromDescription();

    app.MapGet("/", async context =>
    {
        var routingOptions = context.RequestServices.GetRequiredService<HostRoutingOptions>();
        var host = context.Request.Host.Host.ToLowerInvariant();
        var port = context.Connection.LocalPort;

        // Determine if this is an admin context
        bool isAdminContext;
        if (routingOptions.UseHostBasedRouting &&
            (routingOptions.AdminHosts.Contains(host) || routingOptions.ApiHosts.Contains(host) ||
             host == "localhost" || host == "127.0.0.1"))
        {
            isAdminContext = routingOptions.AdminHosts.Contains(host) ||
                             host == "localhost" || host == "127.0.0.1";
        }
        else
        {
            // Port-based (or unknown host fallback): use port to determine context
            isAdminContext = port == routingOptions.AdminPort;
        }

        if (isAdminContext)
        {
            context.Response.Redirect("/admin");
        }
        else
        {
            await ErrorPage.WriteAsync(context, StatusCodes.Status404NotFound);
        }
    }).ExcludeFromDescription();

    if (!PortsFree((hostOptions.ApiPort, "API_PORT"), (hostOptions.AdminPort, "ADMIN_PORT")))
        return 1;

    Log.Information("Application is hosted on the following URLs:");
    Log.Information("   API:   http://localhost:{ApiPort}", hostOptions.ApiPort);
    Log.Information("   Admin: http://localhost:{AdminPort}", hostOptions.AdminPort);
    if (hostOptions.UseHostBasedRouting)
    {
        Log.Information("API hosts: {ApiHosts}", string.Join(", ", hostOptions.ApiHosts));
        Log.Information("Admin hosts: {AdminHosts}", string.Join(", ", hostOptions.AdminHosts));
    }
    Log.Information("Accepted Host headers: {AllowedHosts}. Set PUBLIC_URL, API_HOSTS, ADMIN_HOSTS or AllowedHosts to accept others.", string.Join(", ", allowedHosts));
    if (!app.Environment.IsProduction())
        Log.Warning("Application environment: {Environment}", app.Environment.EnvironmentName);
    if (!app.Environment.IsDevelopment() && !enforceHttps && !trustForwardedHeaders)
        Log.Warning("ENFORCE_HTTPS and TRUST_FORWARDED_HEADERS are off. Admin sign-in requires HTTPS outside Development: serve Beacon through a TLS proxy or set ENFORCE_HTTPS.");

    // Register shutdown handlers
    var lifetime = app.Lifetime;

    lifetime.ApplicationStarted.Register(() =>
    {
        Log.Information("Application started");
    });

    lifetime.ApplicationStopping.Register(() =>
    {
        Log.Information("Application stopping");
    });

    lifetime.ApplicationStopped.Register(() =>
    {
        Log.Information("Application stopped");
    });

    app.Run();

    return 0;
}
catch (Exception ex) when (DescribeStartupFailure(ex) is { } reason)
{
    Log.Fatal("Beacon could not start. {Reason}", reason);
    Log.Debug(ex, "Startup failure detail");
    return 1;
}
catch (Exception ex)
{
    Log.Fatal(ex, "Beacon terminated unexpectedly");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

// Map EnvironmentSetting aliases onto every key in the Beacon section.
static Dictionary<string, string?> ResolveSettingAliases(IConfiguration configuration)
{
    var aliases = new Dictionary<string, string?>();

    foreach (var setting in configuration.GetSection("Beacon").GetChildren())
    {
        if (EnvironmentSetting.Resolve(setting.Key) is { } value)
            aliases[$"Beacon:{setting.Key}"] = value;
    }

    return aliases;
}

// Host and database only; the connection string can contain credentials.
static string DescribeDatabaseTarget(string connectionString)
{
    try
    {
        var parts = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        string? Get(params string[] keys) => keys.Select(k => parts.TryGetValue(k, out var v) ? v?.ToString() : null).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        var host = Get("Data Source", "Server", "Host", "Address", "Addr");
        var database = Get("Database", "Initial Catalog");
        return string.Join("/", new[] { host, database }.Where(v => !string.IsNullOrEmpty(v))) is { Length: > 0 } target ? target : "unknown";
    }
    catch (ArgumentException)
    {
        return "unparseable connection string";
    }
}

// Known configuration or environment failures; everything else keeps its stack trace.
static string? DescribeStartupFailure(Exception ex)
{
    for (var e = ex; e is not null; e = e.InnerException)
    {
        switch (e)
        {
            case System.Data.Common.DbException db:
                return $"Database connection failed: {db.Message.TrimEnd('.')}. Check CONNECTION_STRING and DATABASE_PROVIDER.";
            case System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse }:
                return "A configured port is already in use. Stop the existing process or set API_PORT and ADMIN_PORT.";
            case UnauthorizedAccessException access:
                return $"{access.Message.TrimEnd('.')}. Grant the Beacon process write access to its data directory.";
        }
    }
    return null;
}

// Probes every port Kestrel binds with ListenAnyIP and reports all taken ports in one message; a taken port otherwise surfaces as a bind stack trace.
static bool PortsFree(params (int Port, string Setting)[] ports)
{
    var taken = ports.DistinctBy(p => p.Port).Where(p => !IsPortFree(p.Port)).ToArray();
    if (taken.Length == 1)
        Log.Fatal("Port {Port} is already in use. Stop the existing process or set {Setting}.", taken[0].Port, taken[0].Setting);
    else if (taken.Length > 1)
        Log.Fatal("Ports {Ports} are already in use. Stop the existing processes or set {Settings}.",
            string.Join(", ", taken.Select(p => p.Port)), string.Join(", ", taken.Select(p => p.Setting)));
    return taken.Length == 0;
}

static bool IsPortFree(int port)
{
    try
    {
        var probe = System.Net.Sockets.TcpListener.Create(port);
        probe.Start();
        probe.Stop();
        return true;
    }
    catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse)
    {
        return false;
    }
}

static bool IsInsecureDefault(string value)
{
    return value.Contains("INSECURE", StringComparison.OrdinalIgnoreCase);
}


// Null when the key is acceptable. Shipped placeholder keys are publicly known.
static string? DescribeKeyProblem(string value, string keyName) => value switch
{
    _ when string.IsNullOrWhiteSpace(value) => $"{keyName} is not set.",
    _ when IsInsecureDefault(value) => $"{keyName} contains the placeholder value from appsettings.json.",
    { Length: < 32 } => $"{keyName} is shorter than 32 characters.",
    _ => null
};

static string NormalizeKey(string key, int requiredBytes)
{
    Span<byte> buf = stackalloc byte[requiredBytes];
    if (Convert.TryFromBase64Chars(key, buf, out var written) && written == requiredBytes)
        return key;

    using var sha256 = System.Security.Cryptography.SHA256.Create();
    var hash = sha256.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key));
    return Convert.ToBase64String(hash);
}

static bool IsAuthenticated(HttpContext ctx, byte[] jwtKey) =>
    ctx.Request.Cookies.TryGetValue(JwtAuthHandler.CookieName, out var token) &&
    JwtAuthHandler.TryValidateToken(jwtKey, token, out _, out _, out _);

// Admin pages call the API origin for embed previews (iframe, embed.js, form post).
static (string ApiBase, string PublicUrl) ResolveApiOrigins(HttpContext context)
{
    var routingOptions = context.RequestServices.GetRequiredService<HostRoutingOptions>();
    var host = context.Request.Host.Host.ToLowerInvariant();
    var primaryApiHost = routingOptions.ApiHosts.FirstOrDefault()?
        .Replace("https://", "", StringComparison.OrdinalIgnoreCase)
        .Replace("http://", "", StringComparison.OrdinalIgnoreCase);
    var isConfiguredHost = routingOptions.AdminHosts.Contains(host) || routingOptions.ApiHosts.Contains(host);
    var apiBase = isConfiguredHost && !string.IsNullOrEmpty(primaryApiHost)
        ? $"https://{primaryApiHost}"
        : $"{context.Request.Scheme}://{host}:{routingOptions.ApiPort}";
    var configured = context.RequestServices.GetRequiredService<IConfiguration>()["Beacon:PublicUrl"]?.TrimEnd('/');
    var publicUrl = !string.IsNullOrWhiteSpace(configured) ? configured
        : string.IsNullOrEmpty(primaryApiHost) ? "" : $"https://{primaryApiHost}";
    return (apiBase, publicUrl);
}

// Scalar injects inline styles; every other admin page renders without them.
static string AdminCsp(HttpContext context, bool allowInlineStyles = false, bool trustedTypes = true)
{
    var (apiBase, publicUrl) = ResolveApiOrigins(context);
    var publicOrigin = Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : "";
    var api = $"{apiBase} {publicOrigin}".TrimEnd();
    return string.Join("; ",
        "default-src 'self'",
        $"script-src 'self' {api}",
        allowInlineStyles ? "style-src 'self' 'unsafe-inline'" : "style-src 'self'",
        "img-src 'self' data: https:",
        "font-src 'self' data:",
        $"connect-src 'self' {api}",
        $"frame-src {api}",
        $"form-action 'self' {api}",
        "frame-ancestors 'none'",
        "base-uri 'none'",
        "object-src 'none'") +
        (trustedTypes ? "; require-trusted-types-for 'script'; trusted-types lit-html beacon-embed" : "");
}

static Task ServeFile(HttpContext ctx, string path, string contentType, bool noCache = false, CancellationToken ct = default)
{
    if (!File.Exists(path))
    {
        ctx.Response.StatusCode = 404;
        return Task.CompletedTask;
    }
    ctx.Response.ContentType = contentType;
    if (noCache)
        ctx.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
    return ctx.Response.SendFileAsync(path, ct);
}
