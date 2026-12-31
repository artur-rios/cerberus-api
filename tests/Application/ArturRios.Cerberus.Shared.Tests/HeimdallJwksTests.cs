using System.Net;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Cerberus.TestSupport;

namespace ArturRios.Cerberus.Shared.Tests;

public class HeimdallJwksTests
{
    [UnitFact]
    public async Task GivenNothingFetchedYet_WhenATokenNamesAKey_ThenFetchTheConfiguredKeySetOnceAndKnowTheKey()
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var jwks = HeimdallKeys.Jwks(options, endpoint);
        Assert.Empty(jwks.Keys);
        Assert.Equal(0, endpoint.Fetches);

        await jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default);
        await jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default);

        Assert.Equal(1, endpoint.Fetches);
        Assert.Equal(new Uri(options.HeimdallJwksUrl!), endpoint.LastRequest);
        var key = Assert.Single(jwks.Keys);
        Assert.Equal(HeimdallKeys.Current.Id, key.Id);
        Assert.False(key.CanSign);
    }

    [UnitFact]
    public async Task GivenInventedKeyIds_WhenAskedWithinAMinute_ThenFetchAtMostOnceAMinute()
    {
        var clock = new SettableClock();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var jwks = HeimdallKeys.Jwks(CerberusOptionsValidatorTests.ValidOptions(), endpoint, clock);

        for (var attempt = 0; attempt < 50; attempt++)
        {
            await jwks.EnsureKnownAsync("invented-" + attempt, default);
        }

        Assert.Equal(1, endpoint.Fetches);
        clock.Advance(HeimdallJwks.MinimumRefreshInterval - TimeSpan.FromSeconds(1));
        await jwks.EnsureKnownAsync("invented-again", default);
        Assert.Equal(1, endpoint.Fetches);
        clock.Advance(TimeSpan.FromSeconds(1));
        await jwks.EnsureKnownAsync("invented-again", default);
        await jwks.EnsureKnownAsync("invented-once-more", default);
        Assert.Equal(2, endpoint.Fetches);
    }

    [UnitFact]
    public async Task GivenHeimdallRotatesItsKey_WhenAMinuteHasPassed_ThenTheUnknownKeyIdRefreshesTheKeySet()
    {
        var clock = new SettableClock();
        var next = new HeimdallKey();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var jwks = HeimdallKeys.Jwks(CerberusOptionsValidatorTests.ValidOptions(), endpoint, clock);
        await jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default);
        endpoint.Publish(next, HeimdallKeys.Current);

        await jwks.EnsureKnownAsync(next.Id, default);
        Assert.DoesNotContain(jwks.Keys, key => key.Id == next.Id);
        Assert.Equal(1, endpoint.Fetches);

        clock.Advance(HeimdallJwks.MinimumRefreshInterval);
        await jwks.EnsureKnownAsync(next.Id, default);
        Assert.Equal(2, endpoint.Fetches);
        Assert.Equal([next.Id, HeimdallKeys.Current.Id], jwks.Keys.Select(key => key.Id));
    }

    [UnitFact]
    public async Task GivenManyRequestsAtOnce_WhenTheKeyIsUnknown_ThenTheyShareOneFetch()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var answer = endpoint.Respond;
        endpoint.Respond = async cancellation =>
        {
            await release.Task.WaitAsync(cancellation);
            return await answer(cancellation);
        };
        var jwks = HeimdallKeys.Jwks(CerberusOptionsValidatorTests.ValidOptions(), endpoint);

        var waiting = Enumerable.Range(0, 25).Select(_ => jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default)).ToArray();
        Assert.All(waiting, task => Assert.False(task.IsCompleted));
        release.SetResult();
        await Task.WhenAll(waiting).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, endpoint.Fetches);
        Assert.Single(jwks.Keys);
    }

    [UnitFact]
    public async Task GivenACallerThatStopsWaiting_WhenTheFetchIsSlow_ThenTheFetchStillServesTheOthers()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var answer = endpoint.Respond;
        endpoint.Respond = async cancellation =>
        {
            await release.Task.WaitAsync(cancellation);
            return await answer(cancellation);
        };
        var jwks = HeimdallKeys.Jwks(CerberusOptionsValidatorTests.ValidOptions(), endpoint);
        using var gone = new CancellationTokenSource();

        var impatient = jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, gone.Token);
        var patient = jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default);
        await gone.CancelAsync();
        await impatient.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Empty(jwks.Keys);
        release.SetResult();
        await patient.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, endpoint.Fetches);
        Assert.Single(jwks.Keys);
    }

    [UnitTheory]
    [InlineData("status")]
    [InlineData("redirect")]
    [InlineData("oversized")]
    [InlineData("not-json")]
    [InlineData("not-a-key-set")]
    [InlineData("no-usable-key")]
    [InlineData("private-key-published")]
    [InlineData("unreachable")]
    [InlineData("unexpected")]
    [InlineData("timeout")]
    public async Task GivenAFetchThatFails_WhenRefreshing_ThenKeepTheKnownKeysWithoutThrowing(string failure)
    {
        var clock = new SettableClock();
        var next = new HeimdallKey();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var jwks = HeimdallKeys.Jwks(CerberusOptionsValidatorTests.ValidOptions(), endpoint, clock, TimeSpan.FromMilliseconds(200));
        await jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default);
        Fail(endpoint, failure, next);
        clock.Advance(HeimdallJwks.MinimumRefreshInterval);

        await jwks.EnsureKnownAsync(next.Id, default).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(2, endpoint.Fetches);
        var key = Assert.Single(jwks.Keys);
        Assert.Equal(HeimdallKeys.Current.Id, key.Id);
    }

    [UnitTheory]
    [InlineData("status")]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    public async Task GivenHeimdallIsDownFromTheStart_WhenATokenNamesAKey_ThenNoKeyIsKnownAndNothingThrows(string failure)
    {
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        Fail(endpoint, failure, HeimdallKeys.Current);
        var jwks = HeimdallKeys.Jwks(CerberusOptionsValidatorTests.ValidOptions(), endpoint, fetchTimeout: TimeSpan.FromMilliseconds(200));

        await jwks.EnsureKnownAsync(HeimdallKeys.Current.Id, default).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, endpoint.Fetches);
        Assert.Empty(jwks.Keys);
    }

    private static void Fail(JwksEndpoint endpoint, string failure, HeimdallKey published)
    {
        var keySet = ArturRios.Jwt.JwksDocument.From([published.Public]);
        switch (failure)
        {
            case "status":
                endpoint.Answer(HttpStatusCode.ServiceUnavailable, keySet);
                break;
            case "redirect":
                endpoint.Answer(HttpStatusCode.Found, keySet);
                break;
            case "oversized":
                endpoint.Answer(HttpStatusCode.OK, keySet[..^1] + ",\"padding\":\"" + new string('a', HeimdallJwks.MaximumDocumentBytes) + "\"}");
                break;
            case "not-json":
                endpoint.Answer(HttpStatusCode.OK, "<html>maintenance</html>");
                break;
            case "not-a-key-set":
                endpoint.Answer(HttpStatusCode.OK, "[]");
                break;
            case "no-usable-key":
                endpoint.Answer(HttpStatusCode.OK, "{\"keys\":[{\"kty\":\"oct\",\"k\":\"c2VjcmV0\",\"kid\":\"" + published.Id + "\"}]}");
                break;
            case "private-key-published":
                endpoint.Answer(HttpStatusCode.OK, keySet.Replace("\"kty\":\"EC\"", "\"kty\":\"EC\",\"d\":\"AAAA\"", StringComparison.Ordinal));
                break;
            case "unreachable":
                endpoint.Respond = _ => throw new HttpRequestException("refused");
                break;
            case "unexpected":
                endpoint.Respond = _ => throw new InvalidOperationException("unexpected");
                break;
            case "timeout":
                endpoint.Respond = async cancellation =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                    throw new InvalidOperationException("unreachable");
                };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failure));
        }
    }
}
