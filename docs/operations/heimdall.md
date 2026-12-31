# Controlled Heimdall integration

Contracts were inspected at Heimdall revision
`e193520df928b13fdd051b03c3cf7b0cea88ede9`; controlled fixtures exercise the observed
`success/errors/data` JSON envelope. Unknown, oversized, malformed, timed-out or rejected
responses fail closed. Redirects are disabled; the whole response has a ten-second bound,
including its body. The typed HTTP client emits no HTTP request/response logs.
Protected requests distinguish current identity denial (401) from unavailable/incompatible
required identity service (503 `identity_unavailable`). Both outcomes prevent execution;
upstream error text is never returned.

- Login: `POST /api/auth/login`, email/password and configured scope in the body.
- Challenge completion: `POST /api/auth/2fa/verify`, challenge and code/recovery code in the
  body; never send a challenge token as authenticated bearer identity.
- Registration: `POST /api/scopes/{configuredScope}/persons`, using only a validated narrow
  scope-owner service JWT. Role 2 must own exactly that scope. No global-admin or unscoped
  person-creation fallback exists; the returned user must be role 3 in the configured scope.
- Online authorization: validate the ES256 signature against Heimdall's published key set
  (see [Token verification](#token-verification)), issuer, audience, expiry, configured scope
  and nonempty public identity GUID, then `GET /api/persons/{identity}` with that user token.
  Require the active role-3 identity and current scope to match before executing a protected
  endpoint. A missing current deletion flag is not interpreted as active.
- Restore: retrieve the configured scope and service person with the narrow credential;
  require a nondeleted scope and service identity and current ownership in both responses.

Credentials are never returned or logged. Header/body transport is intentional; the API
does not mint identities. Public endpoints require explicit anonymous metadata; unknown
routes still return 404. Business ownership/profile/grant checks remain with the owning use
case. UC-01 exposes `POST /api/accounts`; UC-02 exposes `POST /api/auth/login` and
`POST /api/auth/2fa/verify`. Completed authentication revalidates current identity and
returns permitted public account context; pending MFA returns challenge state only.
An unbound identity receives no account rights; inactive/erased accounts are denied.
Neither endpoint opens vault access or mints an independent identity token.

## Application authentication (UC43)

Application contracts were inspected at Heimdall develop merge
`bedd912cfaa89509221d089ba992499b5a7b587a` ([PR185](https://github.com/artur-rios/heimdall-api/pull/185)).
Heimdall issues application credentials and `POST /api/applications/token` exchanges
an application ID, scope ID and secret for a short-lived application JWT. Cerberus
never accepts the application secret or mints the token. Provision
`CERBERUS_AUTH_APPLICATION_AUDIENCE` to the exact Heimdall application audience;
it is required and must differ from `CERBERUS_AUTH_AUDIENCE` for people.

Both audiences are verified the same way: see [Token verification](#token-verification).

Only `GET /api/software-secrets` accepts an application bearer. Require the exact
application audience, issuer, `tokenKind=application`, canonical application,
scope and credential IDs, signed numeric `iat`/`nbf`/`exp`, zero clock skew and no
person-role authority. People and service validators reject any `tokenKind`.
Every sensitive retrieval forwards the original bearer to Heimdall
`GET /api/applications/self`, requires the current active application/scope/credential
and JWT-derived expiry to match, and caches no positive result. A refusal returns
401; unavailable, incompatible, redirected or rate-limited validation returns503.
The dedicated client disables redirects and HTTP logging, bounds the complete
response, and rechecks token lifetime after network waits. Scope credentials used
for human grant administration never substitute for the application's own token.
See the [retrieval contract](../security/software-secret-retrieval-api.md).

## Token verification

Heimdall signs every token (person, service and application) with ES256 since its 3.0.0, stamps
the key's RFC 7638 thumbprint on the `kid` header, and publishes the public keys at
`GET /.well-known/jwks.json`. Heimdall 4.0.0 holds no shared secret at all. Cerberus verifies
tokens against that key set, for both audiences.

| Setting | Required | Value |
| --- | --- | --- |
| `CERBERUS_HEIMDALL_JWKS_URL` | yes | Where Heimdall publishes its key set. Inside the platform, the internal address `http://heimdall-api.<environment>:8080/.well-known/jwks.json`; anywhere else `https://<Heimdall's public host>/.well-known/jwks.json`. |
| `CERBERUS_AUTH_VALIDATION_SECRET` | no | The overlap only: the HS256 secret of a Heimdall older than 3.0.0. At least 32 printable ASCII characters. |
| `CERBERUS_AUTH_VALIDATION_SECRET_PREVIOUS` | no | The overlap only: the secret before that one. Refused without `CERBERUS_AUTH_VALIDATION_SECRET`. |

`CERBERUS_HEIMDALL_JWKS_URL` is an absolute `http` or `https` address without credentials in it;
start-up refuses anything else, naming the setting. Plain `http` is accepted in every environment,
unlike `CERBERUS_HEIMDALL_BASE_URL`: the key set holds public keys only, and the platform's internal
address has no TLS. Outside the platform's network, use `https`: whoever can answer that request
decides which keys Cerberus trusts.

How the key set is used:

- Nothing is fetched at start-up, so Cerberus starts while Heimdall is down. The first token that
  names a key fetches the key set; the keys are then kept in memory, per replica.
- A token naming a `kid` Cerberus does not know fetches the key set again, at most once a minute
  for the whole replica, and concurrent requests share that one fetch. Tokens with invented key
  ids therefore cost Heimdall one request a minute. A rotated key is picked up within a minute of
  its first token.
- A fetch has five seconds, reads at most 64 KiB, follows no redirect and sends no credential. One
  that fails, or holds no usable ES256 key, changes nothing: the keys already known stay in use
  and a warning names the reason (`Heimdall's signing keys were not refreshed from …`), never the
  body. A successful refresh logs the key ids at information level.
- A token without a `kid`, or naming a key Heimdall does not publish, is refused. While no key is
  known and no secret is configured, every token is refused (401); nothing else stops working.
- Only ES256 is accepted against the published keys, whatever a token's `alg` header says: an
  HS256 token keyed with a published public key is refused.

The overlap. While `CERBERUS_AUTH_VALIDATION_SECRET` is set, a token the key set did not verify
gets a second, separate check with the shared secrets only, under HS256 only, so tokens a Heimdall
older than 3.0.0 issued stay valid. Every claim check applies to them unchanged. No current
Heimdall issues such a token, and whoever holds the secret can sign one, so remove both variables:
unset them (an empty value is refused at start-up) and restart; no code change is needed. With
neither set, an HS256 token is refused whatever it is signed with. The durable registration
fingerprint secret must differ from both while they are set.

## The emails Heimdall sends for Cerberus

Heimdall sends the emails of Cerberus' identities itself, through Hermes: the second-factor code at
sign-in, and whatever else it sends a person of the scope. Unless the scope names a sender, they come
from Heimdall's default one, and a person who only knows Cerberus sees Heimdall. The sender is a
setting of Cerberus' scope in Heimdall, set once in each environment with the scope's other
settings. It needs Hermes 1.2.0 and heimdall-api 8.5.0, or later.

1. **Let Heimdall send from Cerberus' address.** Hermes sends for a client only from the addresses
   that client lists. In the environment's Hermes, add Cerberus' address to Heimdall's client:
   `HERMES_CLIENTS__<n>__SENDERS__<i>=Cerberus <cerberus@mail.techcraftsmen.dev>`, `<n>` being
   Heimdall's client and `<i>` the next free sender. The address is on the domain that
   environment's Hermes sends from (its `MAILGUN_DOMAIN`): `mail.techcraftsmen.dev` in production.
   Homologation's Mailgun sandbox sends only from its own domain, so use an address of that domain
   there. Restart Hermes: it refuses to start when a client lists an address twice.
2. **Set the scope's sender.** As a Heimdall System Admin (a Scope Admin cannot), set `senderName`
   to `Cerberus` and `senderAddress` to that address on Cerberus' scope, in heimdall-ui or with
   `PUT /api/scopes/{id}/email-links`. That request's body is the whole state of the scope's
   verification and password-reset links: send them with the sender, since one left out is cleared.
   Heimdall answers 400 "Heimdall may not send from this address." while Hermes does not list the
   address for its client, which is why the first step comes first, and 503 while it cannot reach
   Hermes.

Cerberus has no setting of its own for this, and nothing in it changes: it never sends an email.
To check, sign in as an identity with a second factor by email and read the code's sender.
