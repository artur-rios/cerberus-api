using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using ArturRios.Cerberus.Data.Profiles;
using ArturRios.Cerberus.Data.Records;
using ArturRios.Cerberus.Domain.Access;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Operations;
using ArturRios.Cerberus.Domain.Profiles;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Records;
using ArturRios.Cerberus.Domain.Resources;
using ArturRios.Cerberus.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace ArturRios.Cerberus.Data.Tests;

public class RecordListStoreTests(PostgresFixture fixture, ITestOutputHelper output) : IClassFixture<PostgresFixture>
{
    [FunctionalFact]
    public async Task GivenForeignTrashAndTerminalRows_WhenPaging_ThenFilterBeforeTakeAndKeepInitialBoundary()
    {
        using var owner = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var foreign = await ProfileSetup.Create(fixture, owner);
        var trash = await Record(s);
        await Record(foreign);
        var terminal = await Record(s);
        var first = await Record(s);
        var second = await Record(s);
        await using (var db = fixture.CreateContext())
        { await db.Records.Where(x => x.Id == trash.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.DeletedAt, DateTimeOffset.UtcNow)); db.TerminalErasures.Add(new TerminalErasure { ResourceId = terminal.PublicId, ResourceKind = "record", DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); }
        var before = await Snapshot(s);
        var page = await List(s, 1);
        Assert.Null(page.Error);
        Assert.Equal(first.PublicId, Assert.Single(page.Data!.Items).RecordId);
        Assert.True(page.Data.HasMore);
        Assert.Equal(second.ServerSequence, page.Data.Boundary);
        Assert.Equal(before, await Snapshot(s));
        var later = await Record(s);
        var next = await List(s, 1, first.ServerSequence, page.Data.Boundary);
        Assert.Null(next.Error);
        Assert.Equal(second.PublicId, Assert.Single(next.Data!.Items).RecordId);
        Assert.False(next.Data.HasMore);
        Assert.DoesNotContain(next.Data.Items, x => x.RecordId == later.PublicId);
        Assert.Equal(first.Envelope, page.Data.Items[0].Envelope);
    }
    [FunctionalFact]
    public async Task GivenSelectedDirectAndFolderDescendantLinks_WhenListing_ThenIncludeOnlyCurrentOwnedSelectionWithoutDuplicates()
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        using var otherKey = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var root = await Folder(s);
        var child = await Folder(s, root.Id);
        var direct = await Record(s);
        var descendant = await Record(s, child.Id);
        var outside = await Record(s);
        var p = await Profile(s, owner, scoped, [direct.PublicId, descendant.PublicId], [root.PublicId]);
        await Profile(s, owner, otherKey, [outside.PublicId]);
        var selected = s with { Verifier = await Selected(s, p.Id) };
        var before = await Snapshot(s);
        var r = await List(selected);
        Assert.Null(r.Error);
        Assert.Equal(new[] { direct.PublicId, descendant.PublicId }.Order(), r.Data!.Items.Select(x => x.RecordId).Order());
        Assert.Equal(2, r.Data.Items.Count);
        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData(CollectionGrantAccess.ReadOnly, "direct", false)]
    [InlineData(CollectionGrantAccess.ReadOnly, "folder", false)]
    [InlineData(CollectionGrantAccess.ReadOnly, "both", false)]
    [InlineData(CollectionGrantAccess.ReadOnly, "both", true)]
    [InlineData(CollectionGrantAccess.ReadWrite, "direct", false)]
    [InlineData(CollectionGrantAccess.ReadWrite, "folder", false)]
    [InlineData(CollectionGrantAccess.ReadWrite, "both", false)]
    [InlineData(CollectionGrantAccess.ReadWrite, "both", true)]
    public async Task GivenNativeRecipientGrant_WhenListing_ThenExposeOnlyIncludedContentWithinCurrentSelectedCollection(CollectionGrantAccess access, string membership, bool selected)
    {
        using var owner = new ProtectionFixture();
        using var recipient = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var foreign = await ProfileSetup.Create(fixture, owner);
        var s = await ProfileSetup.Create(fixture, recipient);
        var items = await AssociationSetup.Items(fixture, foreign);
        var child = await Folder(foreign, items.Folder.Id);
        var included = await Record(foreign, child.Id);
        var own = await Record(s);
        await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection, access);
        await Members(foreign, items.Collection, membership is "direct" or "both" ? [included.Id] : [], membership is "folder" or "both" ? [items.Folder.Id] : []);
        var p = await Profile(s, recipient, scoped, collections: [items.Collection.PublicId]);
        var request = selected ? s with { Verifier = await Selected(s, p.Id) } : s;
        var before = await Snapshot(s);
        var foreignBefore = await Snapshot(foreign);
        var r = await List(request);
        Assert.Null(r.Error);
        Assert.Equal((selected ? new[] { included.PublicId } : [included.PublicId, own.PublicId]).Order(), r.Data!.Items.Select(x => x.RecordId).Order());
        Assert.Equal(included.Envelope, r.Data.Items.Single(x => x.RecordId == included.PublicId).Envelope);
        Assert.DoesNotContain(r.Data.Items, x => x.RecordId == items.Record.PublicId);
        Assert.Equal(before, await Snapshot(s));
        Assert.Equal(foreignBefore, await Snapshot(foreign));
    }
    [FunctionalFact]
    public async Task GivenSelectedOwnedCollection_WhenListing_ThenIncludedDescendantsAreVisibleWithoutDirectProfileLinks()
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var items = await AssociationSetup.Items(fixture, s); var child = await Folder(s, items.Folder.Id); var included = await Record(s, child.Id); await Members(s, items.Collection, [], [items.Folder.Id]); var p = await Profile(s, owner, scoped, collections: [items.Collection.PublicId]); var r = await List(s with { Verifier = await Selected(s, p.Id) }); Assert.Null(r.Error); Assert.Equal(included.PublicId, Assert.Single(r.Data!.Items).RecordId); }
    [FunctionalTheory]
    [InlineData("revoked")]
    [InlineData("wrongRecipient")]
    [InlineData("unknownAccess")]
    [InlineData("zeroRevision")]
    [InlineData("unsafeRevision")]
    [InlineData("grantTerminal")]
    [InlineData("collectionTrash")]
    [InlineData("collectionTerminal")]
    [InlineData("ownerClosing")]
    [InlineData("ownerTerminal")]
    [InlineData("recordTrash")]
    [InlineData("recordTerminal")]
    [InlineData("ancestorTrash")]
    [InlineData("ancestorTerminal")]
    public async Task GivenHiddenSharedAuthorityOrContent_WhenListing_ThenOmitBeforePaginationWithoutNativeInspection(string kind)
    {
        using var owner = new ProtectionFixture();
        using var recipient = new ProtectionFixture();
        var foreign = await ProfileSetup.Create(fixture, owner);
        var s = await ProfileSetup.Create(fixture, recipient);
        var items = await AssociationSetup.Items(fixture, foreign);
        var included = await Record(foreign, items.Folder.Id);
        var grant = await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection);
        await Members(foreign, items.Collection, [included.Id], []);
        await using (var db = fixture.CreateContext())
        { var g = await db.CollectionGrants.SingleAsync(x => x.Id == grant.Id); g.RecipientKeyEnvelope = "bad"u8.ToArray(); if (kind == "revoked") { g.State = CollectionGrantState.Revoked; } if (kind == "wrongRecipient") { g.RecipientAccountId = foreign.InternalId; } if (kind == "unknownAccess") { g.Access = (CollectionGrantAccess)99; } if (kind == "zeroRevision") { g.Revision = 0; } if (kind == "unsafeRevision") { g.Revision = ProtocolBinary.MaxInteger + 1; } if (kind == "collectionTrash") { await db.Collections.Where(x => x.Id == items.Collection.Id).ExecuteUpdateAsync(x => x.SetProperty(c => c.DeletedAt, DateTimeOffset.UtcNow)); } if (kind == "ownerClosing") { await db.Accounts.Where(x => x.Id == foreign.InternalId).ExecuteUpdateAsync(x => x.SetProperty(a => a.State, AccountState.ClosurePending)); } if (kind == "recordTrash") { await db.Records.Where(x => x.Id == included.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.DeletedAt, DateTimeOffset.UtcNow)); } if (kind == "ancestorTrash") { await db.Folders.Where(x => x.Id == items.Folder.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)); } if (kind.EndsWith("Terminal", StringComparison.Ordinal)) { db.TerminalErasures.Add(new TerminalErasure { ResourceId = kind == "grantTerminal" ? grant.PublicId : kind == "collectionTerminal" ? items.Collection.PublicId : kind == "ownerTerminal" ? foreign.AccountId : kind == "recordTerminal" ? included.PublicId : items.Folder.PublicId, ResourceKind = kind == "grantTerminal" ? "grant" : kind == "collectionTerminal" ? "collection" : kind == "ownerTerminal" ? "account" : kind == "recordTerminal" ? "record" : kind == "profileTerminal" ? "profile" : "folder", DeletedAt = DateTimeOffset.UtcNow }); } await db.SaveChangesAsync(); }
        var r = await List(s, 1);
        Assert.Null(r.Error);
        Assert.Empty(r.Data!.Items);
        Assert.False(r.Data.HasMore);
        Assert.Equal(0, r.Data.Boundary);
    }
    [FunctionalTheory]
    [InlineData("blob")]
    [InlineData("signature")]
    [InlineData("owner")]
    [InlineData("collection")]
    [InlineData("grant")]
    [InlineData("recipient")]
    [InlineData("revision")]
    [InlineData("epoch")]
    [InlineData("collectionEnvelope")]
    [InlineData("ownerPins")]
    [InlineData("recipientPins")]
    [InlineData("missingOwnerPins")]
    [InlineData("missingRecipientPins")]
    [InlineData("collectionNumericString")]
    public async Task GivenCorruptRelevantNativeGrant_WhenListing_Then503WithoutPartialContent(string kind)
    {
        using var owner = new ProtectionFixture();
        using var recipient = new ProtectionFixture();
        var foreign = await ProfileSetup.Create(fixture, owner);
        var s = await ProfileSetup.Create(fixture, recipient);
        var items = await AssociationSetup.Items(fixture, foreign);
        var grant = await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection);
        await Members(foreign, items.Collection, [items.Record.Id], []);
        await Record(s);
        await using (var db = fixture.CreateContext())
        { var g = await db.CollectionGrants.SingleAsync(x => x.Id == grant.Id); if (kind == "blob") { g.RecipientKeyEnvelope = "bad"u8.ToArray(); } if (kind is "owner" or "collection" or "grant" or "recipient") { g.RecipientKeyEnvelope = Bytes(owner.WrapGrant(kind == "owner" ? Guid.NewGuid() : foreign.AccountId, kind == "collection" ? Guid.NewGuid() : items.Collection.PublicId, kind == "grant" ? Guid.NewGuid() : grant.PublicId, kind == "recipient" ? Guid.NewGuid() : s.Actor, recipient.Material.RecipientKey)); } if (kind == "signature") { var wrapper = JsonSerializer.Deserialize<RecipientEnvelope>(g.RecipientKeyEnvelope, ProtectionFixture.Json)!; ProtocolBinary.TryDecode(wrapper.Signature, null, out var bytes); bytes[0] ^= 1; g.RecipientKeyEnvelope = Bytes(wrapper with { Signature = ProtocolBinary.Encode(bytes) }); } if (kind == "revision") { g.Revision = 2; } if (kind == "epoch") { await db.Collections.Where(x => x.Id == items.Collection.Id).ExecuteUpdateAsync(x => x.SetProperty(c => c.KeyEpoch, 2)); } if (kind == "collectionNumericString") { await db.Collections.Where(x => x.Id == items.Collection.Id).ExecuteUpdateAsync(x => x.SetProperty(c => c.Envelope, System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(items.Collection.Envelope).Replace("\"keyEpoch\":1", "\"keyEpoch\":\"1\"")))); } if (kind == "collectionEnvelope") { await db.Collections.Where(x => x.Id == items.Collection.Id).ExecuteUpdateAsync(x => x.SetProperty(c => c.Envelope, "bad"u8.ToArray())); } if (kind is "ownerPins" or "recipientPins") { await db.VaultProtections.Where(x => x.AccountId == (kind == "ownerPins" ? foreign.InternalId : s.InternalId)).ExecuteUpdateAsync(x => x.SetProperty(p => p.Material, "bad"u8.ToArray())); } if (kind is "missingOwnerPins" or "missingRecipientPins") { await db.VaultProtections.Where(x => x.AccountId == (kind == "missingOwnerPins" ? foreign.InternalId : s.InternalId)).ExecuteDeleteAsync(); } await db.SaveChangesAsync(); }
        var before = await Snapshot(s);
        var foreignBefore = await Snapshot(foreign);
        var r = await List(s, 1);
        Assert.Equal("persistence_unavailable", r.Error);
        Assert.Null(r.Data);
        Assert.Equal(before, await Snapshot(s));
        Assert.Equal(foreignBefore, await Snapshot(foreign));
    }
    [FunctionalFact]
    public async Task GivenUnselectedGrantedCollectionWithCorruptWrapper_WhenListing_ThenDoNotDiscloseOrDenySelectedOwnContent()
    { using var owner = new ProtectionFixture(); using var recipient = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var foreign = await ProfileSetup.Create(fixture, owner); var s = await ProfileSetup.Create(fixture, recipient); var items = await AssociationSetup.Items(fixture, foreign); var g = await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection); await Members(foreign, items.Collection, [items.Record.Id], []); var visible = await Record(s); var p = await Profile(s, recipient, scoped, [visible.PublicId]); await using (var db = fixture.CreateContext()) { await db.CollectionGrants.Where(x => x.Id == g.Id).ExecuteUpdateAsync(x => x.SetProperty(g => g.RecipientKeyEnvelope, "bad"u8.ToArray())); } var r = await List(s with { Verifier = await Selected(s, p.Id) }); Assert.Null(r.Error); Assert.Equal(visible.PublicId, Assert.Single(r.Data!.Items).RecordId); }
    [FunctionalTheory]
    [InlineData("missing", "not_found")]
    [InlineData("closing", "not_found")]
    [InlineData("terminal", "not_found")]
    [InlineData("access", "vault_access_denied")]
    [InlineData("revoked", "vault_access_denied")]
    [InlineData("expired", "vault_access_denied")]
    [InlineData("future", "vault_access_denied")]
    [InlineData("policy", "vault_access_denied")]
    [InlineData("generation", "vault_access_denied")]
    [InlineData("zeroPolicy", "vault_access_denied")]
    [InlineData("zeroGeneration", "vault_access_denied")]
    [InlineData("nullExpiry", "vault_access_denied")]
    [InlineData("disabledExpiry", "vault_access_denied")]
    [InlineData("noExpiry", null)]
    public async Task GivenCurrentAccountOrSessionState_WhenListing_ThenRevalidateWithoutMutation(string kind, string? error)
    {
        using var owner = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var record = await Record(s);
        await using (var db = fixture.CreateContext())
        { var a = await db.Accounts.SingleAsync(x => x.Id == s.InternalId); var v = await db.VaultAccessSessions.SingleAsync(x => x.HandleVerifier == s.Verifier); if (kind == "closing") { a.State = AccountState.ClosurePending; } if (kind == "terminal") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = s.AccountId, ResourceKind = "account", DeletedAt = DateTimeOffset.UtcNow }); } if (kind == "revoked") { v.Revoked = true; } if (kind == "expired") { v.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1); } if (kind == "future") { v.IssuedAt = DateTimeOffset.UtcNow.AddMinutes(1); } if (kind == "policy") { v.PolicyRevision++; } if (kind == "generation") { v.RevocationGeneration++; } if (kind == "zeroPolicy") { v.PolicyRevision = 0; } if (kind == "zeroGeneration") { v.RevocationGeneration = 0; } if (kind is "noExpiry" or "disabledExpiry") { a.RenewalEnabled = false; } if (kind is "noExpiry" or "nullExpiry") { v.ExpiresAt = null; } await db.SaveChangesAsync(); }
        var before = await Snapshot(s);
        var r = await List(s with { Actor = kind == "missing" ? Guid.NewGuid() : s.Actor, Verifier = kind == "access" ? new string('a', 64) : s.Verifier });
        Assert.Equal(error, r.Error);
        if (error is null)
        {
            Assert.Equal(record.PublicId, Assert.Single(r.Data!.Items).RecordId);
        }
        else
        {
            Assert.Null(r.Data);
        }

        Assert.Equal(before, await Snapshot(s));
    }
    [FunctionalTheory]
    [InlineData("valid", null)]
    [InlineData("dangling", "vault_access_denied")]
    [InlineData("foreign", "vault_access_denied")]
    [InlineData("trash", "vault_access_denied")]
    [InlineData("terminal", "vault_access_denied")]
    public async Task GivenSelectedProfileLifecycle_WhenListing_ThenRequireCurrentOwnedActiveSelection(string kind, string? error)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var foreign = await ProfileSetup.Create(fixture, owner);
        var own = await Record(s);
        var p = await Profile(kind == "foreign" ? foreign : s, owner, scoped, kind == "foreign" ? [] : [own.PublicId]);
        var verifier = await Selected(s, kind == "dangling" ? long.MaxValue : p.Id);
        await using (var db = fixture.CreateContext())
        { if (kind == "trash") { await db.Profiles.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)); } if (kind == "terminal") { db.TerminalErasures.Add(new TerminalErasure { ResourceId = p.PublicId, ResourceKind = "profile", DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); } }
        var r = await List(s with { Verifier = verifier });
        Assert.Equal(error, r.Error);
        if (error is null)
        {
            Assert.Equal(own.PublicId, Assert.Single(r.Data!.Items).RecordId);
        }
        else
        {
            Assert.Null(r.Data);
        }
    }
    [FunctionalTheory]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("unsafe")]
    [InlineData("duplicate")]
    public async Task GivenCorruptPermittedOrdering_WhenListing_Then503BeforeKeysetCanHideOrSplitIt(string kind)
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var first = await Record(s); var second = await Record(s); await using (var db = fixture.CreateContext()) { await db.Records.Where(x => x.Id == second.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.ServerSequence, kind == "zero" ? 0 : kind == "negative" ? -1 : kind == "unsafe" ? ProtocolBinary.MaxInteger + 1 : first.ServerSequence)); } var r = await List(s, 1); Assert.Equal("persistence_unavailable", r.Error); Assert.Null(r.Data); }
    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenCorruptHiddenOrdering_WhenListing_ThenDoNotInspectOutOfScopeOrTrashedRows(bool selected)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var foreign = await ProfileSetup.Create(fixture, owner); var hidden = await Record(s); var unrelated = await Record(foreign); var visible = await Record(s); var p = await Profile(s, owner, scoped, [visible.PublicId]); await using (var db = fixture.CreateContext()) { await db.Records.Where(x => x.Id == hidden.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.ServerSequence, 0).SetProperty(r => r.DeletedAt, selected ? null : DateTimeOffset.UtcNow)); await db.Records.Where(x => x.Id == unrelated.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.ServerSequence, 0)); } var r = await List(selected ? s with { Verifier = await Selected(s, p.Id) } : s, 1); Assert.Null(r.Error); Assert.Equal(visible.PublicId, Assert.Single(r.Data!.Items).RecordId); }
    [FunctionalTheory]
    [InlineData("trash")]
    [InlineData("terminal")]
    public async Task GivenHiddenOwnedAncestor_WhenListingDirectlyLinkedRecord_ThenOmitInconsistentActiveDescendant(string kind)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var root = await Folder(s); var child = await Folder(s, root.Id); var hidden = await Record(s, child.Id); var visible = await Record(s); var p = await Profile(s, owner, scoped, [hidden.PublicId, visible.PublicId], [root.PublicId]); await using (var db = fixture.CreateContext()) { if (kind == "trash") { await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)); } else { db.TerminalErasures.Add(new TerminalErasure { ResourceId = root.PublicId, ResourceKind = "folder", DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); } } var r = await List(s with { Verifier = await Selected(s, p.Id) }); Assert.Null(r.Error); Assert.Equal(visible.PublicId, Assert.Single(r.Data!.Items).RecordId); }
    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenRelevantCyclicAncestry_WhenListing_Then503WithoutHanging(bool selected)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var root = await Folder(s); var child = await Folder(s, root.Id); await Record(s, child.Id); var p = await Profile(s, owner, scoped, folders: [root.PublicId]); await using (var db = fixture.CreateContext()) { await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.ParentFolderId, child.Id)); } using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(10)); var r = await Store().ListAsync(new RecordListRequest(s.Actor, selected ? await Selected(s, p.Id) : s.Verifier, 10, 0, null), ct.Token); Assert.Equal("persistence_unavailable", r.Error); Assert.Null(r.Data); }
    [FunctionalFact]
    public async Task GivenUnrelatedCyclicAncestry_WhenListingSelection_ThenOmitWithoutAvailabilityOracle()
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var root = await Folder(s); await Record(s, root.Id); var visible = await Record(s); var p = await Profile(s, owner, scoped, [visible.PublicId]); await using (var db = fixture.CreateContext()) { await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.ParentFolderId, root.Id)); } var r = await List(s with { Verifier = await Selected(s, p.Id) }); Assert.Null(r.Error); Assert.Equal(visible.PublicId, Assert.Single(r.Data!.Items).RecordId); }
    [FunctionalTheory]
    [InlineData("grant")]
    [InlineData("member")]
    [InlineData("profileCollection")]
    [InlineData("session")]
    public async Task GivenRevocationBetweenPages_WhenContinuing_ThenApplyCurrentPermissionWithoutFillingWithHiddenRows(string kind)
    {
        using var owner = new ProtectionFixture();
        using var recipient = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var foreign = await ProfileSetup.Create(fixture, owner);
        var s = await ProfileSetup.Create(fixture, recipient);
        var items = await AssociationSetup.Items(fixture, foreign);
        var second = await Record(foreign);
        var grant = await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection);
        await Members(foreign, items.Collection, [items.Record.Id, second.Id], []);
        var p = await Profile(s, recipient, scoped, collections: [items.Collection.PublicId]);
        var selected = s with { Verifier = await Selected(s, p.Id) };
        var page = (await List(selected, 1)).Data!;
        Assert.True(page.HasMore);
        await using (var db = fixture.CreateContext())
        {
            if (kind == "grant")
            {
                await db.CollectionGrants.Where(x => x.Id == grant.Id).ExecuteUpdateAsync(x => x.SetProperty(g => g.State, CollectionGrantState.Revoked));
            }

            if (kind == "member")
            {
                await db.CollectionRecords.Where(x => x.CollectionId == items.Collection.Id && x.RecordId == second.Id).ExecuteDeleteAsync();
            }

            if (kind == "profileCollection")
            {
                await db.ProfileCollections.Where(x => x.ProfileId == p.Id).ExecuteDeleteAsync();
            }

            if (kind == "session")
            {
                await db.VaultAccessSessions.Where(x => x.HandleVerifier == selected.Verifier).ExecuteUpdateAsync(x => x.SetProperty(v => v.Revoked, true));
            }
        }
        var r = await List(selected, 1, page.Items[0].ServerSequence, page.Boundary);
        if (kind == "session")
        { Assert.Equal("vault_access_denied", r.Error); Assert.Null(r.Data); }
        else
        { Assert.Null(r.Error); Assert.Empty(r.Data!.Items); Assert.False(r.Data.HasMore); Assert.Equal(page.Boundary, r.Data.Boundary); }
    }
    [FunctionalFact]
    public async Task GivenNativeSharedContent_WhenReading_ThenUseOneSqlSnapshotEvenIfGrantRevokesAfterStatement()
    { using var owner = new ProtectionFixture(); using var recipient = new ProtectionFixture(); var foreign = await ProfileSetup.Create(fixture, owner); var s = await ProfileSetup.Create(fixture, recipient); var items = await AssociationSetup.Items(fixture, foreign); var grant = await AssociationSetup.Grant(fixture, foreign, owner, s, recipient, items.Collection); await Members(foreign, items.Collection, [items.Record.Id], []); var interceptor = new RevokeAfterRead(fixture, grant.Id); var store = new RecordListStore(new ProfileSetup.Factory(fixture, interceptor)); var r = await store.ListAsync(new RecordListRequest(s.Actor, s.Verifier, 10, 0, null), default); Assert.Null(r.Error); Assert.Equal(items.Record.PublicId, Assert.Single(r.Data!.Items).RecordId); Assert.Equal(1, interceptor.Readers); var next = await List(s); Assert.Null(next.Error); Assert.Empty(next.Data!.Items); }
    [FunctionalFact]
    public async Task GivenExpiryImmediatelyBeforeSql_WhenListing_ThenDatabaseTimeDeniesWithoutMutation()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); await Record(s); var deadline = RealTime.Soon(); await using (var db = fixture.CreateContext()) { await db.VaultAccessSessions.Where(x => x.AccountId == s.InternalId).ExecuteUpdateAsync(x => x.SetProperty(v => v.ExpiresAt, deadline)); } var before = await Snapshot(s); var r = await new RecordListStore(new ProfileSetup.Factory(fixture, new ExpireBeforeRead(deadline))).ListAsync(new RecordListRequest(s.Actor, s.Verifier, 10, 0, null), default); Assert.Equal("vault_access_denied", r.Error); Assert.Null(r.Data); Assert.Equal(before, await Snapshot(s)); }
    [FunctionalFact]
    public async Task GivenEmptyInventoryOrMaximumPageSize_WhenListing_ThenReturnFiniteFinalPageWithoutOverflow()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var empty = await List(s); Assert.Null(empty.Error); Assert.Empty(empty.Data!.Items); Assert.Equal(0, empty.Data.Boundary); Assert.False(empty.Data.HasMore); var first = await Record(s); var r = await List(s, int.MaxValue); Assert.Null(r.Error); Assert.Equal(first.PublicId, Assert.Single(r.Data!.Items).RecordId); Assert.False(r.Data.HasMore); }
    [FunctionalTheory]
    [InlineData("actor", "authentication_required")]
    [InlineData("size", "validation_failed")]
    [InlineData("after", "validation_failed")]
    [InlineData("boundary", "validation_failed")]
    public async Task GivenInvalidTrustedRequest_WhenListing_ThenRejectBeforeUnavailableDependency(string kind, string error)
    { var r = new RecordListRequest(kind == "actor" ? Guid.Empty : Guid.NewGuid(), new string('a', 64), kind == "size" ? 0 : 10, kind == "after" ? -1 : 0, kind == "boundary" ? -1 : null); var dead = new RecordListStore(new ProfileSetup.Factory(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=unavailable;Username=none;Timeout=1;Pooling=false").Options)); Assert.Equal(error, (await dead.ListAsync(r, default)).Error); }
    [FunctionalFact]
    public async Task GivenUnavailableMembershipTable_WhenListing_Then503AndRestoreDependency()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var before = await Snapshot(s); await using var db = fixture.CreateContext(); await db.Database.ExecuteSqlRawAsync("ALTER TABLE cerberus.collection_record RENAME TO fixture_unavailable_collection_record"); try { var r = await List(s); Assert.Equal("persistence_unavailable", r.Error); Assert.Null(r.Data); } finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE cerberus.fixture_unavailable_collection_record RENAME TO collection_record"); } Assert.Equal(before, await Snapshot(s)); }
    [FunctionalFact]
    public async Task GivenCancelledCaller_WhenListing_ThenPropagateWithoutChangingState()
    { using var owner = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var before = await Snapshot(s); using var ct = new CancellationTokenSource(); ct.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().ListAsync(new RecordListRequest(s.Actor, s.Verifier, 10, 0, null), ct.Token)); Assert.Equal(before, await Snapshot(s)); }

    [FunctionalTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GivenHiddenAncestorAndCycle_WhenListing_ThenOmitBeforeInspectingCorruption(bool selected, bool terminal)
    { using var owner = new ProtectionFixture(); using var scoped = new ProtectionFixture(); var s = await ProfileSetup.Create(fixture, owner); var root = await Folder(s); var child = await Folder(s, root.Id); var hidden = await Record(s, child.Id); var visible = await Record(s); var p = await Profile(s, owner, scoped, [hidden.PublicId, visible.PublicId], [root.PublicId]); await using (var db = fixture.CreateContext()) { await db.Folders.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.ParentFolderId, child.Id).SetProperty(f => f.DeletedAt, terminal ? null : DateTimeOffset.UtcNow)); if (terminal) { db.TerminalErasures.Add(new TerminalErasure { ResourceId = root.PublicId, ResourceKind = "folder", DeletedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); } } var r = await List(selected ? s with { Verifier = await Selected(s, p.Id) } : s); Assert.Null(r.Error); Assert.Equal(visible.PublicId, Assert.Single(r.Data!.Items).RecordId); }

    [FunctionalTheory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task GivenUnrelatedDeepFolderInventory_WhenListingOnePermittedRecord_ThenDoNotAdmitOrTraverseUnrelatedRows(bool selected, bool foreign, bool shared)
    {
        using var owner = new ProtectionFixture();
        using var scoped = new ProtectionFixture();
        var s = await ProfileSetup.Create(fixture, owner);
        var unrelated = foreign ? await ProfileSetup.Create(fixture, owner) : s;
        var visible = await Record(shared ? unrelated : s);
        Guid[] collections = [];
        if (shared)
        { var resources = await AssociationSetup.Items(fixture, unrelated); await AssociationSetup.Grant(fixture, unrelated, owner, s, owner, resources.Collection); await Members(unrelated, resources.Collection, [visible.Id], []); collections = [resources.Collection.PublicId]; }
        var p = await Profile(s, owner, scoped, shared ? [] : [visible.PublicId], collections: collections);
        long? parent = null;
        for (var depth = 0; depth < 100; depth++)
        { var folder = await Folder(unrelated, parent); await Record(unrelated, folder.Id); parent = folder.Id; }
        var capture = new CapturePlan();
        var store = new RecordListStore(new ProfileSetup.Factory(fixture, capture));
        var result = await store.ListAsync(new RecordListRequest(s.Actor, selected ? await Selected(s, p.Id) : s.Verifier, 1, 0, null), default);
        Assert.Null(result.Error);
        Assert.Equal(visible.PublicId, Assert.Single(result.Data!.Items).RecordId);
        Assert.False(result.Data.HasMore);
        Assert.Equal(1, capture.Readers);
        await using var db = fixture.CreateContext();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "EXPLAIN (ANALYZE, FORMAT JSON) " + capture.Sql;
        foreach (var parameter in capture.Parameters)
        {
            command.Parameters.Add(parameter.Clone());
        }

        using var plan = JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!);
        output.WriteLine(plan.RootElement.GetRawText());
        static IEnumerable<JsonElement> Nodes(JsonElement node)
        {
            yield return node;
            if (node.TryGetProperty("Plans", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    foreach (var descendant in Nodes(child))
                    {
                        yield return descendant;
                    }
                }
            }
        }
        var nodes = Nodes(plan.RootElement[0].GetProperty("Plan")).ToArray();
        var candidates = Assert.Single(nodes, x => x.TryGetProperty("Subplan Name", out var name) && name.GetString() == "CTE candidates");
        var ancestry = Assert.Single(nodes, x => x.TryGetProperty("Subplan Name", out var name) && name.GetString() == "CTE ancestry");
        Assert.Equal(1d, candidates.GetProperty("Actual Rows").GetDouble());
        Assert.Equal(0d, ancestry.GetProperty("Actual Rows").GetDouble());
    }
    private sealed class CapturePlan : DbCommandInterceptor
    {
        public int Readers { get; private set; }
        public string Sql { get; private set; } = ""; public NpgsqlParameter[] Parameters { get; private set; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        { Readers++; Sql = command.CommandText; Parameters = [.. command.Parameters.Cast<NpgsqlParameter>().Select(x => x.Clone())]; return ValueTask.FromResult(result); }
    }

    private RecordListStore Store() => new(fixture);
    private Task<VaultResult<RecordListPage>> List(ProfileSetup.State s, int size = 100, long after = 0, long? boundary = null) => Store().ListAsync(new RecordListRequest(s.Actor, s.Verifier, size, after, boundary), default);
    private async Task<VaultRecord> Record(ProfileSetup.State s, long? folder = null) { var row = new VaultRecord { PublicId = Guid.NewGuid(), AccountId = s.InternalId, FolderId = folder, Envelope = Bytes(ProfileSetup.Envelope()), EditedAt = DateTimeOffset.UnixEpoch }; await using var db = fixture.CreateContext(); db.Records.Add(row); await db.SaveChangesAsync(); return row; }
    private async Task<VaultFolder> Folder(ProfileSetup.State s, long? parent = null) { var row = new VaultFolder { PublicId = Guid.NewGuid(), AccountId = s.InternalId, ParentFolderId = parent, Envelope = Bytes(ProfileSetup.Envelope()), EditedAt = DateTimeOffset.UnixEpoch }; await using var db = fixture.CreateContext(); db.Folders.Add(row); await db.SaveChangesAsync(); return row; }
    private async Task<Profile> Profile(ProfileSetup.State s, ProtectionFixture owner, ProtectionFixture scoped, Guid[]? records = null, Guid[]? folders = null, Guid[]? collections = null) { var input = ProfileSetup.Input(s, owner, scoped) with { RecordIds = records ?? [], FolderIds = folders ?? [], CollectionIds = collections ?? [] }; Assert.Null((await new ProfileCreateStore(fixture).CreateAsync(new ProfileCreateRequest(s.Actor, s.Verifier, input), default)).Error); await using var db = fixture.CreateContext(); return await db.Profiles.AsNoTracking().SingleAsync(x => x.PublicId == input.ProfileId); }
    private async Task Members(ProfileSetup.State s, VaultCollection collection, long[] records, long[] folders) { await using var db = fixture.CreateContext(); db.CollectionRecords.AddRange(records.Select(x => new CollectionRecord { AccountId = s.InternalId, CollectionId = collection.Id, RecordId = x })); db.CollectionFolders.AddRange(folders.Select(x => new CollectionFolder { AccountId = s.InternalId, CollectionId = collection.Id, FolderId = x })); await db.SaveChangesAsync(); }
    private async Task<string> Selected(ProfileSetup.State s, long profile) { var verifier = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)); await using var db = fixture.CreateContext(); db.VaultAccessSessions.Add(new VaultAccessSession { AccountId = s.InternalId, ProfileId = profile, HandleVerifier = verifier, IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), PolicyRevision = 1, RevocationGeneration = 1 }); await db.SaveChangesAsync(); return verifier; }
    private static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, ProtectionFixture.Json);
    private async Task<string> Snapshot(ProfileSetup.State s) { await using var db = fixture.CreateContext(); return JsonSerializer.Serialize(new { Account = await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == s.InternalId), Protection = await db.VaultProtections.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == s.InternalId), Sessions = await db.VaultAccessSessions.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), Records = await db.Records.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), Folders = await db.Folders.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), Collections = await db.Collections.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), Profiles = await db.Profiles.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.Id).ToArrayAsync(), ProfileRecords = await db.ProfileRecords.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.ProfileId).ThenBy(x => x.RecordId).ToArrayAsync(), ProfileFolders = await db.ProfileFolders.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.ProfileId).ThenBy(x => x.FolderId).ToArrayAsync(), ProfileCollections = await db.ProfileCollections.AsNoTracking().Where(x => db.Profiles.Any(p => p.Id == x.ProfileId && p.AccountId == s.InternalId)).OrderBy(x => x.ProfileId).ThenBy(x => x.CollectionId).ToArrayAsync(), CollectionRecords = await db.CollectionRecords.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.CollectionId).ThenBy(x => x.RecordId).ToArrayAsync(), CollectionFolders = await db.CollectionFolders.AsNoTracking().Where(x => x.AccountId == s.InternalId).OrderBy(x => x.CollectionId).ThenBy(x => x.FolderId).ToArrayAsync(), Grants = await db.CollectionGrants.AsNoTracking().Where(x => x.RecipientAccountId == s.InternalId || db.Collections.Any(c => c.Id == x.CollectionId && c.AccountId == s.InternalId)).OrderBy(x => x.Id).ToArrayAsync() }); }
    private sealed class RevokeAfterRead(PostgresFixture fixture, long grant) : DbCommandInterceptor
    { public int Readers { get; private set; } public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand c, CommandExecutedEventData e, DbDataReader reader, CancellationToken ct = default) { Readers++; if (Readers == 1) { await using var db = fixture.CreateContext(); await db.CollectionGrants.Where(x => x.Id == grant).ExecuteUpdateAsync(x => x.SetProperty(g => g.State, CollectionGrantState.Revoked), ct); } return reader; } }
    private sealed class ExpireBeforeRead(DateTimeOffset deadline) : DbCommandInterceptor
    { public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> result, CancellationToken ct = default) { await RealTime.Past(deadline, ct); return result; } }
}
