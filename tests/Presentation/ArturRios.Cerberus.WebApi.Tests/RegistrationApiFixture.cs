using System.Collections.Concurrent;
using System.Text.Json;
using ArturRios.Cerberus.Data;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Cerberus.TestSupport;
using ArturRios.Jwt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Testcontainers.PostgreSql;

namespace ArturRios.Cerberus.WebApi.Tests;

public sealed class RegistrationApiFixture : IAsyncLifetime
{
    public static readonly Guid Scope = Guid.Parse("527a1001-8ef5-4c9b-a565-111111111111");
    private const string KeySetPath = "/.well-known/jwks.json";
    private static readonly string s_leasePrivatePem = FixtureLeaseKey();
    public static Domain.Protection.PublicJwk LeasePublicKey
    {
        get
        {
            Domain.Offline.OfflineLease.TrySigningPublicKey(s_leasePrivatePem, out var key);
            return key!;
        }
    }
    private static string FixtureLeaseKey()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKeyPem();
    }
    private readonly string _serviceToken = ServiceToken();
    private readonly HeimdallTokenValidator _tokens = HeimdallKeys.Tokens(new CerberusOptions
    { HeimdallScopeId = Scope, HeimdallJwksUrl = HeimdallKeys.JwksUrl, AuthIssuer = "fixture-issuer", AuthAudience = "fixture-audience" });
    // Durability off: nothing here outlives the container, and a clean stop (StopDatabaseAsync) still flushes it.
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:18.6-alpine")
        .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off").Build();
    private readonly Dictionary<string, string?> _previous = [];
    private WebApplication _identity = null!;
    private string _ledger = null!;
    private int _identityCalls;
    private int _keySetCalls;
    private int _identityUpdateCalls;
    public int IdentityCalls => Volatile.Read(ref _identityCalls);
    // Fetches of the key set, counted apart: they verify tokens and are no call about an identity.
    public int KeySetCalls => Volatile.Read(ref _keySetCalls);
    public string KeySetUrl { get; private set; } = null!;
    public int IdentityUpdateCalls => Volatile.Read(ref _identityUpdateCalls);
    public ConcurrentDictionary<Guid, (string Bearer, string Body)> IdentityUpdates { get; } = new();
    public ConcurrentDictionary<string, User> Users { get; } = new(StringComparer.OrdinalIgnoreCase);
    private ConcurrentDictionary<string, Guid> Challenges { get; } = new();
    public sealed record User(Guid Id, string Password, bool Mfa = false, bool Deleted = false, bool IdentityUnavailable = false,
        string Name = "Fixture Owner", string Email = "fixture@example.test", bool EmailVerified = true);

    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync();
        await using (var context = Context())
        {
            await context.Database.MigrateAsync();
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        _identity = builder.Build();
        _identity.Use(async (request, next) =>
        {
            Interlocked.Increment(ref request.Request.Path == KeySetPath ? ref _keySetCalls : ref _identityCalls);
            await next();
        });
        _identity.Urls.Add("http://127.0.0.1:0");
        // Heimdall's key set, as it publishes it: the hosts under test fetch it over HTTP, as they do in production.
        _identity.MapGet(KeySetPath, () => Results.Text(JwksDocument.From([HeimdallKeys.Current.Public]), "application/json"));
        _identity.MapPost("/api/auth/login", (LoginInput input) =>
        {
            if (input.Email.StartsWith("unavailable-", StringComparison.Ordinal))
            {
                return Results.StatusCode(503);
            }

            if (input.Email.StartsWith("forbidden-login-", StringComparison.Ordinal))
            {
                return Results.StatusCode(403);
            }

            if (input.Email.StartsWith("malformed-", StringComparison.Ordinal))
            {
                return Envelope(new { token = "invalid" });
            }

            if (input.ScopeId != Scope || !Users.TryGetValue(input.Email, out var user) || input.Password != user.Password)
            {
                return Results.StatusCode(401);
            }

            if (user.Mfa)
            {
                var challenge = Guid.NewGuid().ToString("N");
                Challenges[challenge] = user.Id;
                return Envelope(new { requiresTwoFactor = true, challengeToken = challenge, availableMethods = new[] { "App" } });
            }
            return Envelope(new { requiresTwoFactor = false, token = Token(user.Id, input.Email.StartsWith("foreign-", StringComparison.Ordinal) ? Guid.NewGuid() : Scope), expiresAt = DateTimeOffset.UtcNow.AddMinutes(5), emailVerified = true });
        });
        _identity.MapPost("/api/auth/2fa/verify", (ChallengeInput input) =>
        {
            if ((input.Code != "123456" && input.RecoveryCode != "fixture-recovery-code") || !Challenges.TryRemove(input.ChallengeToken, out var id))
            {
                return Results.StatusCode(401);
            }

            return Envelope(new { token = Token(id), expiresAt = DateTimeOffset.UtcNow.AddMinutes(5), emailVerified = true });
        });
        _identity.MapPost("/api/scopes/{scope:guid}/persons", (Guid scope, HeimdallRegistration input, HttpContext request) =>
        {
            if (scope != Scope || input.Email.StartsWith("missing-", StringComparison.Ordinal))
            {
                return Results.StatusCode(404);
            }

            if (input.Email.StartsWith("forbidden-", StringComparison.Ordinal))
            {
                return Results.StatusCode(403);
            }

            if (request.Request.Headers.Authorization != "Bearer " + _serviceToken)
            {
                return Results.StatusCode(403);
            }

            var user = new User(Guid.NewGuid(), input.Password);
            return Users.TryAdd(input.Email, user) ? Person(user) : Results.StatusCode(409);
        });
        _identity.MapGet("/api/persons/{id:guid}", (Guid id) =>
        {
            lock (Users)
            {
                var user = Users.Values.SingleOrDefault(x => x.Id == id);
                return user is null ? Results.StatusCode(404) : user.IdentityUnavailable ? Results.StatusCode(503) : Person(user);
            }
        });
        _identity.MapPut("/api/persons/{id:guid}", async Task<IResult> (Guid id, JsonElement input, HttpContext request) =>
        {
            Interlocked.Increment(ref _identityUpdateCalls);
            IdentityUpdates[id] = (request.Request.Headers.Authorization.ToString(), input.GetRawText());
            var bearer = request.Request.Headers.Authorization.ToString();
            var principal = bearer.StartsWith("Bearer ", StringComparison.Ordinal) ? await _tokens.ValidateAsync(bearer[7..]) : null;
            if (principal?.FindFirst("id")?.Value != id.ToString() || principal.FindFirst("roleId")?.Value != "3")
            {
                return Results.StatusCode(403);
            }

            if (input.EnumerateObject().Count() != 2 || !input.TryGetProperty("name", out var nameValue)
                || !input.TryGetProperty("email", out var emailValue))
            {
                return Results.StatusCode(400);
            }

            var name = nameValue.GetString()!;
            var email = emailValue.GetString()!;
            if (name.StartsWith("provider-", StringComparison.Ordinal) && int.TryParse(name[9..], out var failure))
            {
                return Results.Json(new { secret = "private-provider-error" }, statusCode: failure);
            }

            lock (Users)
            {
                var pair = Users.SingleOrDefault(x => x.Value.Id == id);
                if (pair.Value is null || pair.Value.Deleted)
                {
                    return Results.StatusCode(404);
                }

                if (Users.TryGetValue(email, out var existing) && existing.Id != id)
                {
                    return Results.StatusCode(409);
                }

                var updated = pair.Value with
                {
                    Name = name,
                    Email = email,
                    EmailVerified = pair.Value.EmailVerified && string.Equals(pair.Key, email, StringComparison.OrdinalIgnoreCase)
                };
                Users.TryRemove(pair.Key, out _);
                Users[email] = updated;
                return name == "response-loss" ? Results.Text("invalid provider response", "application/json") : Person(updated);
            }
        });
        await _identity.StartAsync();
        var address = _identity.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        KeySetUrl = address + KeySetPath;
        _ledger = Directory.CreateTempSubdirectory("cerberus-registration-ledger-").FullName;
        var values = new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "local",
            ["CERBERUS_DATA_CONNECTIONSTRING"] = _database.GetConnectionString(),
            ["CERBERUS_DATA_DATABASETYPE"] = "PostgreSql",
            ["CERBERUS_HEIMDALL_BASE_URL"] = address,
            ["CERBERUS_HEIMDALL_JWKS_URL"] = KeySetUrl,
            ["CERBERUS_HEIMDALL_SCOPE_ID"] = Scope.ToString(),
            ["CERBERUS_HEIMDALL_SERVICE_CREDENTIAL"] = _serviceToken,
            ["CERBERUS_AUTH_ISSUER"] = "fixture-issuer",
            ["CERBERUS_AUTH_AUDIENCE"] = "fixture-audience",
            ["CERBERUS_AUTH_APPLICATION_AUDIENCE"] = "fixture-applications",
            ["CERBERUS_REGISTRATION_FINGERPRINT_KEY"] = "independent-durable-fixture-key-32-bytes",
            ["CERBERUS_OFFLINE_LEASE_ISSUER"] = "fixture-lease-issuer",
            ["CERBERUS_OFFLINE_LEASE_PRIVATE_KEY_PEM"] = s_leasePrivatePem,
            ["CERBERUS_BACKUP_RETENTION"] = "7.00:00:00",
            ["CERBERUS_LOG_RETENTION"] = "7.00:00:00",
            ["CERBERUS_SYNC_RETENTION"] = "30.00:00:00",
            ["CERBERUS_RETENTION_INTERVAL"] = "1.00:00:00",
            ["CERBERUS_BACKUP_PATH"] = "/srv/cerberus/backups",
            ["CERBERUS_ERASURE_LEDGER_PATH"] = _ledger,
            ["CERBERUS_MAX_REQUEST_BYTES"] = "65536",
            ["CERBERUS_MAX_PAGE_SIZE"] = "100",
            ["CERBERUS_RESTORE_REQUIRED"] = "false"
        };
        foreach (var (key, value) in values)
        {
            _previous[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    public AppDbContext Context() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_database.GetConnectionString()).Options);
    public Task StopDatabaseAsync() => _database.StopAsync();
    public Task StartDatabaseAsync() => _database.StartAsync();
    public async Task RejectAccountInsertAsync(Guid accountId)
    {
        await using var context = Context();
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE cerberus.fixture_reject_account (public_id uuid NOT NULL); CREATE FUNCTION cerberus.reject_fixture_account() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF EXISTS (SELECT 1 FROM cerberus.fixture_reject_account WHERE public_id = NEW.public_id) THEN RAISE EXCEPTION 'synthetic persistence outage' USING ERRCODE = '08006'; END IF; RETURN NEW; END $$; CREATE TRIGGER reject_fixture_account BEFORE INSERT ON cerberus.account FOR EACH ROW EXECUTE FUNCTION cerberus.reject_fixture_account();");
        await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO cerberus.fixture_reject_account (public_id) VALUES ({accountId})");
    }
    public async Task AllowAccountInsertAsync()
    {
        await using var context = Context();
        await context.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS reject_fixture_account ON cerberus.account; DROP FUNCTION IF EXISTS cerberus.reject_fixture_account(); DROP TABLE IF EXISTS cerberus.fixture_reject_account;");
    }
    public async ValueTask DisposeAsync()
    {
        await _identity.DisposeAsync();
        await _database.DisposeAsync();
        foreach (var (key, value) in _previous)
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        Directory.Delete(_ledger, recursive: true);
    }
    public static string Token(Guid id, Guid? scope = null) => HeimdallKeys.Token(60, "fixture-issuer", "fixture-audience", new Dictionary<string, string> { ["id"] = id.ToString(), ["roleId"] = "3", ["scopeId"] = (scope ?? Scope).ToString() });
    // The shared fixture outlives a minute; request identity tokens remain short-lived.
    private static string ServiceToken() => HeimdallKeys.Token(3600, "fixture-issuer", "fixture-audience", new Dictionary<string, string> { ["id"] = Guid.Parse("527a1001-8ef5-4c9b-a565-333333333333").ToString(), ["roleId"] = "2", ["ownedScopeIds"] = Scope.ToString() });
    private static IResult Person(User user) => Envelope(new { id = user.Id, name = user.Name, email = user.Email, role = 3, scopeId = Scope, isDeleted = user.Deleted, emailVerified = user.EmailVerified, twoFactorEnabled = user.Mfa, ownedScopeIds = Array.Empty<Guid>() });
    private static IResult Envelope(object data) => Results.Json(new { success = true, errors = Array.Empty<string>(), messages = Array.Empty<string>(), data });
    private sealed record LoginInput(string Email, string Password, Guid ScopeId);
    private sealed record ChallengeInput(string ChallengeToken, string? Code, string? RecoveryCode);
}

[CollectionDefinition("Registration host", DisableParallelization = true)]
public sealed class RegistrationHostCollection : ICollectionFixture<RegistrationApiFixture>;
