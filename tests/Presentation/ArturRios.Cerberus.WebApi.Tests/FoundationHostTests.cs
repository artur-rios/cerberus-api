using ArturRios.Cerberus.Data;
using ArturRios.Cerberus.Domain.Operations;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Cerberus.Shared.Operations;
using ArturRios.Cerberus.TestSupport;
using ArturRios.Cerberus.WebApi.Operations;
using ArturRios.Configuration.Enums;
using ArturRios.Util.Test.Functional;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Swashbuckle.AspNetCore.Swagger;
using Testcontainers.PostgreSql;

namespace ArturRios.Cerberus.WebApi.Tests;

[Collection("Foundation host")]
public class FoundationHostTests : WebApiTest<Program>
{
    public FoundationHostTests() : base(TestEnvironment.Configure()) { }

    [FunctionalFact]
    public async Task GivenBlankPostgresDatabase_WhenMigratingWithCli_ThenApplyAllMigrationsWithoutStartingTraffic()
    {
        await using var database = new PostgreSqlBuilder("postgres:18.6-alpine").Build();
        await database.StartAsync();
        Assert.Equal(0, await Program.Main(["--migrate", "--environment=local", "--CERBERUS_DATA_CONNECTIONSTRING=" + database.GetConnectionString()]));
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.GetConnectionString()).Options);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Empty(await context.TerminalErasures.ToListAsync());
    }

    [FunctionalFact]
    public async Task GivenConcurrentOversizeRequests_WhenRunningHost_ThenConsistentlyBoundBodiesWithoutCaching()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ =>
            Gateway.Client.PostAsync("/unknown-resource", new ByteArrayContent(new byte[1025]))));
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                Assert.DoesNotContain("1025", await response.Content.ReadAsStringAsync());
            }
        }
    }

    [FunctionalFact]
    public async Task GivenValidProvisionedConfiguration_WhenValidatingWithCli_ThenExitWithoutStartingTraffic()
    {
        Assert.Equal(0, await Program.Main(["--validate-configuration", "--environment=local"]));
    }

    [FunctionalFact]
    public async Task GivenMultipleMaintenanceCommands_WhenStarting_ThenRejectAmbiguousOperation()
    {
        Assert.Equal(1, await Program.Main(["--migrate", "--validate-configuration"]));
    }

    [FunctionalFact]
    public async Task GivenRestoreRequiredWithInvalidServiceAuthority_WhenStarting_ThenExitBeforeOpeningHttp()
    {
        Assert.Equal(1, await Program.Main(["--environment=local", "--CERBERUS_RESTORE_REQUIRED=true"]));
    }

    [FunctionalTheory]
    [InlineData("--CERBERUS_MAX_PAGE_SIZE=invalid")]
    [InlineData("--CERBERUS_DATA_CONNECTIONSTRING=not-a-connection-string")]
    [InlineData("--CERBERUS_DATA_CONNECTIONSTRING=Host=localhost;unsupported-secret=protected-value")]
    [InlineData("--CERBERUS_ERASURE_LEDGER_PATH=/tmp/cerberus-test-not-provisioned-storage")]
    public async Task GivenInvalidSettingsOrMissingLedger_WhenValidatingWithCli_ThenExitFailure(string setting)
    {
        Assert.Equal(1, await Program.Main(["--validate-configuration", "--environment=local", setting]));
    }

    [FunctionalFact]
    public void GivenRunningHost_WhenResolvingOperationalServices_ThenUseProductionRegistrations()
    {
        using var application = Startup.CreateApplication(["--environment=local"]);
        using var scope = application.Services.CreateScope();
        var services = scope.ServiceProvider;
        Assert.IsType<HeimdallClient>(services.GetRequiredService<IHeimdallClient>());
        var keySet = services.GetRequiredService<HeimdallJwks>();
        Assert.Same(keySet, application.Services.GetRequiredService<HeimdallJwks>());
        Assert.Empty(keySet.Keys);
        Assert.NotNull(services.GetRequiredService<HeimdallTokenValidator>());
        Assert.NotNull(services.GetRequiredService<HeimdallApplicationTokenValidator>());
        Assert.NotNull(services.GetRequiredService<IHttpClientFactory>().CreateClient(HeimdallJwks.HttpClientName));
        var options = services.GetRequiredService<Shared.Configuration.CerberusOptions>();
        Assert.Equal("http://127.0.0.1:1/.well-known/jwks.json", options.HeimdallJwksUrl);
        Assert.Null(options.AuthValidationSecret);
        Assert.Null(options.AuthValidationSecretPrevious);
        Assert.NotNull(services.GetRequiredService<IDbContextFactory<AppDbContext>>());
        Assert.NotNull(services.GetRequiredService<IRetentionWorkStore>());
        Assert.NotNull(services.GetRequiredService<ITerminalErasureStore>());
        Assert.IsType<RestoreReconciler>(services.GetRequiredService<IRestoreReconciler>());
        Assert.IsType<RetentionExecutor>(services.GetRequiredService<IRetentionExecutor>());
        Assert.Contains(services.GetServices<IHostedService>(), service => service is RetentionWorker);
        Assert.NotNull(services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1"));
    }

    [FunctionalFact]
    public async Task GivenHeimdallKeySetOutOfReachAndNoSharedSecret_WhenRequestingWithTokens_ThenRefuseThemAndKeepServing()
    {
        foreach (var token in new[]
        {
            HeimdallKeys.Token(60, "fixture-issuer", "fixture-audience", new Dictionary<string, string> { ["id"] = Guid.NewGuid().ToString(), ["roleId"] = "3", ["scopeId"] = Guid.NewGuid().ToString() }),
            HeimdallKeys.Hs256("{\"iss\":\"fixture-issuer\",\"aud\":\"fixture-audience\"}", "fixture-only-signing-key-32-characters")
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/accounts/me");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var response = await Gateway.Client.SendAsync(request);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains("authentication_required", await response.Content.ReadAsStringAsync());
        }

        using var live = await Gateway.Client.GetAsync("/unknown-resource");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, live.StatusCode);
    }

    [FunctionalTheory]
    [InlineData("local")]
    [InlineData("Production")]
    public void GivenMissingKeySetAddress_WhenStarting_ThenRefuseNamingTheSetting(string environment)
    {
        var exception = Assert.Throws<OptionsValidationException>(() => Startup.CreateApplication(
            ["--environment=" + environment, "--CERBERUS_HEIMDALL_JWKS_URL="]));
        Assert.Contains("CERBERUS_HEIMDALL_JWKS_URL", exception.Message);
    }

    [FunctionalTheory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void GivenNonLocalHost_WhenConfiguringThePlatformInternalHttpKeySetAddress_ThenStart(string environment)
    {
        using var application = Startup.CreateApplication(
            ["--environment=" + environment, "--CERBERUS_HEIMDALL_JWKS_URL=http://heimdall-api.production:8080/.well-known/jwks.json"]);
        Assert.Equal("http://heimdall-api.production:8080/.well-known/jwks.json",
            application.Services.GetRequiredService<Shared.Configuration.CerberusOptions>().HeimdallJwksUrl);
    }

    [FunctionalFact]
    public void GivenOverlapSecretsInTheEnvironment_WhenStarting_ThenStartWithTheOverlapOn()
    {
        using var application = Startup.CreateApplication(["--environment=local",
            "--CERBERUS_AUTH_VALIDATION_SECRET=fixture-only-signing-key-32-characters",
            "--CERBERUS_AUTH_VALIDATION_SECRET_PREVIOUS=previous-fixture-signing-key-32-characters"]);
        var options = application.Services.GetRequiredService<Shared.Configuration.CerberusOptions>();
        Assert.Equal("fixture-only-signing-key-32-characters", options.AuthValidationSecret);
        Assert.Equal("previous-fixture-signing-key-32-characters", options.AuthValidationSecretPrevious);
    }

    [FunctionalFact]
    public async Task GivenRunningFoundationHost_WhenRequestingUnknownResource_ThenReturnNoStore()
    {
        var response = await Gateway.Client.GetAsync("/unknown-resource");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [FunctionalTheory]
    [InlineData("Staging")]
    [InlineData("Development")]
    [InlineData("custom-environment")]
    public void GivenNonLocalHost_WhenConfiguringHttpHeimdall_ThenRejectTransport(string environment)
    {
        var exception = Assert.Throws<OptionsValidationException>(() => Startup.CreateApplication(
            ["--environment=" + environment, "--CERBERUS_HEIMDALL_BASE_URL=http://localhost:1234"]));
        Assert.Contains("CERBERUS_HEIMDALL_BASE_URL", exception.Message);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            TestEnvironment.Restore();
        }
    }

    private static class TestEnvironment
    {
        private static readonly Dictionary<string, string?> s_previous = [];
        private static string? s_ledger;

        public static EnvironmentType Configure()
        {
            s_ledger = Directory.CreateTempSubdirectory("cerberus-host-test-").FullName;
            var values = new Dictionary<string, string>
            {
                ["CERBERUS_DATA_CONNECTIONSTRING"] = "Host=localhost;Database=unused;Username=test;Password=test",
                ["CERBERUS_DATA_DATABASETYPE"] = "PostgreSql",
                ["CERBERUS_HEIMDALL_BASE_URL"] = "https://heimdall.example.test",
                // Nothing listens there: this host runs with Heimdall's key set out of reach, and no shared secret.
                ["CERBERUS_HEIMDALL_JWKS_URL"] = "http://127.0.0.1:1/.well-known/jwks.json",
                ["CERBERUS_HEIMDALL_SCOPE_ID"] = Guid.NewGuid().ToString(),
                ["CERBERUS_HEIMDALL_SERVICE_CREDENTIAL"] = "fixture-only-credential",
                ["CERBERUS_AUTH_ISSUER"] = "fixture-issuer",
                ["CERBERUS_AUTH_AUDIENCE"] = "fixture-audience",
                ["CERBERUS_AUTH_APPLICATION_AUDIENCE"] = "fixture-applications",
                ["CERBERUS_REGISTRATION_FINGERPRINT_KEY"] = "independent-durable-fixture-key-32-bytes",
                ["CERBERUS_BACKUP_RETENTION"] = "7.00:00:00",
                ["CERBERUS_LOG_RETENTION"] = "7.00:00:00",
                ["CERBERUS_SYNC_RETENTION"] = "30.00:00:00",
                ["CERBERUS_RETENTION_INTERVAL"] = "00:05:00",
                ["CERBERUS_BACKUP_PATH"] = "/srv/cerberus/backups",
                ["CERBERUS_ERASURE_LEDGER_PATH"] = s_ledger,
                ["CERBERUS_MAX_REQUEST_BYTES"] = "1024",
                ["CERBERUS_MAX_PAGE_SIZE"] = "100",
                ["CERBERUS_RESTORE_REQUIRED"] = "false"
            };
            s_previous["ASPNETCORE_ENVIRONMENT"] = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
            foreach (var (key, value) in values)
            {
                s_previous[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, value);
            }
            return EnvironmentType.Local;
        }

        public static void Restore()
        {
            foreach (var (key, value) in s_previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            s_previous.Clear();
            if (s_ledger is not null && Directory.Exists(s_ledger))
            {
                Directory.Delete(s_ledger, recursive: true);
            }
        }
    }
}

[CollectionDefinition("Foundation host", DisableParallelization = true)]
public sealed class FoundationHostCollection;
