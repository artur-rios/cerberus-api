using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using ArturRios.Cerberus.Data.Folders;
using ArturRios.Cerberus.Data.Profiles;
using ArturRios.Cerberus.Domain.Access;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Folders;
using ArturRios.Cerberus.Domain.Operations;
using ArturRios.Cerberus.Domain.Profiles;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Resources;
using ArturRios.Cerberus.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
namespace ArturRios.Cerberus.Data.Tests;

public class FolderCreateStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [FunctionalTheory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task GivenAccountWideAccess_WhenCreatingWithOwnedRelationships_ThenPersistOnlyNewCiphertextLinksAndParentMetadata(int profiles, bool folder)
    {
        using var owner = new ProtectionFixture();
        using var first = new ProtectionFixture();
        using var second = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var f = folder ? await Folder(s) : null;
        var parents = new List<Profile>();
        if (profiles > 0)
        { parents.Add(await Profile(s, owner, first, f)); parents.Add(await Profile(s, owner, second, f)); }
        var input = Input([.. parents.Select(p => p.PublicId)], f?.PublicId);
        var protectedBefore = await Protected(s);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default);
        Assert.Null(result.Error);
        Assert.Equal(input.FolderId, result.Data!.FolderId);
        Assert.Equal(1, result.Data.Revision);
        Assert.True(result.Data.ServerSequence > 0);
        Assert.Equal(Normalize(input.EditedAt), result.Data.EditedAt);
        Assert.Equal(protectedBefore, await Protected(s));
        await using var db = fixture.CreateContext();
        var row = await db.Folders.SingleAsync(x => x.PublicId == input.FolderId);
        Assert.Equal(s.InternalId, row.AccountId);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(input.Envelope, ProtectionFixture.Json), row.Envelope);
        Assert.Equal(f?.Id, row.ParentFolderId);
        Assert.Equal(result.Data.ServerSequence, row.ServerSequence);
        Assert.Null(row.DeletedAt);
        Assert.Null(row.PurgeAt);
        Assert.Equal(parents.Select(p => p.Id).Order(), await db.ProfileFolders.Where(x => x.FolderId == row.Id).OrderBy(x => x.ProfileId).Select(x => x.ProfileId).ToArrayAsync());
        foreach (var p in parents)
        { var current = await db.Profiles.AsNoTracking().SingleAsync(x => x.Id == p.Id); Assert.Equal(p.Revision + 1, current.Revision); Assert.True(current.ServerSequence > p.ServerSequence); Assert.Equal(p.EditedAt, current.EditedAt); Assert.Equal(p.Envelope, current.Envelope); Assert.Equal(p.KeyWrappers, current.KeyWrappers); var view = await new ProfileReadStore(fixture).ReadAsync(new ProfileReadRequest(s.Actor, s.Verifier, p.PublicId), default); Assert.Contains(input.FolderId, view.Data!.FolderIds); Assert.Equal((f is null ? new[] { input.FolderId } : [f.PublicId, input.FolderId]).Order(), view.Data.FolderIds.Order()); }
        if (f is not null)
        { var current = await db.Folders.AsNoTracking().SingleAsync(x => x.Id == f.Id); Assert.Equal(f.Revision + 1, current.Revision); Assert.True(current.ServerSequence > f.ServerSequence); Assert.Equal(f.Envelope, current.Envelope); Assert.Equal(f.EditedAt, current.EditedAt); }
    }
    [FunctionalTheory]
    [InlineData("none")]
    [InlineData("direct")]
    [InlineData("descendant")]
    public async Task GivenSelectedAccess_WhenCreatingWithinSelection_ThenAttachNewFolderOnlyToSelectedProfile(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        using var otherKey = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var target = kind == "descendant" ? await Folder(s, root.Id) : root;
        var p = await Profile(s, owner, scoped, root);
        var other = await Profile(s, owner, otherKey);
        var verifier = await Selected(s, p.Id);
        var beforeOther = JsonSerializer.Serialize(other);
        var input = Input([p.PublicId], kind == "none" ? null : target.PublicId);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, verifier, input), default);
        Assert.Null(result.Error);
        await using var db = fixture.CreateContext();
        var newFolder = await db.Folders.SingleAsync(x => x.PublicId == input.FolderId);
        Assert.Equal(p.Id, Assert.Single(await db.ProfileFolders.Where(x => x.FolderId == newFolder.Id).ToArrayAsync()).ProfileId);
        Assert.Equal(beforeOther, JsonSerializer.Serialize(await db.Profiles.AsNoTracking().SingleAsync(x => x.Id == other.Id)));
        Assert.Contains(input.FolderId, (await new ProfileReadStore(fixture).ReadAsync(new ProfileReadRequest(s.Actor, verifier, p.PublicId), default)).Data!.FolderIds);
        Assert.Equal("not_found", (await new ProfileReadStore(fixture).ReadAsync(new ProfileReadRequest(s.Actor, verifier, other.PublicId), default)).Error);
    }
    [FunctionalTheory]
    [InlineData("unlinked", 403)]
    [InlineData("otherProfile", 404)]
    [InlineData("multipleProfiles", 404)]
    [InlineData("outsideFolder", 404)]
    [InlineData("corruptOutsideFolder", 404)]
    public async Task GivenSelectedAccess_WhenAttemptingScopeExpansion_ThenDenyWithoutMutation(string kind, int status)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        using var otherKey = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var p = await Profile(s, owner, scoped);
        var other = await Profile(s, owner, otherKey);
        var folder = await Folder(s);
        var verifier = await Selected(s, p.Id);
        if (kind == "corruptOutsideFolder")
        { await using var db = fixture.CreateContext(); await db.Folders.Where(x => x.Id == folder.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Revision, 0)); }
        var input = Input(kind == "unlinked" ? [] : kind == "otherProfile" ? [other.PublicId] : kind == "multipleProfiles" ? [p.PublicId, other.PublicId] : [p.PublicId], kind is "outsideFolder" or "corruptOutsideFolder" ? folder.PublicId : null);
        var before = await Snapshot(s);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, verifier, input), default);
        Assert.Equal(status == 403 ? "vault_access_denied" : "not_found", result.Error);
        Assert.Null(result.Data);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData("profileForeign")]
    [InlineData("profileMissing")]
    [InlineData("profileTrash")]
    [InlineData("profileTerminal")]
    [InlineData("folderForeign")]
    [InlineData("folderMissing")]
    [InlineData("folderTrash")]
    [InlineData("folderTerminal")]
    [InlineData("ancestorTrash")]
    [InlineData("ancestorTerminal")]
    [InlineData("closing")]
    [InlineData("accountTerminal")]
    [InlineData("accountMissing")]
    public async Task GivenHiddenTargetOrAccount_WhenCreating_ThenNonrevealing404WithoutMutation(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var foreign = await ProfileSetup.Create(fixture, owner);
        var p = await Profile(kind == "profileForeign" ? foreign : s, owner, scoped);
        var root = await Folder(kind == "folderForeign" ? foreign : s);
        var folder = kind.StartsWith("ancestor", StringComparison.Ordinal) ? await Folder(s, root.Id) : root;
        var input = Input([kind == "profileMissing" ? Guid.NewGuid() : p.PublicId], kind == "folderMissing" ? Guid.NewGuid() : folder.PublicId);
        var actor = s.Actor;
        await using (var db = fixture.CreateContext())
        {
            if (kind == "profileTrash")
            {
                await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.DeletedAt, DateTimeOffset.UtcNow));
            }

            if (kind is "folderTrash" or "ancestorTrash")
            {
                await db.Folders.Where(x => x.Id == (kind == "folderTrash" ? folder.Id : root.Id)).ExecuteUpdateAsync(x => x.SetProperty(v => v.DeletedAt, DateTimeOffset.UtcNow));
            }

            if (kind == "closing")
            {
                await db.Accounts.Where(x => x.Id == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(v => v.State, AccountState.ClosurePending));
            }

            if (kind is "profileTerminal" or "folderTerminal" or "ancestorTerminal" or "accountTerminal")
            {
                db.TerminalErasures.Add(new TerminalErasure { ResourceId = kind == "profileTerminal" ? p.PublicId : kind == "accountTerminal" ? s.AccountId : kind == "ancestorTerminal" ? root.PublicId : folder.PublicId, ResourceKind = kind == "profileTerminal" ? "profile" : kind == "accountTerminal" ? "account" : "folder", DeletedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            if (kind == "accountMissing")
            {
                actor = Guid.NewGuid();
            }
        }
        var before = await Snapshot(s);
        var result = await Store().CreateAsync(new FolderCreateRequest(actor, s.Verifier, input), default);
        Assert.Equal("not_found", result.Error);
        Assert.Null(result.Data);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData(CollectionGrantAccess.ReadOnly)]
    [InlineData(CollectionGrantAccess.ReadWrite)]
    public async Task GivenRecipientGrant_WhenCreatingInForeignFolder_ThenCannotCreateForAnotherOwner(CollectionGrantAccess access)
    {
        using var owner = new ProtectionFixture();
        using var recipient = new ProtectionFixture();
        var foreign = await ProfileSetup.Create(fixture, owner);
        var s = await ProfileSetup.Create(fixture, recipient);
        var items = await AssociationSetup.Items(fixture, foreign);
        await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection, access);
        var before = await Snapshot(s);
        var foreignBefore = await Snapshot(foreign);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([], items.Folder.PublicId)), default);
        Assert.Equal("not_found", result.Error);
        Assert.Null(result.Data);
        Assert.Equal(before, await Snapshot(s));
        Assert.Equal(foreignBefore, await Snapshot(foreign));
    }
    [FunctionalTheory]
    [InlineData("missing")]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("policy")]
    [InlineData("generation")]
    [InlineData("danglingSelection")]
    [InlineData("foreignSelection")]
    [InlineData("trashedSelection")]
    [InlineData("terminalSelection")]
    [InlineData("disabledWithExpiry")]
    public async Task GivenInvalidCurrentSession_WhenCreating_Then403WithoutMutation(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var foreign = await ProfileSetup.Create(fixture, owner);
        var p = await Profile(kind == "foreignSelection" ? foreign : s, owner, scoped);
        var verifier = s.Verifier;
        await using (var db = fixture.CreateContext())
        { var v = await db.VaultAccessSessions.SingleAsync(x => x.AccountId == s.InternalId); if (kind == "missing") { verifier = "missing"; } if (kind == "revoked") { v.Revoked = true; } if (kind == "expired") { v.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1); } if (kind == "future") { v.IssuedAt = DateTimeOffset.UtcNow.AddHours(1); } if (kind == "policy") { v.PolicyRevision++; } if (kind == "generation") { v.RevocationGeneration++; } if (kind == "danglingSelection") { v.ProfileId = long.MaxValue; } if (kind is "foreignSelection" or "trashedSelection" or "terminalSelection") { v.ProfileId = p.Id; } if (kind == "trashedSelection") { await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.DeletedAt, DateTimeOffset.UtcNow)); } if (kind == "terminalSelection") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = p.PublicId, ResourceKind = "profile", DeletedAt = DateTimeOffset.UtcNow }); } if (kind == "disabledWithExpiry") { await db.Accounts.Where(x => x.Id == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(a => a.RenewalEnabled, false)); } await db.SaveChangesAsync(); }
        var before = await Snapshot(s);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, verifier, Input([p.PublicId])), default);
        Assert.Equal("vault_access_denied", result.Error);
        Assert.Null(result.Data);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalFact]
    public async Task GivenDisabledRenewalWithNullExpiry_WhenCreating_ThenAcceptCurrentAuthority()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); await using (var db = fixture.CreateContext()) { await db.Accounts.Where(x => x.Id == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(a => a.RenewalEnabled, false)); await db.VaultAccessSessions.Where(x => x.AccountId == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(v => v.ExpiresAt, (DateTimeOffset?)null)); } Assert.Null((await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input()), default)).Error); }
    [FunctionalTheory]
    [InlineData("profileRevision", 0, 503)]
    [InlineData("profileRevision", 9007199254740992, 503)]
    [InlineData("profileRevision", 9007199254740991, 409)]
    [InlineData("profileSequence", 0, 503)]
    [InlineData("profileSequence", 9007199254740992, 503)]
    [InlineData("folderRevision", 0, 503)]
    [InlineData("folderRevision", 9007199254740992, 503)]
    [InlineData("folderRevision", 9007199254740991, 409)]
    [InlineData("folderSequence", 0, 503)]
    [InlineData("folderSequence", 9007199254740992, 503)]
    public async Task GivenCorruptOrSaturatedParentCounters_WhenCreating_ThenFailWithoutPartialWrites(string kind, long value, int status)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var folder = await Folder(s); var p = await Profile(s, owner, scoped, folder); await using (var db = fixture.CreateContext()) { if (kind == "profileRevision") { await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Revision, value)); } if (kind == "profileSequence") { await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.ServerSequence, value)); } if (kind == "folderRevision") { await db.Folders.Where(x => x.Id == folder.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Revision, value)); } if (kind == "folderSequence") { await db.Folders.Where(x => x.Id == folder.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.ServerSequence, value)); } } var before = await Snapshot(s); var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([p.PublicId], folder.PublicId)), default); Assert.Equal(status == 409 ? "revision_conflict" : "persistence_unavailable", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenCyclicOwnedFolderAncestry_WhenCreating_Then503EvenIfDirectFolderIsSelected(bool selected)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var root = await Folder(s); var child = await Folder(s, root.Id); var p = await Profile(s, owner, scoped, root); await using (var db = fixture.CreateContext()) { await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.ParentFolderId, child.Id)); } var verifier = selected ? await Selected(s, p.Id) : s.Verifier; var before = await Snapshot(s); var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, verifier, Input([p.PublicId], root.PublicId)), default); Assert.Equal("persistence_unavailable", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalTheory]
    [InlineData("active")]
    [InlineData("trash")]
    [InlineData("foreign")]
    [InlineData("terminal")]
    public async Task GivenReservedFolderIdentifier_WhenCreating_Then409PreservesWinnerAndRelationships(string kind)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var other = kind == "foreign" ? await ProfileSetup.Create(fixture, owner) : s; var p = await Profile(s, owner, scoped); var input = Input([p.PublicId]); await using (var db = fixture.CreateContext()) { if (kind == "terminal") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = input.FolderId, ResourceKind = "folder", DeletedAt = DateTimeOffset.UtcNow }); } else { db.Folders.Add(new VaultFolder { PublicId = input.FolderId, AccountId = other.InternalId, Envelope = JsonSerializer.SerializeToUtf8Bytes(ProfileSetup.Envelope(), ProtectionFixture.Json), EditedAt = DateTimeOffset.UnixEpoch, DeletedAt = kind == "trash" ? DateTimeOffset.UtcNow : null }); } await db.SaveChangesAsync(); } var before = await Snapshot(s); var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default); Assert.Equal("revision_conflict", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalFact]
    public async Task GivenFolderIdEqualToActiveOtherKinds_WhenCreating_ThenKeepTypedResourcesIndependent()
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var folder = await Folder(s); var p = await Profile(s, owner, scoped); var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([p.PublicId], folder.PublicId) with { FolderId = p.PublicId }), default); Assert.Null(result.Error); await using var db = fixture.CreateContext(); Assert.True(await db.Profiles.AnyAsync(x => x.PublicId == p.PublicId)); Assert.True(await db.Folders.AnyAsync(x => x.PublicId == p.PublicId)); }
    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenConcurrentDuplicateIds_WhenCreating_ThenOneWinnerAndNoLosingLinks(bool differentOwners)
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var other = differentOwners ? await ProfileSetup.Create(fixture, owner) : s; var input = Input(); var results = await Task.WhenAll(Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default), Store().CreateAsync(new FolderCreateRequest(other.Actor, other.Verifier, input), default)); Assert.Single(results, x => x.Error is null); Assert.Equal("revision_conflict", Assert.Single(results, x => x.Error is not null).Error); await using var db = fixture.CreateContext(); Assert.Single(await db.Folders.Where(x => x.PublicId == input.FolderId).ToArrayAsync()); }
    [FunctionalFact]
    public async Task GivenConcurrentAssociationReplacement_WhenCreating_ThenNewLinkCannotBeSilentlyLost()
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var p = await Profile(s, owner, scoped); var input = Input([p.PublicId]); var create = Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default); var replace = new ProfileAssociationStore(fixture).SetAsync(new ProfileAssociationRequest(s.Actor, s.Verifier, p.PublicId, new ProfileAssociationInput(1, [], [], [])), default); await Task.WhenAll(create, replace); Assert.Null(create.Result.Error); Assert.True(replace.Result.Error is null or "revision_conflict"); var view = await new ProfileReadStore(fixture).ReadAsync(new ProfileReadRequest(s.Actor, s.Verifier, p.PublicId), default); Assert.Contains(input.FolderId, view.Data!.FolderIds); Assert.Equal(replace.Result.Error is null ? 3 : 2, view.Data.Profile.Revision); }
    [FunctionalFact]
    public async Task GivenConcurrentProfileTrash_WhenCreating_ThenEitherWholeCreationOrWholeTrashWins()
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var p = await Profile(s, owner, scoped); var input = Input([p.PublicId]); var create = Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default); var trash = new ProfileTrashStore(fixture).TrashAsync(new ProfileTrashRequest(s.Actor, s.Verifier, p.PublicId, 1), default); await Task.WhenAll(create, trash); await using var db = fixture.CreateContext(); if (create.Result.Error is null) { Assert.Equal("revision_conflict", trash.Result.Error); Assert.True(await db.ProfileFolders.AnyAsync(x => x.ProfileId == p.Id)); Assert.Null((await db.Profiles.SingleAsync(x => x.Id == p.Id)).DeletedAt); } else { Assert.Equal("not_found", create.Result.Error); Assert.Null(trash.Result.Error); Assert.False(await db.Folders.AnyAsync(x => x.PublicId == input.FolderId)); } }
    [FunctionalTheory]
    [InlineData("minimum")]
    [InlineData("precision")]
    [InlineData("pre2000")]
    [InlineData("maximum")]
    public async Task GivenSupportedUtcTimestamp_WhenCreating_ThenNormalizeBeforePostgresBinding(string kind)
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var input = Input() with { EditedAt = kind == "maximum" ? DateTimeOffset.MaxValue : kind == "minimum" ? new DateTimeOffset(10, TimeSpan.Zero) : kind == "pre2000" ? new DateTimeOffset(1999, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(19) : DateTimeOffset.UnixEpoch.AddTicks(19) }; var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default); Assert.Null(result.Error); Assert.Equal(Normalize(input.EditedAt), result.Data!.EditedAt); await using var db = fixture.CreateContext(); Assert.Equal(Normalize(input.EditedAt), (await db.Folders.SingleAsync(x => x.PublicId == input.FolderId)).EditedAt); }
    [FunctionalTheory]
    [InlineData("account")]
    [InlineData("session")]
    [InlineData("profile")]
    [InlineData("folder")]
    public async Task GivenAccessExpiresDuringLockWait_WhenCreating_Then403AndNoWrites(string kind)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var folder = await Folder(s); var p = await Profile(s, owner, scoped, folder); var deadline = await Short(s); var before = await Snapshot(s); await using var held = fixture.CreateContext(); await using var tx = await held.Database.BeginTransactionAsync(); if (kind == "account") { await held.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cerberus.account WHERE id={s.InternalId} FOR UPDATE"); } if (kind == "session") { await held.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cerberus.vault_access_session WHERE account_id={s.InternalId} FOR UPDATE"); } if (kind == "profile") { await held.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cerberus.profile WHERE id={p.Id} FOR UPDATE"); } if (kind == "folder") { await held.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cerberus.folder WHERE id={folder.Id} FOR UPDATE"); } var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var pending = new FolderCreateStore(new ProfileSetup.Factory(fixture, new Signal(reached, kind))).CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([p.PublicId], folder.PublicId)), default); await reached.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.False(pending.IsCompleted); await Past(deadline); await tx.CommitAsync(); var result = await pending; Assert.Equal("vault_access_denied", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalFact]
    public async Task GivenExpiryImmediatelyBeforeInsert_WhenCreating_ThenFinalStatementRejectsWithoutWrites()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var deadline = await Short(s); var before = await Snapshot(s); var result = await new FolderCreateStore(new ProfileSetup.Factory(fixture, new Expire(deadline))).CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input()), default); Assert.Equal("vault_access_denied", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalTheory]
    [InlineData("account", 404)]
    [InlineData("profile", 404)]
    [InlineData("folder", 404)]
    [InlineData("newFolder", 409)]
    public async Task GivenTerminalReservationAtFinalInsert_WhenCreating_ThenFailClosedWithoutFolderOrParentChanges(string kind, int status)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var folder = await Folder(s); var p = await Profile(s, owner, scoped, folder); var input = Input([p.PublicId], folder.PublicId); var before = await Snapshot(s); var id = kind == "account" ? s.AccountId : kind == "profile" ? p.PublicId : kind == "folder" ? folder.PublicId : input.FolderId; var result = await new FolderCreateStore(new ProfileSetup.Factory(fixture, new Terminal(fixture, id, kind == "newFolder" ? "folder" : kind))).CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default); Assert.Equal(status == 409 ? "revision_conflict" : "not_found", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalTheory]
    [InlineData("afterInsert")]
    [InlineData("afterParent")]
    [InlineData("link")]
    public async Task GivenPostInsertFailure_WhenCreating_ThenRollbackFolderLinksAndParentsAndRetrySameId(string kind)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var folder = await Folder(s); var p = await Profile(s, owner, scoped, folder); var input = Input([p.PublicId], folder.PublicId); var before = await Snapshot(s); await using var db = fixture.CreateContext(); if (kind == "link") { await db.Database.ExecuteSqlRawAsync("CREATE FUNCTION cerberus.reject_folder_create_fixture() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'synthetic link failure' USING ERRCODE='08006'; END $$; CREATE TRIGGER reject_folder_create_fixture BEFORE INSERT ON cerberus.profile_folder FOR EACH ROW EXECUTE FUNCTION cerberus.reject_folder_create_fixture();"); } try { var store = kind == "link" ? Store() : new FolderCreateStore(new ProfileSetup.Factory(fixture, new Fail(kind))); var result = await store.CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default); Assert.Equal("persistence_unavailable", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); } finally { if (kind == "link") { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS reject_folder_create_fixture ON cerberus.profile_folder; DROP FUNCTION IF EXISTS cerberus.reject_folder_create_fixture();"); } } Assert.Null((await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default)).Error); }
    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenInvalidGlobalSequence_WhenCreating_ThenRollbackAndReturnStableFailure(bool exhausted)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); await using var db = fixture.CreateContext(); await db.Database.ExecuteSqlRawAsync("SELECT setval('cerberus.server_sequence',GREATEST(last_value,100),true) FROM cerberus.server_sequence"); var p = await Profile(s, owner, scoped); var before = await Snapshot(s); var previous = await db.Database.SqlQuery<long>($"SELECT last_value AS \"Value\" FROM cerberus.server_sequence").SingleAsync(); await db.Database.ExecuteSqlInterpolatedAsync($"SELECT setval('cerberus.server_sequence',{(exhausted ? ProtocolBinary.MaxInteger : 1)},true)"); try { var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([p.PublicId])), default); Assert.Equal(exhausted ? "revision_conflict" : "persistence_unavailable", result.Error); Assert.Null(result.Data); Assert.Equal(before, await Snapshot(s)); } finally { await db.Database.ExecuteSqlInterpolatedAsync($"SELECT setval('cerberus.server_sequence',{previous},true)"); } }
    [FunctionalTheory]
    [InlineData("actor")]
    [InlineData("id")]
    [InlineData("null")]
    [InlineData("time")]
    [InlineData("profiles")]
    public async Task GivenInvalidTrustedInput_WhenCreating_ThenRejectBeforeDeadDependency(string kind)
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var input = Input(); input = kind switch { "id" => input with { FolderId = Guid.Empty }, "null" => null!, "time" => input with { EditedAt = new DateTimeOffset(9, TimeSpan.Zero) }, "profiles" => input with { ProfileIds = null! }, _ => input }; var result = await Dead().CreateAsync(new FolderCreateRequest(kind == "actor" ? Guid.Empty : s.Actor, s.Verifier, input), default); Assert.Equal(kind == "actor" ? "authentication_required" : "validation_failed", result.Error); Assert.Null(result.Data); }
    [FunctionalFact]
    public async Task GivenUnavailablePersistenceOrCancelledCaller_WhenCreating_ThenFailClosedOrPropagateCancellation()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var before = await Snapshot(s); var r = await Dead().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input()), default); Assert.Equal("persistence_unavailable", r.Error); Assert.Null(r.Data); using var source = new CancellationTokenSource(); source.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input()), source.Token)); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalTheory]
    [InlineData("direct")]
    [InlineData("descendant")]
    [InlineData("brokenCiphertext")]
    [InlineData("unusedCounters")]
    public async Task GivenOwnedCollectionInSelectedProfile_WhenCreatingBelowItsMemberFolder_ThenUseCurrentOwnedScope(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var parent = kind == "descendant" ? await Folder(s, root.Id) : root;
        var p = await Profile(s, owner, scoped);
        var selected = await Selected(s, p.Id);
        await using (var db = fixture.CreateContext())
        {
            var collection = new VaultCollection
            {
                PublicId = Guid.NewGuid(),
                AccountId = s.InternalId,
                Envelope = JsonSerializer.SerializeToUtf8Bytes(ProfileSetup.Envelope(), ProtectionFixture.Json),
                KeyEpoch = 1,
                EditedAt = DateTimeOffset.UnixEpoch
            };
            db.Collections.Add(collection);
            await db.SaveChangesAsync();
            db.CollectionFolders.Add(new CollectionFolder { AccountId = s.InternalId, CollectionId = collection.Id, FolderId = root.Id });
            db.ProfileCollections.Add(new ProfileCollection { ProfileId = p.Id, CollectionId = collection.Id });
            if (kind == "brokenCiphertext")
            {
                collection.Envelope = [255];
            }

            if (kind == "unusedCounters")
            { collection.Revision = 0; collection.ServerSequence = 0; }
            await db.SaveChangesAsync();
        }
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, selected, Input([p.PublicId], parent.PublicId)), default);
        Assert.Null(result.Error);
        await using var check = fixture.CreateContext();
        var row = await check.Folders.SingleAsync(x => x.PublicId == result.Data!.FolderId);
        Assert.Equal(parent.Id, row.ParentFolderId);
        Assert.Equal(p.Id, Assert.Single(await check.ProfileFolders.Where(x => x.FolderId == row.Id).ToArrayAsync()).ProfileId);
    }

    [FunctionalTheory]
    [InlineData("collectionTrash")]
    [InlineData("collectionTerminal")]
    [InlineData("missingProfileLink")]
    [InlineData("missingMember")]
    public async Task GivenInactiveOrUnlinkedOwnCollection_WhenCreatingWithSelectedAccess_Then404WithoutMutation(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var p = await Profile(s, owner, scoped);
        var selected = await Selected(s, p.Id);
        await using (var db = fixture.CreateContext())
        {
            var c = new VaultCollection { PublicId = Guid.NewGuid(), AccountId = s.InternalId, Envelope = JsonSerializer.SerializeToUtf8Bytes(ProfileSetup.Envelope(), ProtectionFixture.Json), KeyEpoch = 1, EditedAt = DateTimeOffset.UnixEpoch, DeletedAt = kind == "collectionTrash" ? DateTimeOffset.UtcNow : null };
            db.Collections.Add(c);
            await db.SaveChangesAsync();
            if (kind != "missingMember")
            {
                db.CollectionFolders.Add(new CollectionFolder { AccountId = s.InternalId, CollectionId = c.Id, FolderId = root.Id });
            }

            if (kind != "missingProfileLink")
            {
                db.ProfileCollections.Add(new ProfileCollection { ProfileId = p.Id, CollectionId = c.Id });
            }

            if (kind == "collectionTerminal")
            {
                db.TerminalErasures.Add(new TerminalErasure { ResourceId = c.PublicId, ResourceKind = "collection", DeletedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
        }
        var before = await Snapshot(s);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, selected, Input([p.PublicId], root.PublicId)), default);
        Assert.Equal("not_found", result.Error);
        Assert.Null(result.Data);
        Assert.Equal(before, await Snapshot(s));
    }

    [FunctionalTheory]
    [InlineData("account")]
    [InlineData("profile")]
    [InlineData("record")]
    [InlineData("collection")]
    [InlineData("grant")]
    public async Task GivenSameUuidTerminalMarkerOfAnotherKind_WhenCreatingFolder_ThenKeepTypedIdentityIndependent(string kind)
    {
        using var owner = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var input = Input();
        await using (var db = fixture.CreateContext())
        { db.TerminalErasures.Add(new TerminalErasure { ResourceId = input.FolderId, ResourceKind = kind, DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); }
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, input), default);
        Assert.Null(result.Error);
        await using var check = fixture.CreateContext();
        Assert.True(await check.Folders.AnyAsync(x => x.PublicId == input.FolderId));
        Assert.True(await check.TerminalErasures.AnyAsync(x => x.ResourceId == input.FolderId && x.ResourceKind == kind));
    }

    [FunctionalFact]
    public async Task GivenUnselectedCyclicFolder_WhenCreating_ThenHideUnpermittedPathBeforeCorruption()
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var child = await Folder(s, root.Id);
        var p = await Profile(s, owner, scoped);
        var selected = await Selected(s, p.Id);
        await using (var db = fixture.CreateContext())
        {
            await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.ParentFolderId, child.Id));
        }

        var before = await Snapshot(s);
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, selected, Input([p.PublicId], root.PublicId)), default);
        Assert.Equal("not_found", result.Error);
        Assert.Null(result.Data);
        Assert.Equal(before, await Snapshot(s));
    }

    [FunctionalTheory]
    [InlineData("parentCiphertext")]
    [InlineData("profileCiphertext")]
    [InlineData("ancestorCounters")]
    public async Task GivenUnusedStoredContentMetadata_WhenCreatingChild_ThenValidateOnlyAffectedStructuralCounters(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var parent = await Folder(s, root.Id);
        var p = await Profile(s, owner, scoped, root);
        await using (var db = fixture.CreateContext())
        {
            if (kind == "parentCiphertext")
            {
                await db.Folders.Where(x => x.Id == parent.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Envelope, [255]));
            }

            if (kind == "profileCiphertext")
            {
                await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Envelope, [255]));
            }

            if (kind == "ancestorCounters")
            {
                await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Revision, 0).SetProperty(v => v.ServerSequence, 0));
            }
        }
        await using var beforeContext = fixture.CreateContext();
        var beforeRoot = await beforeContext.Folders.AsNoTracking().Where(x => x.Id == root.Id).Select(x => new { x.Revision, x.ServerSequence, x.Envelope }).SingleAsync();
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([p.PublicId], parent.PublicId)), default);
        Assert.Null(result.Error);
        await using var check = fixture.CreateContext();
        var afterRoot = await check.Folders.AsNoTracking().Where(x => x.Id == root.Id).Select(x => new { x.Revision, x.ServerSequence, x.Envelope }).SingleAsync();
        Assert.Equal(JsonSerializer.Serialize(beforeRoot), JsonSerializer.Serialize(afterRoot));
    }

    [FunctionalTheory]
    [InlineData("parent")]
    [InlineData("ancestor")]
    [InlineData("profile")]
    public async Task GivenUnusedStoredInfiniteClientTime_WhenCreatingChild_ThenPreserveItWithoutParsing(string kind)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var parent = await Folder(s, root.Id);
        var p = await Profile(s, owner, scoped, root);
        await using (var db = fixture.CreateContext())
        {
            if (kind == "profile")
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cerberus.profile SET edited_at='-infinity' WHERE id={p.Id}");
            }
            else
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cerberus.folder SET edited_at='-infinity' WHERE id={(kind == "parent" ? parent.Id : root.Id)}");
            }
        }
        var result = await Store().CreateAsync(new FolderCreateRequest(s.Actor, s.Verifier, Input([p.PublicId], parent.PublicId)), default);
        Assert.Null(result.Error);
        await using var check = fixture.CreateContext();
        var preserved = kind == "profile" ? await check.Database.SqlQuery<string>($"SELECT edited_at::text AS \"Value\" FROM cerberus.profile WHERE id={p.Id}").SingleAsync() : await check.Database.SqlQuery<string>($"SELECT edited_at::text AS \"Value\" FROM cerberus.folder WHERE id={(kind == "parent" ? parent.Id : root.Id)}").SingleAsync();
        Assert.Equal("-infinity", preserved);
    }

    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenConcurrentRealProtectionRotation_WhenCreatingFolder_ThenCompleteInventoryOrCurrentSessionWins(bool rotationFirst)
    {
        using var owner = new ProtectionFixture();
        var state = await ProfileSetup.Create(fixture, owner);
        var input = Input();
        var change = new ProtectionChange(state.AccountId, 1, 1, "rotate-content", owner.Rewrap(), [new ContentReplacement("account", state.AccountId, 1, ProfileSetup.Envelope(2))]);
        var raw = JsonSerializer.SerializeToUtf8Bytes(change, ProtectionFixture.Json);
        var challenge = (await new Protection.VaultProtectionStore(fixture).ChallengeAsync(state.Actor, "change-protection", ProtocolBinary.Encode(SHA256.HashData(raw)), default)).Data!;
        var request = new ProtectionChangeRequest(state.Actor, state.Verifier, challenge.ChallengeId, owner.Sign(challenge), raw, change);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new ProfileSetup.Factory(fixture, new PauseAfterAccount(reached, release));
        Task<VaultResult<FolderCreateDetails>> create;
        Task<VaultResult<ProtectionChangeDetails>> rotation;
        if (rotationFirst)
        {
            rotation = new Protection.VaultProtectionChangeStore(paused).ChangeAsync(request, default);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            create = Store().CreateAsync(new FolderCreateRequest(state.Actor, state.Verifier, input), default);
        }
        else
        {
            create = new FolderCreateStore(paused).CreateAsync(new FolderCreateRequest(state.Actor, state.Verifier, input), default);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            rotation = new Protection.VaultProtectionChangeStore(fixture).ChangeAsync(request, default);
        }
        release.TrySetResult();
        await Task.WhenAll(create, rotation);
        await using var db = fixture.CreateContext();
        if (rotationFirst)
        { Assert.Null(rotation.Result.Error); Assert.Equal("vault_access_denied", create.Result.Error); Assert.False(await db.Folders.AnyAsync(x => x.PublicId == input.FolderId)); }
        else
        { Assert.Null(create.Result.Error); Assert.Equal("validation_failed", rotation.Result.Error); Assert.True(await db.Folders.AnyAsync(x => x.PublicId == input.FolderId)); }
        Assert.Equal(rotationFirst, (await db.VaultUnlockChallenges.SingleAsync(x => x.PublicId == challenge.ChallengeId)).Consumed);
    }

    private sealed class PauseAfterAccount(TaskCompletionSource reached, TaskCompletionSource release) : DbCommandInterceptor
    {
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData data, int result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("cerberus.account") && command.CommandText.Contains("FOR UPDATE"))
            { reached.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); }
            return result;
        }
    }

    private FolderCreateStore Store() => new(fixture);
    private static FolderCreateStore Dead() => new(new ProfileSetup.Factory(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=unavailable;Username=none;Timeout=1;Pooling=false").Options));
    private static FolderCreateInput Input(Guid[]? profiles = null, Guid? folder = null) => new(Guid.NewGuid(), ProfileSetup.Envelope(), DateTimeOffset.UnixEpoch.AddTicks(19), profiles ?? [], folder);
    private static DateTimeOffset Normalize(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));
    private async Task<Profile> Profile(ProfileSetup.State s, ProtectionFixture owner, ProtectionFixture scoped, VaultFolder? folder = null) { var input = ProfileSetup.Input(s, owner, scoped); if (folder is not null) { input = input with { FolderIds = [folder.PublicId] }; } Assert.Null((await new ProfileCreateStore(fixture).CreateAsync(new ProfileCreateRequest(s.Actor, s.Verifier, input), default)).Error); await using var db = fixture.CreateContext(); return await db.Profiles.AsNoTracking().SingleAsync(x => x.PublicId == input.ProfileId); }
    private async Task<VaultFolder> Folder(ProfileSetup.State s, long? parent = null) { var folder = new VaultFolder { PublicId = Guid.NewGuid(), AccountId = s.InternalId, ParentFolderId = parent, Envelope = JsonSerializer.SerializeToUtf8Bytes(ProfileSetup.Envelope(), ProtectionFixture.Json), EditedAt = DateTimeOffset.UnixEpoch }; await using var db = fixture.CreateContext(); db.Folders.Add(folder); await db.SaveChangesAsync(); return folder; }
    private async Task<string> Selected(ProfileSetup.State s, long id) { var verifier = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)); await using var db = fixture.CreateContext(); db.VaultAccessSessions.Add(new VaultAccessSession { AccountId = s.InternalId, ProfileId = id, HandleVerifier = verifier, IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), PolicyRevision = 1, RevocationGeneration = 1 }); await db.SaveChangesAsync(); return verifier; }
    private async Task<DateTimeOffset> Short(ProfileSetup.State s) { var deadline = RealTime.Soon(RealTime.s_setupLead); await using var db = fixture.CreateContext(); await db.VaultAccessSessions.Where(x => x.AccountId == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(v => v.ExpiresAt, deadline)); return deadline; }
    private static Task Past(DateTimeOffset deadline) => RealTime.Past(deadline);
    private async Task<string> Protected(ProfileSetup.State s) { await using var db = fixture.CreateContext(); return JsonSerializer.Serialize(new { Account = await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == s.InternalId), Protection = await db.VaultProtections.AsNoTracking().SingleAsync(x => x.AccountId == s.InternalId), Sessions = await db.VaultAccessSessions.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync() }); }
    private async Task<string> Snapshot(ProfileSetup.State s) { await using var db = fixture.CreateContext(); return JsonSerializer.Serialize(new { Protected = await Protected(s), Records = await db.Records.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), Profiles = await db.Profiles.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), Folders = await db.Folders.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), ProfileRecords = await db.ProfileRecords.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.ProfileId).ThenBy(x => x.RecordId).ToArrayAsync(), ProfileFolders = await db.ProfileFolders.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.ProfileId).ThenBy(x => x.FolderId).ToArrayAsync(), Collections = await db.Collections.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), CollectionFolders = await db.CollectionFolders.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.CollectionId).ThenBy(x => x.FolderId).ToArrayAsync() }); }
    private sealed class Signal(TaskCompletionSource reached, string kind) : DbCommandInterceptor { public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { if (c.CommandText.Contains("FOR UPDATE") && c.CommandText.Contains(kind == "account" ? "cerberus.account" : kind == "session" ? "cerberus.vault_access_session" : kind == "profile" ? "cerberus.profile" : "cerberus.folder")) { reached.TrySetResult(); } return ValueTask.FromResult(r); } }
    private sealed class Expire(DateTimeOffset deadline) : DbCommandInterceptor { public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { if (c.CommandText.Contains("INSERT INTO cerberus.folder")) { await Past(deadline); } return r; } }
    private sealed class Terminal(PostgresFixture fixture, Guid id, string kind) : DbCommandInterceptor { public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { if (c.CommandText.Contains("INSERT INTO cerberus.folder")) { await using var db = fixture.CreateContext(); db.TerminalErasures.Add(new TerminalErasure { ResourceId = id, ResourceKind = kind, DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(ct); } return r; } }
    private sealed class Fail(string kind) : DbCommandInterceptor
    {
        private bool _inserted;
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand c, CommandExecutedEventData e, int result, CancellationToken ct = default) { if (c.CommandText.Contains("INSERT INTO cerberus.folder")) { _inserted = true; } if (kind == "afterParent" && c.CommandText.Contains("UPDATE cerberus.profile") && result > 0) { throw new TimeoutException("synthetic post-parent failure"); } return ValueTask.FromResult(result); }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { if (kind == "afterInsert" && _inserted) { throw new TimeoutException("synthetic post-insert failure"); } return ValueTask.FromResult(r); }
    }
}
