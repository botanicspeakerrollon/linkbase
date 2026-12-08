# Security audit against NIST publications

A point-in-time review of the code at `69ebb17`, made on 9 December 2026. Only tests and docs changed on `main` while it
was being written. It is not kept up to date, and it is not a certification or an assessment by an accredited assessor.

## Scope and method

"NIST standards" is not one thing, so the review used the three that apply to a web application and its source:

| Publication | Used for |
| --- | --- |
| SP 800-53 Rev. 5, security controls | The technical controls an application can meet: AC, AU, CM, CP, IA, SC, SI, SR |
| SP 800-63B-4, authentication | Sign-in and session length |
| SP 800-218 v1.1, Secure Software Development Framework (SSDF) | How the code is built, checked and released |

Not covered: policy, people and physical controls (which need an organisation, not a code base), a control baseline
(Low, Moderate or High, since the system has not been categorised under FIPS 199), SP 800-171, CSF 2.0 and the AI Risk
Management Framework. Control mappings and severities are the reviewer's judgement.

Evidence came from reading the sign-in, access control, history, network, upload and deployment code; a package check;
the test suite; and a run of the app in `Demo` mode on a throwaway database. Not every source file was read, and no
penetration test was done. **Checked** below means seen in a running system; everything else comes from reading the code
or configuration.

## Summary

Data access control is the strongest part: row security that fails closed, field masking and tests for both. The weakest
parts are protecting and completing the audit record, defaults that leave a new installation open, and release hygiene.
Against an 800-53 baseline the app would not pass today, mostly for reasons in the AU, AC and SC families.

| Id | Severity | Finding | Controls |
| --- | --- | --- | --- |
| [A-1](#a-1-history-can-be-altered) | High | History can be altered or deleted at the database | AU-9, AU-10 |
| [A-2](#a-2-a-new-installation-is-open) | High | With default settings nobody signs in and everyone is an administrator | AC-3, AC-6, CM-6, PW.9 |
| [A-3](#a-3-no-role-below-editor) | High | Anyone who signs in can edit and delete | AC-2, AC-6 |
| [A-4](#a-4-security-events-are-thinly-logged) | High | Security events are not logged, or lack who and from where | AU-2, AU-3, AU-12 |
| [A-5](#a-5-backups) | High | Backups are unencrypted and cover one database | CP-9, SC-28 |
| [A-6](#a-6-database-connections-and-credentials) | Medium | Database certificate is not verified; the app runs as the owner | SC-8, AC-6 |
| [A-7](#a-7-keys-at-rest) | Medium | Cookie-signing keys are stored unencrypted | SC-12, SC-28 |
| [A-8](#a-8-sessions-and-api-keys) | Medium | No idle timeout; API keys need never expire | AC-11, AC-12, IA-5, 800-63B |
| [A-9](#a-9-no-rate-limiting) | Medium | No rate limiting | SC-5, AC-7 |
| [A-10](#a-10-web-hardening) | Medium | Content security policy, host list and cookie flags are loose | SC-23, CM-6 |
| [A-11](#a-11-network-boundaries) | Medium | Outbound traffic is open; the Azure database accepts any Azure service | SC-7 |
| [A-12](#a-12-supply-chain) | Medium | Build inputs are not pinned | SR-3, SR-4, PO.3, PS.3 |
| [A-13](#a-13-checking-and-responding) | Medium | Scans do not block, no code analysis, no way to report a flaw | SA-11, SI-2, PW.7, RV.1 |
| [A-14](#a-14-smaller-items) | Low | Uploads, address checks, committed packages, retention, notices, MFA | Various |

## Findings

### A-1. History can be altered

**Checked.** With row security on, the viewers' role `linkbase_app` holds `UPDATE` and `DELETE` on `change`, `change_set` and
`justification`. Only `change` has row security, which blocks both there. `change_set` and `justification` have none: as
`linkbase_app`, an `UPDATE` of a justification's `actor` and a `DELETE` of it both succeeded (then rolled back). The
database has no triggers. With row security off the app connects as the owner, so nothing protects any of the three.

No page or command that edits history was found. The exposure is a code bug, an injection flaw or anyone with the
database password rewriting who did what and why. HIS-1 calls the trail append-only and marks it Met; today that is a
property of the code, not of the data.

*Fix:* grant only `SELECT` and `INSERT` on the three tables (the app code reads and inserts them), add triggers refusing
update and delete for every role the app uses, and send a copy somewhere the app cannot write. The `console` change hook
carries ids but not values or the actor, so it is not that copy.

### A-2. A new installation is open

`Security:Identity` defaults to `configured`, where nobody signs in. `Auth:Admin:Claim` defaults to unset, where everyone
is an administrator, including under `oidc`. Outside Development the first logs a warning; the second says nothing. Both
are documented ([operations](operations.md#administrators), SEC-4).

*Fix:* outside Development, refuse to start in `configured` mode, or with sign-in and no administrator claim, unless a
setting says that is meant.

### A-3. No role below editor

Under `oidc` any account the provider will sign in can use the app: no claim is required to get in. Everyone in can add,
edit, delete, merge and revert what they can see. `Auth:Admin` covers labelling, importing, model changes and refresh
only. The API is read-only.

*Fix:* a claim required to use the app at all, and a second one required to write, checked in the services as
`AdminAccess` is.

### A-4. Security events are thinly logged

- The request log holds method, path, status and duration: no user and no client address.
- **Checked:** a rejected API key is logged, but with no address or key id.
- Sign-in and token events from ASP.NET Core are below the configured `Warning` level for `Microsoft.AspNetCore`.
- No log line was found for a refused administrator action, creating or revoking an API key, turning row security on or
  off, a file download or an export.
- History records the actor for hand edits and imports. Model loads and refreshes name no one.

*Fix:* one security event log with who, what, outcome and source address, covering the list above.

### A-5. Backups

`backup-db.ps1` writes a plain `pg_dump` and copies the source files beside it. It covers the default database only, so
models made with New model have no backup. Nothing schedules it or copies it off the machine (OPS-6 is Planned).
Encryption is advised in the docs and done by nothing.

*Fix:* back up every database in `user_model`, encrypt the output, schedule it and keep a copy elsewhere.

### A-6. Database connections and credentials

- `deploy/azure/deploy.ps1` writes `SSL Mode=Require;Trust Server Certificate=true`, which encrypts without checking who
  is at the other end. The Kubernetes secret example sets no SSL mode at all.
- The app, its migration step and its admin commands share one credential, the table owner (on Azure, the server
  administrator). Code able to run SQL could `RESET ROLE` out of row security, as
  [security-design](history/security-design.md) says.

*Fix:* `SSL Mode=VerifyFull`; a separate runtime login without ownership, with `FORCE ROW LEVEL SECURITY`.

### A-7. Keys at rest

Data Protection keys, which sign session and anti-forgery cookies, are rows in `data_protection_key` with no encryption.
Anyone who reads the database or a backup can forge a sign-in. This is documented.

*Fix:* `ProtectKeysWithCertificate`, or a key vault.

### A-8. Sessions and API keys

- An `oidc` sign-in lasts a fixed 480 minutes with no idle timeout. That is within 800-63B-4's overall limits, but it
  recommends an inactivity limit of an hour at AAL2.
- Signing out clears the browser's cookie. A copy of the cookie stays valid until it expires.
- Removing a person at the provider takes effect only when their session ends (SEC-18).
- The `demo` sign-in has no password. It is for made-up data only (DEM-4).
- `api-key create` makes a key that never expires unless a number of days is given. A key works for every model.

*Fix:* an idle timeout, a default and a maximum key lifetime.

### A-9. No rate limiting

**Checked:** 60 requests with a bad API key all got `401`, with no slowing or lockout. Guessing a 256-bit key is not
practical, so the concern is load: search, uploads, page fetches and language model calls have no per-user limit.
Password attempts are the identity provider's job.

*Fix:* ASP.NET Core's rate limiter on `/api`, sign-in and uploads.

### A-10. Web hardening

- The content security policy has no `default-src` or `script-src` (SEC-11 says why).
- **Checked:** `AllowedHosts` is `*`, and a request with a made-up `Host` header was served.
- Session cookies are `Secure` only when the request is HTTPS (`SameAsRequest`).
- The image trusts forwarded headers, which is safe only if nothing can reach the app except through the proxy. The
  network policies allow any source on port 8080.
- HSTS is the framework's 30 days.

*Fix:* a script policy with nonces or hashes, `Secure` always outside Development, a host list per deployment, and a
network policy that names the ingress.

### A-11. Network boundaries

Network policies limit inbound traffic only. Page fetches and refresh calls check the address they connect to; a source
with `AllowInsecure`, and the grant directory, do not. `deploy/azure/main.bicep` leaves public network access on for
Postgres with the `0.0.0.0` rule, which admits any Azure service, including other customers', to try the password.

*Fix:* a private endpoint for the database and an egress policy.

### A-12. Supply chain

- GitHub Actions are pinned to tags, not commit hashes, including a third party's scanner.
- `.gitlab-ci.yml` uses `latest` for the Buildah and Trivy images. Container base images are pinned by tag only.
- There is no NuGet lock file and no automated update tool.
- The image is not signed and has no provenance record. An SBOM is made and kept 90 days.

*Fix:* pin by hash and digest, commit `packages.lock.json`, restore in locked mode, sign the image.

### A-13. Checking and responding

- Both pipelines report image vulnerabilities with exit code 0, so a critical one does not fail the build.
- No static security analysis or secret scanning is configured in the repository.
- There is no `SECURITY.md` or stated time to fix a reported flaw.
- No threat model covers the whole app; [security-design](history/security-design.md) covers labels and row security.

*Fix:* fail on critical findings that have a fix, add code and secret scanning, and write down how flaws are reported.

### A-14. Smaller items

- Attached files are not scanned for malware (SI-3). They are only ever served as downloads.
- The public address check does not refuse the NAT64 (`64:ff9b::/96`) or 6to4 (`2002::/16`) ranges, which on some
  networks reach private IPv4 addresses (SC-7).
- `nuget-packages/` holds 38 package binaries, and no NuGet configuration or build file refers to the folder (PS.1, SR-4).
- No retention period is set for history or change events (AU-11).
- No notice is shown before use (AC-8).
- Multi-factor sign-in is left to the provider; the app does not check that it happened (IA-2).

## What is in good order

| Area | What was found | Controls |
| --- | --- | --- |
| Row access | Postgres row security, nothing shown when the viewer is unknown, new tables closed to viewers until listed | AC-3, AC-4 |
| Field access | One field policy for masked values, with per-record overrides | AC-3 |
| Sign-in | Code flow with PKCE; bearer tokens checked for issuer, audience and expiry; sign-in with missing settings stops start-up | IA-2, IA-8 |
| API keys | 256-bit random secret, only a hash kept, constant-time comparison, revocable | IA-5, SC-13 |
| Input | Values passed to SQL as parameters; names put in SQL text are checked first, in the paths read | SI-10 |
| Web | Anti-forgery, local-only return addresses, CSV formula escaping, raw HTML off in rendered docs | SI-10, SC-23 |
| Outbound | Private addresses refused at connect time, no redirects on refresh calls, size and time limits | SC-7 |
| Containers | Non-root, read-only file system, all capabilities dropped | CM-7, AC-6 |
| Packages | **Checked:** no known vulnerable or deprecated packages in the app on 9 December 2026 | RA-5, PW.4 |
| Build and test | Warnings are errors, tests against real Postgres, tests that fail when history or row security is forgotten | SA-11, PW.8 |

The test project uses `xunit` 2, which NuGet marks as legacy.

## Test run

A Release build had no warnings. Of 1,677 tests, the first full run failed 39 and the second 11, with different tests and
database timeouts in those examined, while other test containers were running on the same machine. The 11 from the second
run passed when run again alone. No run of the whole suite passed in one go during this audit.

## Order of work

1. A-1 and A-4: make the audit record complete and tamper-resistant.
2. A-2 and A-3: close the defaults and add a write role.
3. A-5, A-6 and A-7: protect the data at rest and in transit.
4. A-9, A-10, A-12 and A-13: mostly configuration.

Before relying on this for compliance, decide which baseline applies and have the organisational controls assessed.
