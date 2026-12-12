using System.Text.Json;
using System.Text.Json.Serialization;
using ArturRios.Cerberus.Command.Folders;
using ArturRios.Cerberus.Domain.Folders;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.TestSupport;
using Moq;
namespace ArturRios.Cerberus.Command.Tests;

public class DeleteFolderHandlerTests
{
    private const string Access = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private readonly Guid _actor = Guid.NewGuid(), _target = Guid.NewGuid(), _operation = Guid.NewGuid();
    private static readonly JsonSerializerOptions s_json = new(ProtectionFixture.Json) { NumberHandling = JsonNumberHandling.Strict };
    [UnitTheory]
    [InlineData("actor", "authentication_required")]
    [InlineData("missing", "vault_access_required")]
    [InlineData("empty", "validation_failed")]
    [InlineData("handle", "validation_failed")]
    [InlineData("noncanonical", "validation_failed")]
    [InlineData("id", "validation_failed")]
    [InlineData("zero", "validation_failed")]
    [InlineData("negative", "validation_failed")]
    [InlineData("unsafe", "validation_failed")]
    public async Task GivenInvalidAuthorityOrRevision_WhenHandling_ThenRejectBeforePersistence(string kind, string error)
    { var c = Command(); c.SetContext(kind == "actor" ? Guid.Empty : _actor, kind == "missing" ? null : kind == "empty" ? "" : kind == "handle" ? "bad" : kind == "noncanonical" ? new string('A', 42) + "B" : Access, kind == "id" ? Guid.Empty : _target); c.ExpectedRevision = kind == "zero" ? 0 : kind == "negative" ? -1 : kind == "unsafe" ? ProtocolBinary.MaxInteger + 1 : 1; var r = await Handler(new Mock<IFolderTrashStore>(MockBehavior.Strict).Object).HandleAsync(c); Assert.False(r.Success); Assert.Null(r.Data); Assert.Contains(error, r.Errors); }
    [UnitTheory]
    [InlineData("normal")]
    [InlineData("minimum")]
    [InlineData("pre2000")]
    [InlineData("largestRevision")]
    public async Task GivenValidTrashMetadata_WhenHandling_ThenForwardTrustedContextAndReturnExactSixFields(string kind)
    {
        var c = Command();
        if (kind == "largestRevision")
        {
            c.ExpectedRevision = ProtocolBinary.MaxInteger - 1;
        }

        var time = kind == "minimum" ? new DateTimeOffset(10, TimeSpan.Zero) : kind == "pre2000" ? new DateTimeOffset(1999, 12, 31, 23, 59, 59, TimeSpan.Zero) : DateTimeOffset.UnixEpoch;
        var d = new FolderTrashDetails(_target, _operation, c.ExpectedRevision + 1, 7, time, time.AddDays(30));
        using var ct = new CancellationTokenSource();
        FolderTrashRequest? received = null;
        CancellationToken token = default;
        var store = new Mock<IFolderTrashStore>(MockBehavior.Strict);
        store.Setup(x => x.TrashAsync(It.IsAny<FolderTrashRequest>(), It.IsAny<CancellationToken>())).Returns<FolderTrashRequest, CancellationToken>((r, t) => { received = r; token = t; return Task.FromResult(new VaultResult<FolderTrashDetails>(d)); });
        var result = await Handler(store.Object).HandleAsync(c, ct.Token);
        Assert.True(result.Success);
        Assert.Contains("folder_deleted", result.Messages);
        Assert.Equal(_target, result.Data!.FolderId);
        Assert.Equal(_operation, result.Data.TrashOperationId);
        Assert.Equal(d.Revision, result.Data.Revision);
        Assert.Equal(7, result.Data.ServerSequence);
        Assert.Equal(time, result.Data.DeletedAt);
        Assert.Equal(time.AddDays(30), result.Data.PurgeAt);
        Assert.Equal(_actor, received!.Actor);
        Assert.Equal(_target, received.FolderId);
        Assert.Equal(c.ExpectedRevision, received.ExpectedRevision);
        Assert.Equal("66687aadf862bd776c8fc18b8e9f8e20089714856ee233b3902a591d0d5f2925", received.AccessVerifier);
        Assert.Equal(ct.Token, token);
        using var output = JsonDocument.Parse(JsonSerializer.Serialize(result.Data, s_json));
        Assert.Equal(["deletedAt", "folderId", "purgeAt", "revision", "serverSequence", "trashOperationId"], output.RootElement.EnumerateObject().Select(x => x.Name).Order());
        using var input = JsonDocument.Parse(JsonSerializer.Serialize(c, s_json));
        Assert.Equal(["expectedRevision"], input.RootElement.EnumerateObject().Select(x => x.Name));
    }
    [UnitTheory]
    [InlineData("validation_failed", 400)]
    [InlineData("not_found", 404)]
    [InlineData("vault_access_denied", 403)]
    [InlineData("revision_conflict", 409)]
    [InlineData("persistence_unavailable", 503)]
    [InlineData("secret_owner_123", 503)]
    [InlineData("authentication_required", 503)]
    [InlineData("vault_access_required", 503)]
    [InlineData("identity_unavailable", 503)]
    [InlineData("folder_deleted", 503)]
    [InlineData("", 503)]
    public async Task GivenStoreFailure_WhenHandling_ThenOnlyAllowExpectedSafeCodes(string error, int status)
    { var store = new Mock<IFolderTrashStore>(); store.Setup(x => x.TrashAsync(It.IsAny<FolderTrashRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new VaultResult<FolderTrashDetails>(Error: error)); var r = await Handler(store.Object).HandleAsync(Command()); var expected = error is "validation_failed" or "not_found" or "vault_access_denied" or "revision_conflict" ? error : "persistence_unavailable"; Assert.False(r.Success); Assert.Null(r.Data); Assert.Contains(expected, r.Errors); Assert.Equal(status, DeleteFolderMessages.StatusCodes[expected]); }
    [UnitTheory]
    [InlineData("not_found")]
    [InlineData("validation_failed")]
    [InlineData("vault_access_denied")]
    [InlineData("revision_conflict")]
    [InlineData("persistence_unavailable")]
    [InlineData("secret_owner_123")]
    public async Task GivenStoreErrorAndData_WhenHandling_Then503WithoutPartialPayload(string error)
    { var store = new Mock<IFolderTrashStore>(); store.Setup(x => x.TrashAsync(It.IsAny<FolderTrashRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new VaultResult<FolderTrashDetails>(Details(), error)); var r = await Handler(store.Object).HandleAsync(Command()); Assert.False(r.Success); Assert.Null(r.Data); Assert.Contains("persistence_unavailable", r.Errors); }
    [UnitTheory]
    [InlineData("nullResult")]
    [InlineData("nullData")]
    [InlineData("folderId")]
    [InlineData("emptyId")]
    [InlineData("operation")]
    [InlineData("revision0")]
    [InlineData("revisionOld")]
    [InlineData("revisionAhead")]
    [InlineData("unsafeRevision")]
    [InlineData("sequence0")]
    [InlineData("negativeSequence")]
    [InlineData("unsafeSequence")]
    [InlineData("defaultTime")]
    [InlineData("submicroTime")]
    [InlineData("timeOffset")]
    [InlineData("purgeOffset")]
    [InlineData("purgeEarlier")]
    [InlineData("purgeLate")]
    [InlineData("purgePrecision")]
    public async Task GivenMalformedStoreSuccess_WhenHandling_Then503WithoutAnyMetadata(string kind)
    { FolderTrashDetails? d = Details(); d = kind switch { "nullData" => null, "folderId" => d with { FolderId = Guid.NewGuid() }, "emptyId" => d with { FolderId = Guid.Empty }, "operation" => d with { TrashOperationId = Guid.Empty }, "revision0" => d with { Revision = 0 }, "revisionOld" => d with { Revision = 1 }, "revisionAhead" => d with { Revision = 3 }, "unsafeRevision" => d with { Revision = ProtocolBinary.MaxInteger + 1 }, "sequence0" => d with { ServerSequence = 0 }, "negativeSequence" => d with { ServerSequence = -1 }, "unsafeSequence" => d with { ServerSequence = ProtocolBinary.MaxInteger + 1 }, "defaultTime" => d with { DeletedAt = default, PurgeAt = DateTimeOffset.MinValue.AddDays(30) }, "submicroTime" => d with { DeletedAt = new DateTimeOffset(9, TimeSpan.Zero), PurgeAt = new DateTimeOffset(9, TimeSpan.Zero).AddDays(30) }, "timeOffset" => d with { DeletedAt = d.DeletedAt.ToOffset(TimeSpan.FromHours(1)) }, "purgeOffset" => d with { PurgeAt = d.PurgeAt.ToOffset(TimeSpan.FromHours(1)) }, "purgeEarlier" => d with { PurgeAt = d.DeletedAt.AddDays(29) }, "purgeLate" => d with { PurgeAt = d.DeletedAt.AddDays(31) }, "purgePrecision" => d with { PurgeAt = d.PurgeAt.AddTicks(1) }, _ => d }; var store = new Mock<IFolderTrashStore>(); store.Setup(x => x.TrashAsync(It.IsAny<FolderTrashRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(kind == "nullResult" ? null! : new VaultResult<FolderTrashDetails>(d)); var r = await Handler(store.Object).HandleAsync(Command()); Assert.False(r.Success); Assert.Null(r.Data); Assert.Contains("persistence_unavailable", r.Errors); }
    [UnitFact] public void GivenOmittedExpectedRevision_WhenParsing_ThenRejectRequiredMember() => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DeleteFolderCommand>("{}", s_json));
    [UnitTheory]
    [InlineData("actor")]
    [InlineData("vaultAccess")]
    [InlineData("folderId")]
    [InlineData("ownerId")]
    [InlineData("profileIds")]
    [InlineData("parentFolderId")]
    [InlineData("recordId")]
    [InlineData("collectionIds")]
    [InlineData("name")]
    [InlineData("fields")]
    [InlineData("keyWrappers")]
    [InlineData("envelope")]
    [InlineData("editedAt")]
    [InlineData("trashOperationId")]
    [InlineData("deletedAt")]
    [InlineData("purgeAt")]
    public void GivenForgedContextOrAlternateInput_WhenParsing_ThenReject(string field)
    { var body = JsonSerializer.SerializeToNode(Command(), s_json)!.AsObject(); body[field] = null; Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DeleteFolderCommand>(body.ToJsonString(), s_json)); }
    [UnitTheory]
    [InlineData("duplicate")]
    [InlineData("case")]
    [InlineData("numericString")]
    [InlineData("null")]
    [InlineData("fraction")]
    [InlineData("overflow")]
    public void GivenAlternateRevisionJson_WhenParsing_ThenReject(string kind)
    { var body = kind switch { "duplicate" => "{\"expectedRevision\":1,\"expectedRevision\":1}", "case" => "{\"ExpectedRevision\":1}", "numericString" => "{\"expectedRevision\":\"1\"}", "null" => "{\"expectedRevision\":null}", "fraction" => "{\"expectedRevision\":1.5}", _ => "{\"expectedRevision\":9223372036854775808}" }; Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DeleteFolderCommand>(body, s_json)); }
    [UnitFact] public async Task GivenCancelledCaller_WhenHandling_ThenPropagateBeforePersistence() { using var ct = new CancellationTokenSource(); ct.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler(new Mock<IFolderTrashStore>(MockBehavior.Strict).Object).HandleAsync(Command(), ct.Token)); }
    [UnitFact] public async Task GivenPersistenceCancellation_WhenHandling_ThenPropagateExactToken() { using var ct = new CancellationTokenSource(); var store = new Mock<IFolderTrashStore>(); store.Setup(x => x.TrashAsync(It.IsAny<FolderTrashRequest>(), ct.Token)).ThrowsAsync(new OperationCanceledException(ct.Token)); var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler(store.Object).HandleAsync(Command(), ct.Token)); Assert.Equal(ct.Token, e.CancellationToken); }
    [UnitFact] public void GivenDeletedMessage_WhenMapping_Then200() => Assert.Equal(200, DeleteFolderMessages.StatusCodes["folder_deleted"]);
    private DeleteFolderCommand Command() { var c = new DeleteFolderCommand { ExpectedRevision = 1 }; c.SetContext(_actor, Access, _target); return c; }
    private FolderTrashDetails Details() => new(_target, _operation, 2, 7, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(30));
    private static DeleteFolderHandler Handler(IFolderTrashStore store) => new(new DeleteFolderValidator(), store);
}
