using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArturRios.Cerberus.Command.Profiles;
using ArturRios.Cerberus.Domain.Access;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Operations;
using ArturRios.Cerberus.Domain.Profiles;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Resources;
using ArturRios.Cerberus.Domain.Trash;
using ArturRios.Cerberus.TestSupport;
using ArturRios.Output;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
namespace ArturRios.Cerberus.WebApi.Tests;

[Collection("Registration host")]
public class ProfileAssociationHttpTests(RegistrationApiFixture fixture, SharedApiHost api) : SharedApiTest(api)
{
    [FunctionalTheory]
    [InlineData(CollectionGrantAccess.ReadOnly)]
    [InlineData(CollectionGrantAccess.ReadWrite)]
    public async Task GivenOwnedItemsAndSharedCollection_WhenSettingAndRemoving_ThenOrganizeProfileAndPreserveAllUnderlyingBytes(CollectionGrantAccess access)
    {
        using var additionalScoped1 = new ProtectionFixture();
        using var owner = new ProtectionFixture();
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var foreign = await Setup(owner);
        var s = await Setup(client);
        var own = await Items(s);
        var shared = await Items(foreign);
        await Grant(foreign, owner, s, client, shared.Collection, access);
        var p = await Add(s, client, scoped);
        var other = await Add(s, client, additionalScoped1);
        var before = await Content(s, foreign);
        var input = new ProfileAssociationInput(1, [own.Record.PublicId], [own.Folder.PublicId], [own.Collection.PublicId, shared.Collection.PublicId]);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var response = await Send(p.PublicId.ToString(), s.Access, input);
        var output = await Success(response);
        Assert.Equal(p.PublicId, output.ProfileId);
        Assert.Equal(2, output.Revision);
        Assert.True(output.ServerSequence > p.ServerSequence);
        Assert.Equal(input.RecordIds, output.RecordIds);
        Assert.Equal(input.FolderIds, output.FolderIds);
        Assert.Equal(input.CollectionIds.Order(), output.CollectionIds);
        await Visible(s, p.PublicId, input.RecordIds, input.FolderIds, input.CollectionIds);
        Assert.Equal(before, await Content(s, foreign));
        await using (var db = fixture.Context())
        { var row = await db.Profiles.SingleAsync(x => x.Id == p.Id); Assert.Equal(p.EditedAt, row.EditedAt); Assert.Equal(p.Envelope, row.Envelope); Assert.Equal(p.KeyWrappers, row.KeyWrappers); Assert.Empty(await db.ProfileRecords.Where(x => x.ProfileId == other.Id).ToArrayAsync()); }
        using var repeat = await Send(p.PublicId.ToString(), s.Access, input);
        await Failure(repeat, 409, "revision_conflict");
        using var identical = await Send(p.PublicId.ToString(), s.Access, input with { ExpectedRevision = 2 });
        Assert.Equal(3, (await Success(identical)).Revision);
        using var clear = await Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(3, [], [], []));
        Assert.Equal(4, (await Success(clear)).Revision);
        await Visible(s, p.PublicId, [], [], []);
        Assert.Equal(before, await Content(s, foreign));
    }
    [FunctionalTheory]
    [InlineData("grant")]
    [InlineData("ownerPins")]
    [InlineData("recipientPins")]
    public async Task GivenSelectedProfileAndCorruptGrantOutsideSelection_WhenAddingCollectionOverHttp_ThenNotFoundWithoutChangingProfileOrLinks(string kind)
    {
        using var owner = new ProtectionFixture();
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var foreign = await Setup(owner);
        var s = await Setup(client);
        var own = await Items(s);
        var shared = await Items(foreign);
        var grant = await Grant(foreign, owner, s, client, shared.Collection);
        var input = new ProfileAssociationInput(1, [own.Record.PublicId], [own.Folder.PublicId], [own.Collection.PublicId]);
        var profile = await Add(s, client, scoped, input);
        var selected = await Selected(s, profile.Id);
        await using (var db = fixture.Context())
        {
            if (kind == "grant")
            {
                await db.CollectionGrants.Where(x => x.Id == grant.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.RecipientKeyEnvelope, [1]));
            }
            else
            {
                await db.VaultProtections.Where(x => x.AccountId == (kind == "ownerPins" ? foreign.InternalId : s.InternalId)).ExecuteUpdateAsync(x => x.SetProperty(v => v.Material, [1]));
            }
        }
        var before = await Snapshot(s);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var response = await Send(profile.PublicId.ToString(), selected, input with { CollectionIds = [own.Collection.PublicId, shared.Collection.PublicId] });
        await Failure(response, 404, "not_found");
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalFact]
    public async Task GivenNonemptyCreateAndTrash_WhenUsingHttp_ThenReadActualSetsAndRetainResourcesWithSnapshot()
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var own = await Items(s);
        var ids = new ProfileAssociationInput(1, [own.Record.PublicId], [own.Folder.PublicId], [own.Collection.PublicId]);
        var p = await Add(s, client, scoped, ids);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        await Visible(s, p.PublicId, ids.RecordIds, ids.FolderIds, ids.CollectionIds);
        var before = await Content(s, s);
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/profiles/" + p.PublicId) { Content = JsonContent.Create(new { expectedRevision = 1 }) };
        request.Headers.Add("X-Cerberus-Vault-Access", s.Access);
        using var response = await Gateway.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = fixture.Context();
        Assert.False(await db.ProfileRecords.AnyAsync(x => x.ProfileId == p.Id));
        Assert.False(await db.ProfileFolders.AnyAsync(x => x.ProfileId == p.Id));
        Assert.False(await db.ProfileCollections.AnyAsync(x => x.ProfileId == p.Id));
        var operation = await db.TrashOperations.SingleAsync(x => x.RootResourceId == p.PublicId);
        var entry = await db.TrashEntries.SingleAsync(x => x.OperationId == operation.Id);
        var snapshot = JsonSerializer.Deserialize<ProfileAssociationSnapshot>(entry.AssociationSnapshot, ProtectionFixture.Json)!;
        Assert.Equal(ids.RecordIds, snapshot.RecordIds);
        Assert.Equal(ids.FolderIds, snapshot.FolderIds);
        Assert.Equal(ids.CollectionIds, snapshot.CollectionIds);
        Assert.Equal(before, await Content(s, s));
    }
    [FunctionalTheory]
    [InlineData("record")]
    [InlineData("folder")]
    [InlineData("collection")]
    [InlineData("revoked")]
    [InlineData("ownerClosing")]
    [InlineData("trash")]
    [InlineData("erased")]
    [InlineData("missing")]
    public async Task GivenHiddenOrUnknownAssociation_WhenSetting_ThenNonrevealing404AndNoMutation(string kind)
    {
        using var owner = new ProtectionFixture();
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var foreign = await Setup(owner);
        var s = await Setup(client);
        var own = await Items(s);
        var shared = await Items(foreign);
        var grant = await Grant(foreign, owner, s, client, shared.Collection);
        var p = await Add(s, client, scoped);
        var input = new ProfileAssociationInput(1, [own.Record.PublicId], [own.Folder.PublicId], [own.Collection.PublicId]);
        if (kind == "record")
        {
            input = input with { RecordIds = [shared.Record.PublicId] };
        }

        if (kind == "folder")
        {
            input = input with { FolderIds = [shared.Folder.PublicId] };
        }

        if (kind is "collection" or "revoked" or "ownerClosing")
        {
            input = input with { CollectionIds = [shared.Collection.PublicId] };
        }

        if (kind == "missing")
        {
            input = input with { RecordIds = [Guid.NewGuid()] };
        }

        await using (var db = fixture.Context())
        { if (kind == "collection") { await db.CollectionGrants.Where(x => x.Id == grant.Id).ExecuteDeleteAsync(); } if (kind == "revoked") { await db.CollectionGrants.Where(x => x.Id == grant.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.State, CollectionGrantState.Revoked)); } if (kind == "ownerClosing") { await db.Accounts.Where(x => x.Id == foreign.InternalId).ExecuteUpdateAsync(x => x.SetProperty(v => v.State, AccountState.ClosurePending)); } if (kind == "trash") { await db.Records.Where(x => x.Id == own.Record.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.DeletedAt, DateTimeOffset.UtcNow)); } if (kind == "erased") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = own.Record.PublicId, ResourceKind = "record", DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); } }
        var before = await Snapshot(s);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var response = await Send(p.PublicId.ToString(), s.Access, input);
        await Failure(response, 404, "not_found");
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("trash")]
    [InlineData("erased")]
    public async Task GivenHiddenProfile_WhenSetting_Then404BeforeRevisionDisclosure(string kind)
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var other = kind == "foreign" ? await Setup(client) : s;
        var p = await Add(other, client, scoped);
        await using (var db = fixture.Context())
        { if (kind == "trash") { await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.DeletedAt, DateTimeOffset.UtcNow)); } if (kind == "erased") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = p.PublicId, ResourceKind = "profile", DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); } }
        var before = await Snapshot(s);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var response = await Send((kind == "missing" ? Guid.NewGuid() : p.PublicId).ToString(), s.Access, new ProfileAssociationInput(9, [], [], []));
        await Failure(response, 404, "not_found");
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData("revoked", 403)]
    [InlineData("expired", 403)]
    [InlineData("policy", 403)]
    [InlineData("generation", 403)]
    [InlineData("closing", 404)]
    [InlineData("erased", 404)]
    public async Task GivenInvalidCurrentAccessOrAccount_WhenSetting_ThenDenyWithoutMutation(string kind, int status)
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var p = await Add(s, client, scoped);
        await using (var db = fixture.Context())
        { var session = await db.VaultAccessSessions.SingleAsync(x => x.AccountId == s.InternalId); if (kind == "revoked") { session.Revoked = true; } if (kind == "expired") { session.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1); } if (kind == "policy") { session.PolicyRevision++; } if (kind == "generation") { session.RevocationGeneration++; } if (kind == "closing") { await db.Accounts.Where(x => x.Id == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(v => v.State, AccountState.ClosurePending)); } if (kind == "erased") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = s.AccountId, ResourceKind = "account", DeletedAt = DateTimeOffset.UtcNow }); } await db.SaveChangesAsync(); }
        var before = await Snapshot(s);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var response = await Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(1, [], [], []));
        await Failure(response, status);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalFact]
    public async Task GivenSelectedAccess_WhenRetainingRemovingOrAddingLinks_ThenNeverExpandOwnScope()
    {
        using var additionalScoped1 = new ProtectionFixture();
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var own = await Items(s);
        var extra = await Items(s);
        var input = new ProfileAssociationInput(1, [own.Record.PublicId], [own.Folder.PublicId], [own.Collection.PublicId]);
        var p = await Add(s, client, scoped, input);
        var other = await Add(s, client, additionalScoped1);
        var selected = await Selected(s, p.Id);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var retained = await Send(p.PublicId.ToString(), selected, input);
        Assert.Equal(2, (await Success(retained)).Revision);
        var before = await Snapshot(s);
        using var expand = await Send(p.PublicId.ToString(), selected, input with { ExpectedRevision = 2, RecordIds = [extra.Record.PublicId] });
        await Failure(expand, 404);
        using var escape = await Send(other.PublicId.ToString(), selected, new ProfileAssociationInput(1, [], [], []));
        await Failure(escape, 404);
        Assert.Equal(before, await Snapshot(s));
        using var remove = await Send(p.PublicId.ToString(), selected, new ProfileAssociationInput(2, [], [], []));
        Assert.Equal(3, (await Success(remove)).Revision);
        await Visible(s, p.PublicId, [], [], []);
    }
    [FunctionalFact]
    public async Task GivenConcurrentSetRequests_WhenCommitting_ThenOneWinnerAndOneStaleConflict()
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var own = await Items(s);
        var p = await Add(s, client, scoped);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        var responses = await Task.WhenAll(Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(1, [own.Record.PublicId], [], [])), Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(1, [], [own.Folder.PublicId], [])));
        try
        { Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK); var winner = await Success(responses.Single(x => x.StatusCode == HttpStatusCode.OK)); await Failure(responses.Single(x => x.StatusCode != HttpStatusCode.OK), 409); await Visible(s, p.PublicId, winner.RecordIds, winner.FolderIds, winner.CollectionIds); }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }
    [FunctionalTheory]
    [InlineData("actor", 400)]
    [InlineData("vaultAccess", 400)]
    [InlineData("profileId", 400)]
    [InlineData("envelope", 400)]
    [InlineData("editedAt", 400)]
    [InlineData("missingRecordIds", 400)]
    [InlineData("missingFolderIds", 400)]
    [InlineData("missingCollectionIds", 400)]
    [InlineData("missingRevision", 400)]
    [InlineData("null", 400)]
    [InlineData("duplicate", 400)]
    [InlineData("zeroId", 400)]
    [InlineData("uppercaseId", 400)]
    [InlineData("numericString", 400)]
    [InlineData("unsafe", 400)]
    [InlineData("fraction", 400)]
    [InlineData("duplicateProperty", 400)]
    [InlineData("wrongCase", 400)]
    [InlineData("bom", 400)]
    [InlineData("encoding", 400)]
    [InlineData("charset", 400)]
    [InlineData("invalidUtf8", 400)]
    public async Task GivenMalformedBody_WhenSetting_Then400WithNoStateChanges(string kind, int status)
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var p = await Add(s, client, scoped);
        var raw = "{\"expectedRevision\":1,\"recordIds\":[],\"folderIds\":[],\"collectionIds\":[]}";
        if (kind is "actor" or "vaultAccess" or "profileId" or "envelope" or "editedAt")
        {
            raw = raw.Insert(1, "\"" + kind + "\":null,");
        }

        if (kind == "missingRevision")
        {
            raw = raw.Replace("\"expectedRevision\":1,", "");
        }

        if (kind == "missingRecordIds")
        {
            raw = raw.Replace("\"recordIds\":[],", "");
        }

        if (kind == "missingFolderIds")
        {
            raw = raw.Replace("\"folderIds\":[],", "");
        }

        if (kind == "missingCollectionIds")
        {
            raw = raw.Replace(",\"collectionIds\":[]", "");
        }

        if (kind == "null")
        {
            raw = raw.Replace("\"recordIds\":[]", "\"recordIds\":null");
        }

        if (kind == "duplicate")
        {
            raw = raw.Replace("\"folderIds\":[]", "\"folderIds\":[\"" + p.PublicId + "\",\"" + p.PublicId + "\"]");
        }

        if (kind == "zeroId")
        {
            raw = raw.Replace("\"recordIds\":[]", "\"recordIds\":[\"00000000-0000-0000-0000-000000000000\"]");
        }

        if (kind == "uppercaseId")
        {
            raw = raw.Replace("\"recordIds\":[]", "\"recordIds\":[\"ABCDEFAB-1234-1234-1234-ABCDEFABCDEF\"]");
        }

        if (kind == "numericString")
        {
            raw = raw.Replace(":1,", ":\"1\",");
        }

        if (kind == "unsafe")
        {
            raw = raw.Replace(":1,", ":9007199254740992,");
        }

        if (kind == "fraction")
        {
            raw = raw.Replace(":1,", ":1.5,");
        }

        if (kind == "duplicateProperty")
        {
            raw = raw.Insert(1, "\"recordIds\":[],");
        }

        if (kind == "wrongCase")
        {
            raw = raw.Replace("recordIds", "RecordIds");
        }

        var bytes = kind == "invalidUtf8" ? [255] : kind == "bom" ? [239, 187, 191, .. Encoding.UTF8.GetBytes(raw)] : Encoding.UTF8.GetBytes(raw);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        var before = await Snapshot(s);
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/profiles/" + p.PublicId + "/associations") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = kind == "charset" ? "iso-8859-1" : "utf-8" };
        if (kind == "encoding")
        {
            request.Content.Headers.ContentEncoding.Add("gzip");
        }

        request.Headers.Add("X-Cerberus-Vault-Access", s.Access);
        using var response = await Gateway.Client.SendAsync(request);
        await Failure(response, status);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData("route", 400)]
    [InlineData("uppercaseRoute", 400)]
    [InlineData("zeroRoute", 400)]
    [InlineData("query", 400)]
    [InlineData("multiple", 400)]
    [InlineData("malformed", 400)]
    [InlineData("missing", 401)]
    public async Task GivenInvalidRouteQueryOrHeader_WhenSetting_ThenRejectWithoutMutation(string kind, int status)
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var p = await Add(s, client, scoped);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        var before = await Snapshot(s);
        var id = kind == "route" ? "not-a-guid" : kind == "uppercaseRoute" ? "ABCDEFAB-1234-1234-1234-ABCDEFABCDEF" : kind == "zeroRoute" ? Guid.Empty.ToString() : p.PublicId.ToString();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/profiles/" + id + "/associations" + (kind == "query" ? "?unexpected=1" : "")) { Content = JsonContent.Create(new ProfileAssociationInput(1, [], [], [])) };
        if (kind != "missing")
        {
            request.Headers.TryAddWithoutValidation("X-Cerberus-Vault-Access", kind == "malformed" ? "bad" : s.Access);
        }

        if (kind == "multiple")
        {
            request.Headers.TryAddWithoutValidation("X-Cerberus-Vault-Access", s.Access);
        }

        using var response = await Gateway.Client.SendAsync(request);
        await Failure(response, status);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalFact]
    public async Task GivenExplicitEmptyAccessHeader_WhenSetting_Then400()
    {
        using var client = new ProtectionFixture();
        var state = await Setup(client);
        using var host = new WebApplicationFactory<Program>();
        var context = await host.Server.SendAsync(c => { c.Request.Method = "PUT"; c.Request.Path = "/api/profiles/" + Guid.NewGuid() + "/associations"; c.Request.Headers.Authorization = "Bearer " + RegistrationApiFixture.Token(state.Actor); c.Request.Headers["X-Cerberus-Vault-Access"] = ""; c.Request.ContentType = "application/json"; c.Request.Body = new MemoryStream("{\"expectedRevision\":1,\"recordIds\":[],\"folderIds\":[],\"collectionIds\":[]}"u8.ToArray()); c.Request.ContentLength = c.Request.Body.Length; });
        Assert.Equal(400, context.Response.StatusCode);
    }
    [FunctionalTheory]
    [InlineData("missing", 401)]
    [InlineData("foreignScope", 401)]
    [InlineData("deleted", 401)]
    [InlineData("unavailable", 503)]
    public async Task GivenInvalidIdentity_WhenSetting_ThenFailClosedBeforeMutation(string kind, int status)
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var p = await Add(s, client, scoped);
        var before = await Snapshot(s);
        if (kind is "deleted" or "unavailable")
        {
            fixture.Users[s.Actor + "@example.test"] = new RegistrationApiFixture.User(s.Actor, "fixture-password", Deleted: kind == "deleted", IdentityUnavailable: kind == "unavailable");
        }

        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/profiles/" + p.PublicId + "/associations") { Content = JsonContent.Create(new ProfileAssociationInput(1, [], [], [])) };
        if (kind != "missing")
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RegistrationApiFixture.Token(s.Actor, kind == "foreignScope" ? Guid.NewGuid() : null));
        }

        request.Headers.Add("X-Cerberus-Vault-Access", s.Access);
        using var response = await Gateway.Client.SendAsync(request);
        await Failure(response, status);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalFact]
    public async Task GivenMembershipInsertFailure_WhenSetting_Then503RollsBackAllSetsAndMetadataAndRetrySucceeds()
    {
        using var client = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(client);
        var old = await Items(s);
        var next = await Items(s);
        var p = await Add(s, client, scoped, new ProfileAssociationInput(1, [old.Record.PublicId], [old.Folder.PublicId], [old.Collection.PublicId]));
        Authorize(RegistrationApiFixture.Token(s.Actor));
        var before = await Snapshot(s);
        await using var db = fixture.Context();
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE cerberus.fixture_reject_profile_link(profile_id bigint NOT NULL); CREATE FUNCTION cerberus.reject_fixture_profile_link() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF EXISTS(SELECT 1 FROM cerberus.fixture_reject_profile_link WHERE profile_id=NEW.profile_id) THEN RAISE EXCEPTION 'synthetic link insert failure' USING ERRCODE='08006'; END IF; RETURN NEW; END $$; CREATE TRIGGER reject_fixture_profile_link BEFORE INSERT ON cerberus.profile_record FOR EACH ROW EXECUTE FUNCTION cerberus.reject_fixture_profile_link();");
        try
        { await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO cerberus.fixture_reject_profile_link(profile_id) VALUES ({p.Id})"); using var failed = await Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(1, [next.Record.PublicId], [next.Folder.PublicId], [next.Collection.PublicId])); await Failure(failed, 503); Assert.Equal(before, await Snapshot(s)); }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS reject_fixture_profile_link ON cerberus.profile_record; DROP FUNCTION IF EXISTS cerberus.reject_fixture_profile_link(); DROP TABLE IF EXISTS cerberus.fixture_reject_profile_link;"); }
        using var retry = await Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(1, [next.Record.PublicId], [next.Folder.PublicId], [next.Collection.PublicId]));
        await Success(retry);
        await Visible(s, p.PublicId, [next.Record.PublicId], [next.Folder.PublicId], [next.Collection.PublicId]);
    }
    [FunctionalFact]
    public async Task GivenOwnedResourcesAndNativeGrant_WhenRotatingThroughHttp_ThenCommitCompleteManifestAndRevokeOldAccess()
    {
        using var owner = new ProtectionFixture();
        using var recipient = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await Setup(owner);
        var other = await Setup(recipient);
        var items = await Items(s);
        var grant = await Grant(s, owner, other, recipient, items.Collection);
        var p = await Add(s, owner, scoped);
        var wrappers = JsonSerializer.Deserialize<ProfileKeyWrappers>(p.KeyWrappers, ProtectionFixture.Json)!;
        var c = new ProtectionChange(s.AccountId, 1, 1, "rotate-content", owner.Rewrap(), [
            new ContentReplacement("account",s.AccountId,1,Envelope() with {KeyEpoch=2}),new ContentReplacement("profile",p.PublicId,1,Envelope() with {KeyEpoch=2},wrappers with {MasterKeyWrapper=owner.Wrap(s.AccountId,"profile",p.PublicId,s.Actor,2,2)}),
            new ContentReplacement("record",items.Record.PublicId,1,Envelope() with {KeyEpoch=2}),new ContentReplacement("folder",items.Folder.PublicId,1,Envelope() with {KeyEpoch=2}),new ContentReplacement("collection",items.Collection.PublicId,1,Envelope() with {KeyEpoch=2})])
        { GrantReplacements = [new CollectionGrantReplacement(grant.PublicId, 1, owner.WrapGrant(s.AccountId, items.Collection.PublicId, grant.PublicId, other.Actor, recipient.Material.RecipientKey, 2, 2))] };
        var raw = JsonSerializer.SerializeToUtf8Bytes(c, ProtectionFixture.Json);
        Authorize(RegistrationApiFixture.Token(s.Actor));
        using var issued = await Gateway.Client.PostAsJsonAsync("/api/vault/challenges", new { operation = "change-protection", requestHash = ProtocolBinary.Encode(SHA256.HashData(raw)) });
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        using var doc = JsonDocument.Parse(await issued.Content.ReadAsStringAsync());
        var challenge = doc.RootElement.GetProperty("data").GetProperty("challenge").Deserialize<VaultProofChallenge>(ProtectionFixture.Json)!;
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/vault/protection") { Content = new ByteArrayContent(raw) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Cerberus-Vault-Access", s.Access);
        request.Headers.Add("X-Cerberus-Challenge-Id", challenge.ChallengeId.ToString());
        request.Headers.Add("X-Cerberus-Proof", owner.Sign(challenge));
        using var response = await Gateway.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = fixture.Context();
        Assert.Equal(2, (await db.Records.SingleAsync(x => x.Id == items.Record.Id)).Revision);
        Assert.Equal(2, (await db.Folders.SingleAsync(x => x.Id == items.Folder.Id)).Revision);
        Assert.Equal(2, (await db.Collections.SingleAsync(x => x.Id == items.Collection.Id)).KeyEpoch);
        var stored = await db.CollectionGrants.SingleAsync(x => x.Id == grant.Id);
        Assert.Equal(2, stored.Revision);
        Assert.Equal(c.GrantReplacements[0].KeyEnvelope, JsonSerializer.Deserialize<RecipientEnvelope>(stored.RecipientKeyEnvelope, ProtectionFixture.Json));
        using var denied = await Send(p.PublicId.ToString(), s.Access, new ProfileAssociationInput(2, [], [], []));
        await Failure(denied, 403);
    }
    private sealed record State(Guid Actor, Guid AccountId, long InternalId, string Access);
    private sealed record ResourceSet(VaultRecord Record, VaultFolder Folder, VaultCollection Collection);
    private async Task<State> Setup(ProtectionFixture client)
    { var actor = Guid.NewGuid(); fixture.Users[actor + "@example.test"] = new RegistrationApiFixture.User(actor, "fixture-password"); await using var db = fixture.Context(); var a = new Account { PublicId = Guid.NewGuid(), HeimdallPublicId = actor, DetailsEnvelope = JsonSerializer.SerializeToUtf8Bytes(Envelope(), ProtectionFixture.Json) }; db.Accounts.Add(a); await db.SaveChangesAsync(); var access = ProtectionFixture.Encode(RandomNumberGenerator.GetBytes(32)); OpaqueAccessHandle.TryHash(access, out var verifier); db.VaultProtections.Add(new VaultProtection { AccountId = a.Id, Material = JsonSerializer.SerializeToUtf8Bytes(client.Material, ProtectionFixture.Json) }); db.VaultAccessSessions.Add(new VaultAccessSession { AccountId = a.Id, HandleVerifier = verifier, IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), PolicyRevision = 1, RevocationGeneration = 1 }); await db.SaveChangesAsync(); return new State(actor, a.PublicId, a.Id, access); }
    private async Task<ResourceSet> Items(State s)
    { var bytes = JsonSerializer.SerializeToUtf8Bytes(Envelope(), ProtectionFixture.Json); var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); var record = new VaultRecord { PublicId = Guid.NewGuid(), AccountId = s.InternalId, Envelope = bytes, EditedAt = now }; var folder = new VaultFolder { PublicId = Guid.NewGuid(), AccountId = s.InternalId, Envelope = bytes, EditedAt = now }; var collection = new VaultCollection { PublicId = Guid.NewGuid(), AccountId = s.InternalId, Envelope = bytes, EditedAt = now }; await using var db = fixture.Context(); db.Records.Add(record); db.Folders.Add(folder); db.Collections.Add(collection); await db.SaveChangesAsync(); return new ResourceSet(record, folder, collection); }
    private async Task<CollectionGrant> Grant(State owner, ProtectionFixture author, State recipient, ProtectionFixture client, VaultCollection collection, CollectionGrantAccess access = CollectionGrantAccess.ReadOnly)
    { var id = Guid.NewGuid(); var grant = new CollectionGrant { PublicId = id, CollectionId = collection.Id, RecipientAccountId = recipient.InternalId, Access = access, RecipientKeyEnvelope = JsonSerializer.SerializeToUtf8Bytes(author.WrapGrant(owner.AccountId, collection.PublicId, id, recipient.Actor, client.Material.RecipientKey), ProtectionFixture.Json) }; await using var db = fixture.Context(); db.CollectionGrants.Add(grant); await db.SaveChangesAsync(); return grant; }
    private async Task<Profile> Add(State s, ProtectionFixture client, ProtectionFixture scoped, ProfileAssociationInput? ids = null)
    { var id = Guid.NewGuid(); var input = new ProfileCreateInput(id, Envelope(), new ProfileKeyWrappers("Master", scoped.Material.UnlockVerifier, client.Wrap(s.AccountId, "profile", id, s.Actor), null), DateTimeOffset.UtcNow, ids?.RecordIds ?? [], ids?.FolderIds ?? [], ids?.CollectionIds ?? []); using var request = new HttpRequestMessage(HttpMethod.Post, "/api/profiles") { Content = JsonContent.Create(input) }; request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RegistrationApiFixture.Token(s.Actor)); request.Headers.Add("X-Cerberus-Vault-Access", s.Access); using var response = await Gateway.Client.SendAsync(request); Assert.Equal(HttpStatusCode.Created, response.StatusCode); await using var db = fixture.Context(); return await db.Profiles.AsNoTracking().SingleAsync(x => x.PublicId == id); }
    private async Task<string> Selected(State s, long profile)
    { var access = ProtectionFixture.Encode(RandomNumberGenerator.GetBytes(32)); OpaqueAccessHandle.TryHash(access, out var verifier); await using var db = fixture.Context(); db.VaultAccessSessions.Add(new VaultAccessSession { AccountId = s.InternalId, HandleVerifier = verifier, ProfileId = profile, IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), PolicyRevision = 1, RevocationGeneration = 1 }); await db.SaveChangesAsync(); return access; }
    private static EncryptedEnvelope Envelope() => new("cerberus-content-v1", 1, ProtectionFixture.Encode(RandomNumberGenerator.GetBytes(32)), ProtectionFixture.Encode(RandomNumberGenerator.GetBytes(12)), "AQID", ProtectionFixture.Encode(new byte[16]));
    private Task<HttpResponseMessage> Send(string id, string? access, ProfileAssociationInput input) { var request = new HttpRequestMessage(HttpMethod.Put, "/api/profiles/" + id + "/associations") { Content = JsonContent.Create(input) }; if (access is not null) { request.Headers.TryAddWithoutValidation("X-Cerberus-Vault-Access", access); } return Gateway.Client.SendAsync(request); }
    private async Task Visible(State s, Guid id, Guid[] records, Guid[] folders, Guid[] collections)
    { foreach (var path in new[] { "/api/profiles/" + id, "/api/profiles" }) { using var request = new HttpRequestMessage(HttpMethod.Get, path); request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RegistrationApiFixture.Token(s.Actor)); request.Headers.Add("X-Cerberus-Vault-Access", s.Access); using var response = await Gateway.Client.SendAsync(request); Assert.Equal(HttpStatusCode.OK, response.StatusCode); using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); var data = doc.RootElement.GetProperty("data"); if (path == "/api/profiles") { data = data.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("profileId").GetGuid() == id); } foreach (var pair in new[] { ("recordIds", records), ("folderIds", folders), ("collectionIds", collections) }) { Assert.Equal(pair.Item2.Order(), data.GetProperty(pair.Item1).EnumerateArray().Select(x => x.GetGuid()).Order()); } } }
    private async Task<string> Content(State s, State foreign) { await using var db = fixture.Context(); var owners = new[] { s.InternalId, foreign.InternalId }; return JsonSerializer.Serialize(new { Records = await db.Records.AsNoTracking().Where(x => owners.Contains(x.AccountId)).OrderBy(x => x.Id).ToArrayAsync(), Folders = await db.Folders.AsNoTracking().Where(x => owners.Contains(x.AccountId)).OrderBy(x => x.Id).ToArrayAsync(), Collections = await db.Collections.AsNoTracking().Where(x => owners.Contains(x.AccountId)).OrderBy(x => x.Id).ToArrayAsync(), Grants = await db.CollectionGrants.AsNoTracking().Where(x => owners.Contains(x.RecipientAccountId)).OrderBy(x => x.Id).ToArrayAsync() }); }
    private async Task<string> Snapshot(State s) { await using var db = fixture.Context(); var profiles = await db.Profiles.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(); var ids = profiles.Select(x => x.Id).ToArray(); return JsonSerializer.Serialize(new { Profiles = profiles, Records = await db.ProfileRecords.AsNoTracking().Where(x => ids.Contains(x.ProfileId)).OrderBy(x => x.ProfileId).ThenBy(x => x.RecordId).ToArrayAsync(), Folders = await db.ProfileFolders.AsNoTracking().Where(x => ids.Contains(x.ProfileId)).OrderBy(x => x.ProfileId).ThenBy(x => x.FolderId).ToArrayAsync(), Collections = await db.ProfileCollections.AsNoTracking().Where(x => ids.Contains(x.ProfileId)).OrderBy(x => x.ProfileId).ThenBy(x => x.CollectionId).ToArrayAsync() }); }
    private static async Task<SetProfileAssociationsOutput> Success(HttpResponseMessage response) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl?.NoStore); var result = await response.Content.ReadFromJsonAsync<DataOutput<SetProfileAssociationsOutput>>(); Assert.True(result!.Success); using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); Assert.Equal(["collectionIds", "folderIds", "profileId", "recordIds", "revision", "serverSequence"], doc.RootElement.GetProperty("data").EnumerateObject().Select(x => x.Name).Order()); return result.Data!; }
    private static async Task Failure(HttpResponseMessage response, int status, string? error = null)
    {
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        if (doc.RootElement.TryGetProperty("data", out var data))
        {
            Assert.Equal(JsonValueKind.Null, data.ValueKind);
        }

        if (error is not null)
        {
            Assert.Contains(error, doc.RootElement.GetProperty("errors").EnumerateArray().Select(x => x.GetString()));
        }
    }
}
