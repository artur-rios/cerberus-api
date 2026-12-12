using System.Text;
using System.Text.Json;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Folders;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Query.Folders;
using ArturRios.Cerberus.TestSupport;
using Moq;

namespace ArturRios.Cerberus.Query.Tests;

public class GetFolderHandlerTests
{
    private const string Access = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Verifier = "66687aadf862bd776c8fc18b8e9f8e20089714856ee233b3902a591d0d5f2925";
    private static readonly Guid s_actor = Guid.NewGuid();
    [UnitTheory]
    [InlineData("actor", "authentication_required")]
    [InlineData("missing", "vault_access_required")]
    [InlineData("bad", "validation_failed")]
    [InlineData("empty", "validation_failed")]
    [InlineData("padded", "validation_failed")]
    [InlineData("target", "validation_failed")]
    public async Task GivenInvalidContext_WhenGetting_ThenRejectBeforePersistence(string kind, string error)
    {
        var store = new Mock<IFolderReadStore>(MockBehavior.Strict);
        var r = await Handler(store).HandleAsync(new GetFolderQuery(kind == "actor" ? Guid.Empty : s_actor, kind switch { "missing" => null, "bad" => "bad", "empty" => "", "padded" => Access + "=", _ => Access }, kind == "target" ? Guid.Empty : Guid.NewGuid()));
        Assert.Contains(error, r.Errors);
        Assert.Null(r.Data);
        store.VerifyNoOtherCalls();
    }
    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenVisibleDetails_WhenGetting_ThenForwardHashAndCallerTokenAndReturnOnlyEightPublicFields(bool references)
    {
        var row = Row(1);
        Guid[] profiles = references ? [row.FolderId, Guid.NewGuid()] : [];
        Guid[] collections = references ? [row.FolderId] : [];
        Guid? folder = references ? Guid.NewGuid() : null;
        using var ct = new CancellationTokenSource();
        var store = new Mock<IFolderReadStore>(MockBehavior.Strict);
        store.Setup(x => x.ReadAsync(new FolderReadRequest(s_actor, Verifier, row.FolderId), ct.Token)).ReturnsAsync(new VaultResult<FolderReadDetails>(new FolderReadDetails(row, profiles, folder, collections)));
        var result = await Handler(store).HandleAsync(new GetFolderQuery(s_actor, Access, row.FolderId), ct.Token);
        Assert.True(result.Success);
        Assert.Contains("folder_found", result.Messages);
        var item = result.Data!;
        Assert.Equal(row.FolderId, item.FolderId);
        Assert.Equal(row.Revision, item.Revision);
        Assert.Equal(row.ServerSequence, item.ServerSequence);
        Assert.Equal(row.EditedAt, item.EditedAt);
        Assert.Equal(JsonSerializer.Deserialize<EncryptedEnvelope>(row.Envelope, ProtectionFixture.Json), item.Envelope);
        Assert.Equal(profiles.Order(), item.ProfileIds);
        Assert.Equal(collections.Order(), item.CollectionIds);
        Assert.Equal(folder, item.ParentFolderId);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(item, ProtectionFixture.Json));
        Assert.Equal(["collectionIds", "editedAt", "envelope", "folderId", "parentFolderId", "profileIds", "revision", "serverSequence"], json.RootElement.EnumerateObject().Select(x => x.Name).Order());
        store.VerifyAll();
    }
    [UnitTheory]
    [InlineData("nullFolder")]
    [InlineData("targetMismatch")]
    [InlineData("zeroId")]
    [InlineData("revisionZero")]
    [InlineData("revisionNegative")]
    [InlineData("revisionUnsafe")]
    [InlineData("sequenceZero")]
    [InlineData("sequenceNegative")]
    [InlineData("sequenceUnsafe")]
    [InlineData("defaultTime")]
    [InlineData("infinityTime")]
    [InlineData("offset")]
    [InlineData("precision")]
    [InlineData("nullProfiles")]
    [InlineData("nullCollections")]
    [InlineData("zeroProfile")]
    [InlineData("duplicateProfile")]
    [InlineData("zeroCollection")]
    [InlineData("duplicateCollection")]
    [InlineData("zeroParent")]
    [InlineData("selfParent")]
    public async Task GivenCorruptStoredDetails_WhenGetting_Then503WithoutAnyPartialData(string kind)
    {
        var good = Row(1);
        var row = kind switch
        {
            "nullFolder" => null!,
            "targetMismatch" => good with { FolderId = Guid.NewGuid() },
            "zeroId" => good with { FolderId = Guid.Empty },
            "revisionZero" => good with { Revision = 0 },
            "revisionNegative" => good with { Revision = -1 },
            "revisionUnsafe" => good with { Revision = ProtocolBinary.MaxInteger + 1 },
            "sequenceZero" => good with { ServerSequence = 0 },
            "sequenceNegative" => good with { ServerSequence = -1 },
            "sequenceUnsafe" => good with { ServerSequence = ProtocolBinary.MaxInteger + 1 },
            "defaultTime" => good with { EditedAt = default },
            "infinityTime" => good with { EditedAt = new DateTimeOffset(5, TimeSpan.Zero) },
            "offset" => good with { EditedAt = good.EditedAt.ToOffset(TimeSpan.FromHours(1)) },
            "precision" => good with { EditedAt = good.EditedAt.AddTicks(1) },
            _ => good
        };
        Guid[] profiles = kind switch { "nullProfiles" => null!, "zeroProfile" => [Guid.Empty], "duplicateProfile" => [s_actor, s_actor], _ => [] };
        Guid[] collections = kind switch { "nullCollections" => null!, "zeroCollection" => [Guid.Empty], "duplicateCollection" => [s_actor, s_actor], _ => [] };
        var result = await Handler(MockStore(new VaultResult<FolderReadDetails>(new FolderReadDetails(row, profiles, kind == "zeroParent" ? Guid.Empty : kind == "selfParent" ? good.FolderId : null, collections)))).HandleAsync(new GetFolderQuery(s_actor, Access, good.FolderId));
        Assert.Contains("persistence_unavailable", result.Errors);
        Assert.Null(result.Data);
    }
    [UnitTheory]
    [InlineData("not_found")]
    [InlineData("vault_access_denied")]
    [InlineData("persistence_unavailable")]
    public async Task GivenAllowlistedStoreError_WhenGetting_ThenReturnSafeErrorWithoutPayload(string error)
    { var result = await Handler(MockStore(new VaultResult<FolderReadDetails>(Error: error))).HandleAsync(new GetFolderQuery(s_actor, Access, Guid.NewGuid())); Assert.Contains(error, result.Errors); Assert.Null(result.Data); }
    [UnitTheory]
    [InlineData("nullResult")]
    [InlineData("nullData")]
    [InlineData("unknownError")]
    [InlineData("errorWithData")]
    [InlineData("successAsError")]
    [InlineData("authenticationAsError")]
    public async Task GivenBrokenStoreContract_WhenGetting_ThenFailClosedWithoutLeakingPrivateErrors(string kind)
    {
        var row = Row(1);
        VaultResult<FolderReadDetails>? data = kind switch { "nullResult" => null, "nullData" => new VaultResult<FolderReadDetails>(), "unknownError" => new VaultResult<FolderReadDetails>(Error: "SELECT private table failed"), "errorWithData" => new VaultResult<FolderReadDetails>(new FolderReadDetails(row, [], null, []), "not_found"), "successAsError" => new VaultResult<FolderReadDetails>(Error: "folder_found"), _ => new VaultResult<FolderReadDetails>(Error: "authentication_required") };
        var r = await Handler(MockStore(data!)).HandleAsync(new GetFolderQuery(s_actor, Access, row.FolderId));
        Assert.Contains("persistence_unavailable", r.Errors);
        Assert.Null(r.Data);
        Assert.DoesNotContain("SELECT private table failed", r.Errors);
    }
    [UnitFact]
    public async Task GivenCancelledCaller_WhenGetting_ThenPropagateBeforeStore()
    { using var ct = new CancellationTokenSource(); ct.Cancel(); var store = new Mock<IFolderReadStore>(MockBehavior.Strict); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler(store).HandleAsync(new GetFolderQuery(s_actor, Access, Guid.NewGuid()), ct.Token)); store.VerifyNoOtherCalls(); }
    [UnitFact]
    public async Task GivenStoreCancellation_WhenGetting_ThenPropagateSameCallerToken()
    { using var ct = new CancellationTokenSource(); var target = Guid.NewGuid(); var store = new Mock<IFolderReadStore>(MockBehavior.Strict); store.Setup(x => x.ReadAsync(new FolderReadRequest(s_actor, Verifier, target), ct.Token)).ThrowsAsync(new OperationCanceledException(ct.Token)); var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler(store).HandleAsync(new GetFolderQuery(s_actor, Access, target), ct.Token)); Assert.Equal(ct.Token, ex.CancellationToken); store.VerifyAll(); }
    [UnitTheory]
    [InlineData("nullBytes")]
    [InlineData("badJson")]
    [InlineData("nullJson")]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    [InlineData("case")]
    [InlineData("numericString")]
    [InlineData("format")]
    [InlineData("epochZero")]
    [InlineData("epochUnsafe")]
    [InlineData("salt")]
    [InlineData("nonce")]
    [InlineData("ciphertext")]
    [InlineData("tag")]
    [InlineData("padded")]
    public async Task GivenCorruptNativeEnvelope_WhenGetting_ThenRejectWholePayload(string kind)
    {
        var row = Row(2);
        var envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(row.Envelope, ProtectionFixture.Json)!;
        envelope = kind switch
        {
            "format" => envelope with { Format = "foreign" },
            "epochZero" => envelope with { KeyEpoch = 0 },
            "epochUnsafe" => envelope with { KeyEpoch = ProtocolBinary.MaxInteger + 1 },
            "salt" => envelope with { KeySalt = "AQ" },
            "nonce" => envelope with { Nonce = "AQ" },
            "ciphertext" => envelope with { Ciphertext = "" },
            "tag" => envelope with { Tag = "AQ" },
            "padded" => envelope with { KeySalt = envelope.KeySalt + "=" },
            _ => envelope
        };
        var json = JsonSerializer.Serialize(envelope, ProtectionFixture.Json);
        json = kind switch
        {
            "badJson" => "bad",
            "nullJson" => "null",
            "unknown" => json.Replace("{", "{\"secret\":1,"),
            "duplicate" => json.Replace("{", "{\"keyEpoch\":1,"),
            "case" => json.Replace("\"format\"", "\"Format\""),
            "numericString" => json.Replace("\"keyEpoch\":1", "\"keyEpoch\":\"1\""),
            _ => json
        };
        row = row with { Envelope = kind == "nullBytes" ? null! : Encoding.UTF8.GetBytes(json) };
        var result = await Handler(MockStore(new VaultResult<FolderReadDetails>(new FolderReadDetails(row, [], null, [])))).HandleAsync(new GetFolderQuery(s_actor, Access, row.FolderId));
        Assert.Contains("persistence_unavailable", result.Errors);
        Assert.Null(result.Data);
    }


    private static Mock<IFolderReadStore> MockStore(VaultResult<FolderReadDetails> result)
    { var store = new Mock<IFolderReadStore>(MockBehavior.Strict); store.Setup(x => x.ReadAsync(It.IsAny<FolderReadRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(result); return store; }
    private static GetFolderHandler Handler(Mock<IFolderReadStore> store) => new(store.Object);
    private static FolderListRow Row(long sequence) => new(Guid.NewGuid(), 1, sequence, DateTimeOffset.FromUnixTimeSeconds(1780000000), JsonSerializer.SerializeToUtf8Bytes(new EncryptedEnvelope("cerberus-content-v1", 1, ProtocolBinary.Encode(new byte[32]), ProtocolBinary.Encode(new byte[12]), "AQ", ProtocolBinary.Encode(new byte[16])), ProtectionFixture.Json));
}
