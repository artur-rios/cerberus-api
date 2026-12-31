# Changelog

All notable changes to the Cerberus API are recorded in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

No release has been tagged yet. Independent review of the encryption protocol was deferred for
development into `develop` only; it is still required before any release.

### Added

- `DELETE /api/trash` permanently erases current owned trash under an account-wide
  session and expected account revision. Typed intent, a coalesced outbox and
  complete durable ledger precede fenced physical removal; success returns four
  safe counts. Backup replay now physically erases folders, collections and profiles
  while preserving active/foreign content and selected-session scope.

- `POST /api/trash/{id}/restore` atomically restores the surviving owned deletion
  unit before its original deadline, revalidates former links against current
  scope, reports safe omissions and preserves native bytes and revoked grants.

- `GET /api/trash` returns native encrypted deletion roots and original deadlines,
  with current owner/selected-profile scope, bounded authenticated pagination,
  typed terminal exclusions and no-store responses. Folder cascades appear once;
  independently prior deletions retain their own operation and expiry.

- `GET /api/software-secrets` validates a distinct-audience Heimdall application
  token and live credential on every read, then releases only exact currently
  granted native ciphertext and signed provisioning under database-time checks.
  Application tokens cannot enter human routes. Explicit previous-key rotation
  is supported; a distinct configured application audience is now required.

- `DELETE /api/accounts/me/permanent` commits irreversible typed intent, durably
  records account erasure and purges owned data under fenced worker claims while
  retaining foreign shared content and the linked Heimdall identity. Restore
  replay removes erased accounts before traffic resumes.

- Restricted Heimdall password/MFA recovery and `POST /api/accounts/me/closure/cancel`
  restore only unexpired pending accounts, cancel purge claims atomically and
  require new vault sessions and explicit regranting.

- `POST /api/accounts/me/closure` atomically revokes account sessions and grants,
  retains encrypted data for 30 days, and preserves the original purge deadline
  across freshly authenticated retries.

- `POST /api/sync/edits` applies bounded encrypted native creates and content
  updates under current permissions, with timestamp/sequence ordering, durable
  scoped operation idempotency, safe per-item outcomes and atomic rollback.

- Selected-profile `GET /api/sync/changes` returns durable opaque continuations,
  current native encrypted payloads/provisioning, known typed removals and minimal
  terminal tombstones. Invalid or expired history requires explicit clear-scope
  resynchronization; checkpoint updates roll back on authority/storage failures.

- Profile-scoped `POST /api/offline-authorizations` returns a native ES256 lease
  bound to current owner access, policy, protection and sharing grant revisions,
  with explicit disabled renewal and separate issuer/signing-key provisioning.
  Required CI verifies server-produced leases with independent Python/Java clients.

- Owner-only `PUT /api/accounts/me/offline-policy` sets a positive whole-second
  renewal interval or explicitly disables renewal, with policy-version concurrency,
  current authority checks and no-store responses. Old-version vault sessions become
  stale; disconnected leases retain their previously issued policy.

- Owner-only `GET /api/accounts/me/offline-policy` returns the current saved renewal
  setting, duration and policy/revocation versions, with a 24-hour initial policy,
  explicit disabled state, current session checks and no-store responses.

- Owner-only software access revocation (UC-44) through strict
  `DELETE /api/software-grants/{grantId}` with an exact active revision. One
  guarded transaction advances the revoked revision, empties the recipient key
  and atomically erases every typed target/envelope row. Nonrevealing denial,
  current selected-session administration, concurrency/reactivation winners,
  rollback, clean retry and post-write checks are covered. Success returns only
  grant ID/revision with no-store; vault data and owner sessions remain unchanged.
  No Heimdall application call is made. UC-43 remains blocked, copied ciphertext
  cannot be recalled and offline delivery/security review remain separate gates.
  See the [software access revocation API](docs/security/software-access-revocation-api.md).

- Explicit owner-only read-only software access grants (UC-42), with scoped
  active Heimdall application lookup, native envelope/key binding and one atomic
  typed target aggregate. Strict POST transport returns only grant ID/revision;
  exact revoked reactivation replaces the whole key/scope once, while active
  replay conflicts. Real PostgreSQL/native HTTP tests cover selected ownership,
  foreign denials, upstream failures and rollback. Software authentication and
  retrieval (UC-43), client interoperability and independent
  security/protocol approval remain separate gates. See the
  [software access API](docs/security/software-access-api.md).

- Owner-only collection access revocation (UC-37) with an exact active-grant
  revision check, wrapper erasure and one atomic recipient-generation increment.
  Old wide and selected handles become stale; fresh access excludes the revoked
  collection and inherited members. Retained profile links stay inert until an
  explicit UC-35 regrant with a new native envelope. Strict DELETE transport,
  three-field output, rollback and clean retry are verified. Online revocation
  does not recall copied keys; client rotation and UC-48 offline delivery remain
  separate. See the [collection revocation API](docs/security/collection-api.md#revoke-collection-access-uc37).

- Owner-only collection permission changes (UC-36) with an exact active-grant
  revision check and mandatory next-revision native recipient envelope. The
  permission update and recipient account revocation-generation increment commit
  atomically. Previous wide and selected recipient handles become stale; fresh
  unlocks preserve permitted reads and enforce read-write/read-only member edits.
  Strict HTTP transport, six-field output, selected isolation, rollback and clean
  retry are verified. See the
  [collection access-change API](docs/security/collection-api.md#change-collection-access-uc36).

- Owner-only collection access grants (UC-35) with strict initial creation and
  explicit same-identity revoked regrant, native recipient-envelope binding and
  read-only/read-write access. Ordered owner/recipient account locking prevents
  reciprocal foreign-key deadlocks. One grant row commits with an exact direct
  record/folder visibility projection; recipient profiles and collection/member
  metadata remain unchanged. Current recipient GET/list visibility, selected
  isolation, safe HTTP errors and rollback are verified. See the
  [collection grant API](docs/security/collection-api.md#grant-collection-access-uc35).

- Owner-only atomic collection membership replacement (UC-34), with exact typed
  member sets and a same-epoch envelope for the client key manifest. Selected access cannot
  expand its current visibility. Every active native grant validates and keeps
  its wrapper/revision; only direct symmetric-difference members receive structural
  bumps. Current GET/list visibility, strict HTTP transport, winner retry and
  rollback are verified. See the
  [collection membership API](docs/security/collection-api.md#replace-collection-membership-uc34).

- Recoverable owner-only collection deletion (UC-33), with one exact 30-day
  deadline, atomic membership removal and active grant revocation. Underlying
  records/folders, direct access and opaque content survive; restore cannot revive
  revoked grants. Native selected authority, lifecycle races and rollback are
  enforced through the strict six-field HTTP contract. See the
  [collection deletion API](docs/security/collection-api.md#recoverably-delete-a-collection-uc33).

- Owner-only encrypted collection updates (UC-32), with strict expected-revision
  requests, fixed key epoch and fresh salt/nonce for changed envelopes. Updates
  return four metadata fields and preserve memberships, grants and recipient
  wrappers. Current native RO/RW recipients receive 403 after proof validation;
  hidden targets remain 404. Authority changes and concurrent updates fail safely.
  See the [collection update API](docs/security/collection-api.md#update-an-owned-collection-uc32).

- Encrypted collection detail (UC-31), with current owner/native recipient scope,
  exact selected-profile admission, actor-only profiles and sorted direct typed
  members from one read-only permission snapshot. Relevant native, projection and
  ancestry corruption fail without payload; unrelated corruption is isolated.
  See the [collection detail API](docs/security/collection-api.md#get-an-encrypted-collection-uc31).

- Encrypted collection listing (UC-30), with current ownership/native recipient
  grants, exact selected-profile scope and bounded encrypted continuations.
  Permissions are reapplied before pagination; listing preserves stored data.
  See the [collection API](docs/security/collection-api.md).

- Owned encrypted collection creation (UC-29), with current selected scope,
  initial profile/folder/record links and atomic structural metadata updates.
  Native complete protection rotation includes new collections; recipient
  membership cannot transfer ownership. See the
  [collection create API](docs/security/collection-api.md#create-a-collection-uc29).

- Owned folder moves (UC-28) with atomic root/immediate-parent metadata,
  per-member selected scope checks, cycle rejection and current native recipient
  bindings. Encrypted subtree content and direct links remain unchanged; current
  GET/list inheritance changes immediately. Durable synchronization remains later
  work. See the [folder move API](docs/security/folder-api.md#move-a-folder-uc28).

- Recoverable owned folder deletion (UC-27), with atomic active subtree/record
  cascades, one 30-day deadline, retained opaque ciphertext and typed restore
  snapshots. Earlier independent trash retains its deadline; recipient reads
  disappear while grants remain active. Restore, physical expiry and durable
  synchronization remain later work. See the
  [folder deletion API](docs/security/folder-api.md#recoverably-delete-a-folder-uc27).

- Encrypted folder content updates (UC-26), with current owner/native read-write
  scope, revision conflict protection, guarded permission revalidation and rollback.
  Folder organization and descendant content stay unchanged.
  See the [folder update API](docs/security/folder-api.md#update-encrypted-folder-content-uc26).

- Encrypted folder detail (UC-25), with current owner or native recipient scope,
  selected folder ancestry and only visible direct profile, effective collection
  and independently permitted parent references from one permission snapshot.
  See the [folder detail API](docs/security/folder-api.md#get-an-encrypted-folder-uc25).

- Encrypted folder listing (UC-24), with current owner or native recipient
  scope, selected member descendants, hidden ancestry and record-only
  nonexpansion, one permission snapshot and opaque high-water pagination.
  Read-only and read/write recipients receive only included encrypted folders.
  See the [folder list API](docs/security/folder-api.md#list-encrypted-folders-uc24).

- Encrypted owned folder creation (UC-23), with current account-wide or selected
  access, direct and owned-collection parent ancestry, typed ID reservation,
  atomic profile links and immediate-parent metadata. New folders participate
  in complete protection rotation and can contain records immediately. See the
  [folder creation API](docs/security/folder-api.md).

- Permanent owned record erasure (UC-22), with current active/trash scope, typed
  terminal IDs, durable intent and fenced purge recovery. Success follows ledger
  flush and physical removal; failures after intent keep deletion irreversible.
  Backup replay removes record ciphertext before traffic and preserves other kinds
  sharing its UUID. Terminal records leave rotation inventory while recoverable
  trash remains. See the [record API](docs/security/record-api.md#permanently-delete-a-record-uc22)
  and [restore runbook](docs/operations/restore.md#typed-permanent-record-erasure-uc22).

- Owned record folder moves (UC-21) preserve ciphertext, identity, client time and
  direct links while atomically updating record and changed immediate parent
  metadata. Selected moves retain or narrow effective profile/collection scope;
  native recipient visibility follows current ancestry, with current resulting
  native envelopes and pin evidence revalidated. No-op/retry and concurrent
  edit/trash/rotation behavior remain optimistic and fail closed. See the
  [record API](docs/security/record-api.md#move-an-encrypted-record-uc21).

- Recoverable owned record deletion (UC-20), with exact revision checks, unchanged
  retained ciphertext, restricted association snapshots and a 720-hour deadline.
  Atomic link removal and immediate parent metadata updates hide the record while
  preserving selected access. Native recipients cannot delete, and retries cannot
  extend retention. Restoration and typed expiry remain later release prerequisites.
  See the [record API](docs/security/record-api.md#delete-an-encrypted-record-uc20).

- Encrypted record replacement (UC-19) for current owners and native read/write
  recipients, with optimistic revisions, immutable relationships and four-field
  metadata responses. Database-time scope/ancestry guards, native grant validation
  and compatible row locks preserve winners during revocation, hierarchy changes,
  reciprocal edits, creation and owner rotation. See the
  [record API](docs/security/record-api.md#update-an-encrypted-record-uc19) for request
  fields, epoch/context rules and retry behavior.

- Encrypted record lookup (UC-18) by canonical public UUID, with current selected
  scope and native collection-grant validation. Responses include only visible
  direct profile, parent-folder and collection references; direct record access
  hides parents outside scope, and recipients never receive owner profile IDs.
  One database snapshot reads only the target and its ancestry. Shared native
  validation rejects quoted collection epochs before returning ciphertext. See the
  [record API](docs/security/record-api.md#get-an-encrypted-record-uc18) for fields
  and failure behavior.

- Encrypted record listing (UC-17) with current account-wide/selected-profile scope,
  native recipient collection grants, direct and descendant membership, deduplicated
  keyset pages and opaque bound cursors. One database snapshot enforces permission
  and ancestry before pagination; responses expose only encrypted record metadata.
  Apply the additive `CollectionMembership` migration before deployment. See the
  [record API](docs/security/record-api.md) for cursor, visibility and error rules.

- Encrypted record creation with owned profile/folder links (UC-16), including new
  content inside native selected-profile access, atomic parent metadata updates and
  rollback on failure. See [record API](docs/security/record-api.md) for the request,
  scope, timestamp and retry rules.

- Opening profile access with native scoped proofs in Master and PerProfile modes (UC-15): fresh-identity
  challenge bootstrap, one-use proof consumption and opaque handles restricted to the selected profile.
  See [profile access API](docs/security/profile-access-api.md) for exact bodies, expiry and retry behavior.

- The specifications: initial notes, business rules, the formal requirements and the use case specification.
- The .NET 10 solution scaffold, with typed configuration validation, request byte limits and no-store responses.
- PostgreSQL persistence with its initial migration, and durable erasure files and retention leases.
- Strict Heimdall token validation and scoped Heimdall adapters with online identity revalidation.
- Restore reconciliation that replays erasures before traffic resumes.
- Command-line modes to validate configuration, migrate the database and reconcile a restore without starting HTTP.
- A development container image, a generated OpenAPI contract, and a protocol-review record validator.
- A protocol interoperability harness, and the recorded owner deferral of independent protocol review for
  development.
- Account registration that creates the Heimdall identity and the encrypted account, with idempotent retries and
  reconciliation (UC-01).
- Authentication delegated to Heimdall, including second-factor challenges (UC-02).
- Reading and atomically updating the encrypted account details with current vault access (UC-03, UC-04), and
  updating Heimdall identity details (UC-05).
- Vault protection: initializing and changing it, recovering vault access and refreshing the recovery key
  (UC-38 to UC-41).
- Creating profiles, listing the permitted ones with opaque pagination, and retrieving one within the current vault
  scope (UC-09 to UC-11).

- Updating opaque profile content with optimistic concurrency and immutable key protection (UC-12).
- Recoverable profile deletion with durable trash membership, a 30-day deadline, queued retention work and
  revocation of selected profile handles while retaining encrypted content (UC-13).

- Replacing profile associations to owned records/folders and owned or explicitly shared collections, with current
  grant checks and selected-handle scope limits (UC-14).
- Real association IDs in profile creation, retrieval and list items; profile trash snapshots and removes its links
  while retaining underlying resources and other profiles' memberships.
- Complete vault content rotation covering retained owned records, folders, collections and active owned grants,
  including trash; received and revoked grants remain unchanged.
- `docs/operations/heimdall.md` says how to make the emails Heimdall sends for Cerberus, such as the
  second-factor code, come from Cerberus' address and not from Heimdall's default sender: the address
  listed for Heimdall's client in Hermes, then the scope's sender set by a Heimdall System Admin (#169).
  Nothing changes in the API, which sends no email.

### Changed

- Heimdall's tokens (person, service and application) are verified as ES256 against the key set Heimdall publishes
  at `/.well-known/jwks.json`, no longer as HS256 with a shared secret
  ([#120](https://git.techcraftsmen.net/artur-rios/cerberus-api/issues/120)); Heimdall has signed every token ES256
  since its 3.0.0 and accepts no HS256 since 4.0.0. For an operator:
  - **Set `CERBERUS_HEIMDALL_JWKS_URL`.** It is required: start-up refuses to run without an absolute `http` or
    `https` address there, naming the setting. Inside the platform it is the internal address,
    `http://heimdall-api.<environment>:8080/.well-known/jwks.json`; anywhere else,
    `https://<Heimdall's public host>/.well-known/jwks.json`.
  - **Remove `CERBERUS_AUTH_VALIDATION_SECRET` and `CERBERUS_AUTH_VALIDATION_SECRET_PREVIOUS`.** Both are now
    optional and serve only an overlap with a Heimdall older than 3.0.0: while the first is set, a token the key set
    did not verify is still checked against the secrets, as HS256 only. Unset them and restart; no code change is
    needed, and with neither set an HS256 token is refused. An empty value, or the previous secret without the
    current one, stops start-up.
  - The key set is fetched when a token names a key (`kid`) Cerberus does not know, at most once a minute, and kept
    in memory; nothing is fetched at start-up, so Cerberus starts while Heimdall is down. A fetch that fails keeps
    the keys already known and logs `Heimdall's signing keys were not refreshed from …` as a warning. While no key
    is known and no secret is set, every token is refused with 401. A token without a `kid`, or naming a key
    Heimdall does not publish, is refused. See
    [token verification](docs/operations/heimdall.md#token-verification).
  - Claims, issuer, audiences, lifetimes and every endpoint are unchanged; so is the OpenAPI contract.

- The OpenAPI document (`docs/contracts/openapi.json`) is now OpenAPI 3.1 (`"openapi": "3.1.2"`, it was 3.0.4), so a
  client generator that reads 3.1 (swagger_parser 2) accepts the `null`s the API writes: 3.0's `nullable` counts only
  beside a `type`, which a reference does not have. Nullable fields use 3.1's null type instead of the `nullable`
  keyword, which 3.1 dropped: `type: ["null", "string"]` and the like for the 321 nullable scalars and arrays, and
  `anyOf: [{ $ref }, { type: "null" }]` for the 4 nullable references (`AuthenticationOutput.account`,
  `ContentReplacement.keyWrappers`, `ClosureRecoveryAuthenticationOutput.account` and
  `ProfileKeyWrappers.passwordWrapper`, the last two hand-written `oneOf`s until now). `SyncChangeItem.data` is
  `oneOf` its five resource variants and `{ type: "null" }`, and `FailureOutput.data` is `{ type: "null" }`. The
  API serves no `/swagger` endpoint; `tools/OpenApiGen` writes the document through
  `ContractRegistration.WriteContract`. Nothing changes on the wire.

- `scripts/openapi.py` names where the generated OpenAPI document drifts from `docs/contracts/openapi.json` (up to
  20 JSON Pointers, each with the committed and the generated value), so a failed check says what to look at.

- The `ArturRios.*` packages are on their newest releases: `ArturRios.Util.WebApi` 5.2.0 → 6.0.0,
  `ArturRios.Util.Test` 5.0.1 → 6.0.0 (test-only), `ArturRios.Configuration` 2.0.0 → 2.0.1, `ArturRios.Data.PostgreSql`
  4.0.0 → 4.0.1, `ArturRios.Data.Relational.Core` 5.0.1 → 5.0.2, `ArturRios.Output` 3.3.1 → 3.3.2, `ArturRios.Util`
  2.2.0 → 2.2.1, `ArturRios.Extensions` and `ArturRios.Jwt` 1.4.1 → 1.4.2, and `ArturRios.Logging`,
  `ArturRios.Mediator` and `ArturRios.Validation` 2.0.1 → 2.0.2. `Swashbuckle.AspNetCore` moves from 10.3.1 to 11.0.1,
  on `Microsoft.OpenApi` 3.11.0, now that `ArturRios.Util.WebApi` is built on it. Swashbuckle 11 adds a null-only branch
  of its own to `SyncChangeItem.data`'s `oneOf`; the contract filter now replaces it with the single null branch the
  contract already had, so `docs/contracts/openapi.json` is unchanged. The `.env` precedence is unchanged too: an
  environment variable the process already has has won over the file since `ArturRios.Configuration` 2.0.0. The HTTP
  API and the OpenAPI contract are unchanged.
- Dependencies are on their latest stable releases: `ArturRios.Data.Relational.Core` 4.0.1 → 5.0.1 and
  `ArturRios.Data.PostgreSql` 3.0.2 → 4.0.0 (entities derive from `Entity<long>` / `VersionedEntity<long>`; the
  schema is unchanged), `ArturRios.Configuration` 1.2.0 → 2.0.0, EF Core, ASP.NET Core and `Microsoft.Extensions.*`
  10.0.12 → 10.0.15 and FluentValidation 12.1.1 → 12.2.0; test-only, `ArturRios.Util.Test` 3.0.0 → 5.0.1 on xUnit v3
  (`xunit` 2.9.3 → `xunit.v3.mtp-off` 4.0.3, still run through VSTest), `Microsoft.NET.Test.Sdk` 18.12.0 and
  `Testcontainers.PostgreSql` 4.16.0. With `ArturRios.Configuration` 2.0.0, an environment variable the process
  already has wins over the `.env` file's value for the same key; the file won before. `Swashbuckle.AspNetCore`
  stays on 10.3.1: 11.0.1 changes the generated contract (`SyncChangeItem.data` gains a second null branch in its
  `oneOf`). The HTTP API and the OpenAPI contract are unchanged.
- The protocol harness's locked dependencies are on their latest stable releases: Bouncy Castle 1.86 → 1.87,
  jackson-core 2.22.3 → 2.23.0, Surefire 3.6.0 → 3.6.1, the jar plugin 3.5.1, the plugins' Plexus overrides
  3.6.1/4.0.3 → 3.6.2/4.1.0, pip 26.2.1 → 26.3 and pycparser 3.0 → 3.12. `dependencies.lock.json` was regenerated
  from a fresh cache (its OSV audit passes) and `docs/security/interoperability-vectors.json` re-executed against it;
  both native suites and all 322 cases in every direction still pass.

### Fixed

- A request body the server refuses while reading it is answered with the status the server meant, not 500
  `internal_failure`: a malformed one (badly chunked, for example) is 400 `request_body_invalid`, and one sent slower
  than the minimum data rate is 408 `request_timeout`, both as a `ProcessOutput` in `application/json`, logged as the
  client's mistake without a stack trace. An oversized body still gets the empty 413, and every other failure still
  answers 500 `internal_failure`. This changes the wire for those two cases; the OpenAPI document lists them on every
  operation that takes a body.

- The OpenAPI document lists the statuses Kestrel answers itself before the API sees a request, with no body: 408
  (headers too slow), 414 (request line too long), 431 (headers too large) and 505 (an HTTP version it does not
  speak) on all 64 operations, and its 400 (a malformed request line or header, a missing Host, an invalid
  Content-Length or transfer coding) beside the API's own 400, or alone on the three health routes. The 500's
  description says that a request body Kestrel refuses as it is read (badly chunked, or slower than the minimum
  data rate) arrives as `internal_failure` too, and the 413's that Kestrel's own body limit ends there as well.
  `POST /api/vault/challenges`' 409 says why it stays listed. `info.description` names what OpenAPI cannot list as
  an operation's response: 404 for an unknown path, 405 (or 401 first) for an undeclared method, the restore
  barrier's 503 for both, connections that close with no response, and that no reverse proxy is in front of the
  API yet. Nothing changes on the wire.

- The OpenAPI document no longer lists a 409 for `GET /api/vault/protection` and `GET /api/vault/recovery-material`.
  The vault controller declared 409 for all its routes, but these two answer through `VaultProtectionQueryMessages`,
  which maps no error to 409; the routes that can conflict (initialize, change, recover, refresh recovery, challenge,
  unlock) still list it. Every operation's error statuses are now checked to be exactly what it can answer: its
  handler's codes through its status map (for a map several operations share, only the codes that operation's
  handler emits), and what the pipeline answers around it. Nothing changes on the wire.

- The OpenAPI document lists the 500 `internal_failure` every operation can answer: `SafeFailureMiddleware` writes
  it, a `ProcessOutput`, for any exception behind it, as `application/json` only. It lists only the media types the
  server sends: `text/plain` is gone from all 395 responses that listed it (MVC writes `text/plain` only for a
  string, and no action answers one, so a request for it got `application/json`), and every JSON response keeps
  `application/json` and `text/json`, which an object result can negotiate. The responses only middleware writes
  (the new 500, `/health/details`' 401 and 403) list only `application/json`, and the 413 still has no body.
  Nothing changes on the wire.

- The OpenAPI document's error responses now describe the bodies the server sends. A request whose handler fails is
  answered with the action's whole envelope, `"data": null` included, which the documented `ProcessOutput` (no
  `data`, no other members allowed) refused. Every error response of an action answering an envelope is now
  `FailureOutput`: `ProcessOutput`'s members and an optional `data` that is only ever `null`, which also covers a
  request refused before its handler ran (validation, authentication, the restore barrier, the vault proof). The
  409 of `GET /api/sync/changes` is the page envelope (`resynchronization_required`) or `FailureOutput`
  (`revision_conflict`). The account export and the health routes write `ProcessOutput` only, and keep it. A 413 is
  the request limit's, with no body: 25 operations documented a `ProblemDetails` body for it, and 25 did not list
  it, though any request over the limit gets it; every operation now lists it without a body. The 7 operations
  whose body the vault-proof check does not read (registration, login and its second factor, account and identity
  updates, vault initialization and vault challenges) list the 415 `application/problem+json` `ProblemDetails`
  that MVC answers for an unreadable `Content-Type`. Nothing changes on the wire.

- The OpenAPI document (`docs/contracts/openapi.json`) now tells API clients what the server already does, so a
  client generated from it can trust it strictly. Every `[FromBody]` request body is `required` (a missing body was
  always answered with 400 `validation_failed`), including `POST /api/accounts`, which answers 201 created or 200
  replayed. A member that can be written as JSON `null` and was published as a bare `$ref`, such as
  `AuthenticationOutput.account` on a login that still needs a second factor, is now a nullable reference
  (`anyOf` with the `$ref` and the null type, in OpenAPI 3.1: see Changed). The success codes were already exact
  and are now checked against the status maps. Nothing changes on the wire: statuses, bodies and JSON are as before.

- The `test` check runs every test once. It ran the unit tests, then the functional tests, then all of them again
  for the `.trx` results: about 21 of its 34 minutes repeated tests already run. One unfiltered run now writes the
  results and the coverage, and still runs a test with neither Category trait.

- The protocol harness's dependency audit sets aside GHSA-xxph-c9ww-hj94 on Maven 3.10.0's own
  `lib/guava-33.7.1-jre.jar` only, until 2027-01-31, and lists it in its report: no Maven release bundles the fixed
  Guava yet, and the harness deserializes no Java objects. Any other advisory, jar, version or date still fails.

- Profile creation rejects scoped verifier reuse across retained owned profiles, including trash. Challenge/open
  fail closed on legacy duplicate or corrupt retained keys; use independent keys and fresh replacement profile IDs.

- Profile create/update reject client timestamps that round down to the default storage value. Accepted UTC
  timestamps are normalized down to microseconds before database binding, including dates before 2000.
- Vault protection rotation accepts the original signed wrapper revision after profile content/metadata revisions
  advance, while binding replacement wrappers to the new revision.

- Vault content rotation rejects reused account envelope salt/nonce and rolls back profile/resource sequence
  regressions with the rest of the transaction.

### Security

- No key that can sign a Heimdall token needs to be configured in Cerberus any more: it holds Heimdall's public keys
  only. Each kind of key verifies its own algorithm only (a published key ES256, an overlap secret HS256), in
  separate checks, so a token's `alg` header never selects the kind of key and an HS256 token keyed with a published
  public key is refused.

- GHSA-jhxf-6qff-p2jg (a denial of service in `Microsoft.Bcl.Cryptography` up to 10.0.15, which failed NuGet's
  restore audit with `NU1903`): `ArturRios.Jwt` 1.5.0 → 1.5.1, `ArturRios.Util.WebApi` 6.0.2 → 6.0.3 and, test-only,
  `ArturRios.Util.Test` 6.1.2 → 6.1.3. They require the fixed 10.0.16 themselves, in place of the 10.0.2 that
  `Microsoft.IdentityModel.Tokens` asks for, so no pin is needed.

[Unreleased]: https://github.com/artur-rios/cerberus-api/commits/develop
