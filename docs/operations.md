# Operations

How to back up, restore and rebuild the database. Everything runs from the repo root with Docker running.

## What protects what

| Kept in | Holds | Backed up by |
| --- | --- | --- |
| Postgres (`linkbase_linkbase-data` Docker volume) | The default database: everything added or edited in the app, its history, saved views, watches, staged imports, files attached and kept in the database, API keys | `backup-db.ps1` |
| One Postgres database for each model made with **New model** (`model_<name>`, listed in the `user_model` table of the default database) | The records of that model | Nothing yet. `backup-db.ps1` covers the default database only, so dump these by hand with `pg_dump` |
| `data/samples/import.csv`, `ticks.csv`, `data/corrections.json` (git-ignored) | The source for a rebuild, and the only copy of the corrections | `backup-db.ps1` copies them |
| `.env`, `appsettings.Development.local.json` and user secrets (git-ignored) | Database password, API keys | Nothing. `init-dev.ps1` makes a new database password, and the Anthropic key has to be added again |
| Git | The code | The `origin` remote, for what has been pushed to it |
| `linkbase-samples` container | The example models' databases | Nothing. `model setup` and `model load` can make them again |

Everything is on one PC until a backup is copied off it.

## Backing up

```powershell
./scripts/backup-db.ps1
```

This writes `backups/<date-time>/`, holding `linkbase.dump` and the three source files. It only reads from the database, so
the app can stay running. `backups/` is git-ignored.

**A backup in `backups/` doesn't survive losing the PC.** Copy the folder somewhere else, such as private cloud storage or
an external drive. It holds your notes and partners' names, so keep it private. Nothing runs this on a schedule: back up
after adding a batch of ascents, and before anything risky such as a migration.

## Restoring

Stop the app, then:

```powershell
./scripts/restore-db.ps1 -Backup backups/<date-time>
```

It asks you to type `RESTORE`, backs up the current database first, and restores in one transaction, so a failed restore
changes nothing. If the app is newer than the backup, apply the newer migrations afterwards:

```powershell
dotnet run --project src/Linkbase -- model migrate
```

`model migrate` migrates every configured model, the default database first, so in development the `linkbase-samples`
container needs to be running for it to finish. A backup from before the [current migration](#migration-history) can't be brought up to date.

To restore on a new PC: install the prerequisites, run `dotnet tool restore` and `./scripts/init-dev.ps1`, run
`docker compose up -d --wait`, then restore. Copy the source files back to `data/samples/` and `data/corrections.json`.

## Rebuilding from the export files

Use this if there's no backup, or to start again from the source files. Stop the app. **The first command deletes the
database server's volume, including every database made with New model.** Take a backup first if there's anything in it
you want.

```powershell
docker compose down -v
docker compose up -d --wait
dotnet run --project src/Linkbase -- model migrate
dotnet run --project src/Linkbase -- climbing import climbing all --fresh --same-database
```

`climbing` is the model's key in `appsettings.Development.json`. `--fresh` loads the model file, which defines the types
the import writes into and empties the store; `--same-database` confirms that you mean to empty the climbing model's own
database. The import also needs `data/corrections.json`, and stops if it's missing. `docker compose down` without `-v`
only stops Postgres and keeps the data.

A rebuild brings back everything in the export files, and nothing else:

| Comes back | Lost |
| --- | --- |
| Ascents, routes, crags, areas, partners and refs from the two CSVs | Anything added or edited in the app, including committed text imports |
| Trips, rebuilt from the ascents and `data/corrections.json` | Saved views and watches |
| | Staged, failed and undone text imports |
| | History, attached files, API keys and changes made in the model editor |
| | Models made with New model |

Row ids can change, so a saved view from before a rebuild won't line up with the new rows. Prefer a restore when you have
a backup.

## Checking that recovery works

```powershell
./scripts/rehearse-recovery.ps1
```

This takes a fresh backup, or uses one you name with `-Backup`, then works in a throwaway container that it always removes.
It only reads from the real database.

1. It restores the backup. The counts of climbing records, external refs, saved views and import batches, and every
   ascent, must match the real database.
2. It rebuilds from the export files. The climbing records and every ascent must match, and it lists the counts of saved
   views and import batches, which a rebuild loses.

It exits non-zero if anything differs. Once ascents have been added or edited in the app, step 2 will report differences,
which is correct: they show what a rebuild would lose, and that only a backup keeps them.

Last run on 4 November 2026, against a logbook of a few thousand ascents: the restore took about 1 second and the rebuild
about 35 seconds, and both matched exactly. The schema has changed since, and the script was corrected on 4 December 2026
(it counted a removed table); it hasn't been run since that change.

The restore into the real database hasn't been run for real, on purpose. The rehearsal runs the same script against the
throwaway container, which skips the prompt and the safety backup.

## Configuration

Everything is set by environment variable in a container, or locally by `appsettings.Development.local.json` (git-ignored, for the main database), user secrets and `appsettings.Development.json`.
A `:` in a setting's name becomes `__` in a variable, so `ConnectionStrings:Linkbase` is `ConnectionStrings__Linkbase`.

| Variable | What it does | Default |
| --- | --- | --- |
| `ConnectionStrings__Linkbase` | The main database. A secret | None, so required |
| `Models__<key>__Name`, `__ConnectionString`, `__Domains__0`, `__Order` | The models in the switcher, as in [models](models.md#configuring-models) | One model on the main database |
| `ConnectionStrings__<name>` | Each other model's database. A secret if it has a password | None |
| `Anthropic__ApiKey` | Reading text with AI. A secret | None, so text can't be read |
| `Anthropic__Model` | The model that reads text and answers questions | In `appsettings.json` |
| `Llm__Provider`, `Llm__BaseUrl`, `Llm__Model`, `Llm__MaxTokensField`, `Llm__Strict` | Use an OpenAI-compatible server instead of Anthropic, as in the [README](../README.md#configuration) | `anthropic` |
| `Llm__ApiKey` | The key for that server, if it wants one. A secret | None, so no key is sent |
| `Extraction__Enabled` | `false` hides every import that sends text to the model provider, and Explore's Ask box | `true` |
| `Extraction__KeepWording` | `true` lets Read text keep values up to 2,000 characters and copy the text's own wording, instead of short facts and summaries. A company decision for the whole installation, not a user's choice; mind the copyright of the sources you read | `false` |
| `Extraction__AllowPrivateAddresses` | `true` lets Read text fetch pages from private network addresses. By default it refuses them, and cloud metadata addresses, so a web address can't be used to reach the network the app runs in | `false` |
| `Extraction__Fixture`, `Ask__Fixture` | A file of canned results instead of calling the API, for trying the flow with no key. Not for production | None |
| `Upload__Url` | Where the built-in HTTP destination posts a file (multipart: `file`, `meta`, and `label` when one is sent). Leave empty to register your own `IFileDestination` in code instead, with `services.AddFileDestination<T>()` | None |
| `Upload__Name`, `Upload__TokenName` | The destination's display name, and the NAME of the setting that holds its bearer token (`Upload__Token` unless changed). The token is a secret | `Upload` / `Upload:Token` |
| `Upload__LabelHeaders` | `false` stops the built-in destination adding `X-Linkbase-Label-*` headers (the label is still in the `label` part) | `true` |
| `Upload__SendLabel` | `false` hides the label choice and sends no label | `true` |
| `Upload__KeepLog` | `false` stops recording who attached what, where and with which label in `upload_log` for a file that only goes to a destination (a file kept in the database always has its line) | `true` |
| `Upload__Store__Database` | `true` keeps attached files in the database (`upload_content`), served from there. With a destination too, a person may choose both or only the database; with neither a destination nor this, files can't be attached | `false` |
| `Upload__MaxMegabytes` | Largest file that can be sent, 1 to 200 | `10` |
| `Security__DefaultLabels__<model key>__Fallback__Level`, `__Types__<type>__…`, `__Relationships__<name>__…` | The labels new records and links take on a model with security ([each setting](models.md#default-labels)). A wrong one stops writes to that model | None, so new records are open to everyone |
| `Refresh__Enabled` | `false` stops the background runner that refreshes fields from outside sources (INT-7). The Refresh page and `refresh` commands still work | `true` |
| `Refresh__Sources__<name>__Kind`, `__Settings__<key>` | How the source is talked to: `http-json`, or the id of a [source written in code](refresh-sources.md) such as `vulnerability-scanner`. `Settings` holds a code source's own settings, none of them secret | `http-json`, none |
| `Refresh__Sources__<name>__Requests__<request>__Path`, `__Method`, `__Body`, `__Value`, `__Map__<word>`, `__Min`, `__Max`, `__Pattern`, `__OneOf__0`, `__Require` | For `http-json`: how a request a model names is made, and how its answer is read ([each setting](refresh-sources.md#first-choice-http-json-no-code)) | `GET`, or `POST` with a body |
| `Refresh__Sources__<name>__Mode`, `__BaseUrl`, `__AllowInsecure`, `__PerSecond`, `__Concurrency` | A source a model's `refresh` names. `Mode` is `http` (ask `BaseUrl`, an http or https address with no query; plain http needs `AllowInsecure`) or `replay` (answer from a file, for demos). `PerSecond` caps how many records are asked about a second (a source written in code may make several calls for each), and `Concurrency` (1 to 100) how many wait for an answer at once | `http`, none, `false`, `2`, `4` |
| `Refresh__Sources__<name>__Auth__Scheme`, `__Name`, `__Secret` | How calls authenticate: `none`, `bearer`, `basic`, `header` or `query`, the header or parameter `Name`, and `Secret`, the NAME of the setting that holds the key (so `Refresh:Sources:<name>:Key`), not the key | `none` |
| `Refresh__Sources__<name>__Replay__File`, `__Speed` | For a `replay` source: a file of `at_seconds,path,body` rows, relative to the app, and how fast it plays (2 is twice as fast) | None, `1` |
| `Models__<key>__Home__Hide__0` | A home-page panel this model leaves out (`records`, `changes`, `imports`, `growth`) | None |
| `ASPNETCORE_ENVIRONMENT` | `Development` for plain-text logs and detailed errors | `Production` |
| `ASPNETCORE_HTTP_PORTS` | The port to listen on | `8080` in the image |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | Trust `X-Forwarded-Proto` and `-For` from the Route or ingress in front | `true` in the image |
| `HttpsRedirection` | Redirect HTTP to HTTPS. Off behind a proxy that ends TLS | `true`, `false` in the image |
| `Logging__Console__FormatterName` | `json` for one JSON object per line on stdout, or `simple` | `json`, `simple` in Development |
| `Logging__LogLevel__Default` | How much to log | `Information` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Send OpenTelemetry traces, metrics and logs to this collector, such as `http://otel-collector:4317`. Logs still go to stdout too | None, so nothing is sent. The Azure demo gets it from the Container Apps managed agent, which forwards traces and logs to Application Insights |
| `OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_RESOURCE_ATTRIBUTES` | The standard OpenTelemetry settings, such as `http/protobuf` or an API key header | gRPC, none |
| `OTEL_SERVICE_NAME` | The service name telemetry carries | `linkbase` |
| `Docs__Pages__0`, `Docs__Pages__1`, … | Repo documents to show in the app, by file name without `.md` (the demo sets `requirements`). Each gets a rail link and a page at `/docs/<name>`. Only listed names are read | None, so there is no docs page |
| `Docs__Path` | The folder holding those documents | `docs` beside the app (the image has the requirements there), else the repo's `docs` |
| `Api__Enabled` | `false` turns the [HTTP API](#http-api) off: no routes and no key checking | `true` |
| `Api__Scheme` | The authentication scheme the API requires. Register another (such as JwtBearer for OpenID Connect) in the deployment and name it here to replace API keys | `ApiKey` |
| `Security__Identity` | Where the current user comes from: `configured` (the user in `Security__User`), `oidc` (sign-in through an OpenID Connect provider: see [Sign-in](#sign-in-openid-connect)), `principal` (whoever ASP.NET Core authentication has signed in; the deployment adds the scheme) or `demo` (a click-to-sign-in page with no password, for made-up data only: see below) | `configured` |
| `Auth__Oidc__*`, `Auth__ClaimPaths`, `Auth__Admin__*`, `Auth__Jwt__*` | The sign-in settings, listed under [Sign-in](#sign-in-openid-connect) | None |
| `Time__Zone` | The app's one time zone, an IANA name such as `Europe/Zurich`. An unknown name stops start-up | `UTC` |
| `Hooks__<name>__Kind`, `__Models__0`, `__BatchSize` | [Change hooks](#change-hooks) | None |
| `Watch__Enabled` | `false` turns off the built-in hook that writes watch notifications | `true` |
| `Security__User` | With `configured` identity, who the app treats as signed in. Must be a user in the model file's `security.users`, or hold grants from a directory | None, so a model with row security on shows nothing |
| `Security__UserClaim` | With `principal` identity, the claim holding the user's id, such as `preferred_username` or `employee_id` | The first of `preferred_username`, name, `name`, name identifier and `sub` |

### Row security and the database

Turning row security on (`model security on`) creates a `linkbase_app` role in the database's cluster, with no login, and
grants it to the connecting user. The app runs each viewer's queries as that role (`SET ROLE`), which the policies bind;
the connecting user owns the tables, bypasses the policies, and so does `pg_dump`. Back up and restore as the owner, never
as `linkbase_app`. The role is given only the tables the app lists for it (`RowSecurity.Tables`), so a table added by an
upgrade is closed until it is listed. `model migrate` and `model setup` re-apply the grants and policies to a model that has
row security on; run one of them after upgrading. Roles belong to the cluster, so a restore into a new server needs `model security on` again (or the
`create role`), and `model security off` leaves the role in place. Backups hold every record whatever its label, so encrypt them.

The keys that sign the app's cookies and anti-forgery tokens are in the default model's database, in `data_protection_key`,
so restarts don't sign anyone out and every pod shares them. They're stored unencrypted, so treat database access as
access to them; encrypting them with a certificate given to every pod is possible later.

`Security__Identity=demo` (set in `appsettings.Demo.json`, used by `docker-compose.demo.yml`) shows row security to colleagues:
open `/signin`, pick a person, and compare what each sees. It has **no password**, so anyone who reaches the host can be
anyone. When hosting it, put the host behind its own sign-in (Entra "require authentication") or an IP allowlist, and load
only made-up data. [deploy/azure](../deploy/azure/README.md) does this on Azure with an IP allowlist. The consultancy model sets `Models__consultancy__RowSecurity=true`
(`"RowSecurity": true` in its entry under `Models`), so `model setup` turns row security on after loading it. For real
people use `oidc` ([Sign-in](#sign-in-openid-connect)), or `principal` with a scheme the deployment registers itself, in
which case the app runs authentication middleware for it. In the default `configured` mode nobody signs in, and
outside Development the app logs a warning saying so: keep it behind something that decides who may open it.

Responses carry `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` and a
Content-Security-Policy that only forbids framing, a changed base address, plugins and forms posting elsewhere. Add a
host allowlist (`AllowedHosts`) for the hostnames you serve, since the image ships with `*`. A deployment that makes outbound calls
should also have an egress policy: the app's own check only covers page fetches.

The app writes logs only to stdout, and files only to `/tmp`. It runs at the root of its host, so give it its own hostname
rather than a path such as `/linkbase`.

| Endpoint | Says | Use it for |
| --- | --- | --- |
| `/health/live` | The process is up. Checks nothing else | Liveness probe |
| `/health/ready` | Every model's database is reachable and migrated | Readiness and startup probes |

## HTTP API

The read-only API (`/api/v1/{model}/...`, see [reference](reference.md#16a-http-api)) needs a key per caller. Keys are in the
default model's database (`api_key`).

```bash
dotnet run --project src/Linkbase -- api-key create <user> <name> [days]
dotnet run --project src/Linkbase -- api-key list
dotnet run --project src/Linkbase -- api-key revoke <key id>
```

- The key is printed once, and only a SHA-256 of its secret is stored, so a lost key can't be recovered: make another. Treat a
  key like a password. It reads as `<user>`, which must be an id the model's security grants know, or it sees nothing.
- To rotate: create a new key, switch the caller to it, then revoke the old one.
- Keys are not configuration secrets, so they have no row in the table below. They are in the database, and so in backups.
- Serve the API over HTTPS only, because a bearer token is sent with every call.
- To accept the identity provider's own bearer tokens as well, set `Auth__Jwt__Audience` (see [Sign-in](#sign-in-openid-connect)):
  a token that isn't shaped like an API key (`lbk_...`) is checked as a JWT, and keys keep working at the same address.
- To use another sign-in instead, register its authentication scheme (for example JwtBearer) and set
  `Api__Scheme` to its name. The endpoints, row security and the user mapping (`Security__UserClaim`) are unchanged. A
  deployment that registers its own `ICurrentUserAccessor` replaces the one that maps an API caller to a user, so it must
  read `HttpContext.User` for `/api` requests itself (`CurrentUser.FromPrincipal` does the mapping).

## Sign-in (OpenID Connect)

Set `Security__Identity=oidc` and the app signs people in through your identity provider (Entra ID, Okta, Keycloak, Auth0,
Google Workspace, or anything that publishes `/.well-known/openid-configuration`). Only two settings are required.

| Key | Meaning |
| --- | --- |
| `Auth:Oidc:Authority` | The provider's issuer address. The app reads the rest from `<authority>/.well-known/openid-configuration` |
| `Auth:Oidc:ClientId` | The client (application) id registered with the provider |
| `Auth:Oidc:ClientSecret` | Optional. Leave it out for a public client (PKCE is always used); set it if the provider issued a secret. A secret, see below |
| `Auth:Oidc:Scopes` | Extra scopes beyond `openid` and `profile`, as a list or comma separated, such as `groups` or `roles` |
| `Auth:Oidc:UserInfo` | `true` also reads the provider's UserInfo endpoint for claims that aren't in the ID token |
| `Auth:Oidc:SessionMinutes` | How long a sign-in lasts (480). A fixed length, not extended by use |
| `Auth:Oidc:RequireHttpsMetadata` | `false` only for a provider on plain http in development |
| `Auth:ClaimPaths` | Nested claims to read by path, such as `realm_access.roles`; each becomes a claim named by the path |
| `Auth:Admin:Claim`, `Auth:Admin:Values` | Who the administrators are: people holding one of the values in that claim. Unset, everyone is. See [Administrators](#administrators) for what that covers |
| `Auth:Jwt:Audience` (`Auth:Jwt:Authority`) | Also accept the provider's bearer tokens on `/api`, beside API keys. Authority defaults to `Auth:Oidc:Authority` |
| `Auth:Jwt:RequireHttpsMetadata` | As `Auth:Oidc:RequireHttpsMetadata`, for the tokens; it follows that setting if left out |

Register the redirect address `https://<your host>/signin-oidc` (and `https://<your host>/signout-callback-oidc` where the
provider asks for a sign-out address) with the provider. Then each model's `claims` grant sources (see
[models](models.md#security)) turn the provider's claims into what people may see, and `/account` shows what the sign-in
sent and what each model makes of it, which is the first place to look when someone sees less than expected.

Worked examples (not tried against live tenants; the Dex provider is the one the tests run against):

- **Entra ID.** Register a web app; redirect `https://<host>/signin-oidc`. `Authority` is
  `https://login.microsoftonline.com/<tenant id>/v2.0`. In the app's Token configuration add the *groups* claim; it carries
  group object ids, so a model's `map` names those ids. A person in more than 200 groups gets no `groups` claim, only a
  pointer to Graph, which this app does not follow: use app roles (claim `roles`) instead, or a custom grant provider.
- **Okta.** Create an OIDC web app; `Authority` is `https://<org>.okta.com/oauth2/default` (or your authorization server). Add
  a *groups* claim to the ID token with a filter, and the scope `groups`.
- **Keycloak.** Create a client with the realm's `Authority` `https://<host>/realms/<realm>`. Add a *Group Membership* mapper
  to the ID token (claim `groups`), or use `Auth:ClaimPaths` = `realm_access.roles` for realm roles.

Things to know:

- **Revocation is not immediate.** The app doesn't ask the provider again once someone is signed in. Removing a person at the
  provider takes effect when their app sign-in ends: within `SessionMinutes` for a new request, and an open page notices
  within about a minute of that end. To cut someone off sooner, lower `SessionMinutes`.
- **Saved views are per person.** Views saved before sign-in was turned on are in the shared list (user id empty), which only someone
  with no identified user sees. To give them to a person: `UPDATE saved_view SET user_id = '<their id>' WHERE user_id = '';` in that
  model's database (the id is the one `/account` shows).
- Only the ID token is kept in the cookie, to keep it small. Group changes at the provider show up at the next sign-in.
- **Behind a proxy that ends TLS**, the app must see the original scheme (`X-Forwarded-Proto`), or the redirect address it
  sends the provider is `http` and the provider refuses it.
- A provider with no end-session endpoint (Dex) can only end this app's sign-in; "Sign out" then signs in again if the
  provider still remembers the person.
- The sign-in itself gets only the identity: bearer tokens on `/api` are checked for issuer, audience and expiry, and the
  user and claims are read from them the same way.

## Administrators

Some work is for administrators only. Who they are is set by two settings, read from whatever the sign-in sent:

| Setting | Means |
| --- | --- |
| `Auth:Admin:Claim` | The claim to look at, such as `groups`, `roles`, or `realm_access.roles` with `Auth:ClaimPaths` |
| `Auth:Admin:Values` | The values of that claim that make someone an administrator, as a list or comma separated |

**With no claim set, everyone is an administrator.** That is the default: with `Auth:Admin:Claim` unset or blank, everyone
who can open the app may do all of the work below. The demo (`appsettings.Demo.json`) sets no claim, so each of its example
users can label, import and change the models. With a claim set, someone holding none of its values is not an administrator,
a claim with no values makes nobody one, and someone who isn't signed in never is. `/account` says whether you are one.

Only an administrator may:

| Work | Where in the app | Refused by |
| --- | --- | --- |
| Label records, one at a time or several from a list | A record's page, a list | `LabelRepository` |
| Import: read text, stage, commit, discard and undo a CSV or text import | Import (`/import`, `/import-csv`) | `CsvImportService`, `ImportStagingService` |
| Change the model: add, change, rename or delete a type, field, relationship, link value or hierarchy | Model (`/model`) | `ModelEditor` |
| Make a new model, and take away one whose first import failed | New model (`/new-model`, and the model switcher) | `ModelCreator` |
| Open the Refresh page and use Refresh now | Refresh (`/refresh`) | `RefreshRepository` |

Each is refused by the service that does the work, whatever the page shows, with "Only an administrator can do that". The
rail also hides Import, New model and Refresh from anyone else, and the Model page shows them the model without its buttons.

Everything else is open to everyone, within what row security lets them see: reading the model and its Security tab, adding,
editing and deleting records and links, Cleanup, reverting a change in History, saved views and watches. Being an
administrator says what someone may do, never what they may see: an administrator sees no more than their own grants allow
([models](models.md#security)). The command line (`model load`, `model migrate`, `api-key create` and the rest) runs as the
database owner and doesn't ask, so whoever can run it is in effect an administrator.

## Change hooks

A hook is told of each committed change (a change event: what changed, by id, never the values). Hooks are named under `Hooks` in
configuration, and none are on by default. The only kind so far is `console`, which writes one line of JSON per event to
standard output, where the log collector picks it up:

```json
"Hooks": { "audit-log": { "Kind": "console", "Models": ["default"], "BatchSize": 100 } }
```

- `Models` lists the models the hook hears of (none means all). `BatchSize` is how many events it is given at once (1 to 1,000).
  An unknown kind or model stops the app at start-up, with the reason.
- Each hook keeps its place in `hook_position`.
- **Attaching files** (INT-6) is not a hook: a person attaches a file from the record's own page (**Attach a file**, key `u`). Where it is kept is a deployment choice: in a registered destination (`Upload:Url` or code), in the database (`Upload:Store:Database`), in both, or neither, which turns the feature off. A record's Attachments list is read from `upload_log`, so a destination-only file needs `Upload:KeepLog`. A file can be downloaded if it is in the database, or its destination returned a reference and implements `FetchAsync` (the HTTP one does, from the server of `Upload:Url` only). Downloads (`/uploads/{model}/{id}`) check the record and the file's label for the signed-in person. Database-kept files grow the database and its backups; `Upload:MaxMegabytes` limits each.
- **Watching** (INT-5) rides the same dispatcher with a built-in hook named `watch`, which runs without being configured and
  writes the notifications people see on `/notifications`. `Watch:Enabled=false` turns it off; `watch` can't be used as the name
  of a configured hook. A second kind, `watch-console`, is the example for sending the same news elsewhere: it writes one
  line per watcher and change (`[tell-people] notify sam.partner about person:z1 in m: update node (title) [event 12]`) to
  standard output. Copy it to send mail or chat; it is configured like any hook:
  `"Hooks": { "tell-people": { "Kind": "watch-console", "Models": ["consultancy"] } }`.
- A new hook starts at the newest event. Events are delivered at least once and in order, so a receiver should drop repeats by the
  event id. A hook that fails is given the same events again at the next 5 second pass, and never skips one on its own.
- Every instance runs the dispatcher, and a lock means only one serves a hook at a time. The hook is called while a database
  transaction is open, so a slow hook holds a connection.
- A hook hears of every change in its models, including records some viewers can't see, as a database replica would. Treat it as
  trusted.
- Not built yet: an HTTP hook, back-off, a command to show or move a hook's position, and clearing old events.

## Property refresh

A model file can make a field refresh from an outside source on a schedule ([models](models.md#refreshing-a-field-from-a-source)).
The runner is a background service in the app: every 30 seconds it takes the records that are due, asks the source, and
writes changed values through the audit trail. The Refresh page (`/refresh`) and the `refresh status|run|test` commands show and drive it.

- **A source is configuration, not the model file.** Set `Refresh:Sources:<name>` as in the table above: where it is, how to sign
  in and how its requests are made ([refresh sources](refresh-sources.md)). Settings are read when the app starts. A model that
  names a source that isn't configured, or one with a bad address or without the request named, is not refused at load: the page and `refresh status` warn,
  the runner logs a warning each pass, and that field's records are skipped. Check `refresh status` after changing any of it.
- **One host, one budget.** Calls go only to the source's `BaseUrl`; a request path can't change the host. A scheduled pass
  asks about at most `PerSecond` x 30 records of a field. Two refreshed fields on one source each get that budget; the shared per-host budget is not built.
- **Speed.** The most a source is asked is the lower of `PerSecond` and `Concurrency` divided by how long it takes to answer: 4
  calls at once to a source that answers in half a second is 8 a second, however high `PerSecond` is. Both limits are per
  instance, so two instances can together make twice as many calls. A slow source also delays the sources after it in the same
  pass.
- **Refresh now** asks every record of a field in the background, for administrators only (`Auth:Admin`). It stops if the app
  restarts, and what it hadn't reached is asked on its own schedule.
- **Failures.** A temporary failure (a timeout, a 429 or 5xx) backs the record off by its `every` doubled for each failure, up to a
  day, and honours `Retry-After`. A permanent one (a 404, an answer that doesn't match) keeps the record's slot. When 20 or more
  records of a field fail permanently with the same detail and none has succeeded, **every record of that field is blocked**, not
  only those on one host, so a wrong path or a revoked key doesn't hammer the source. Changing the definition in the model file
  and reloading, or the source's request in configuration and restarting, starts them again.
- **More than one instance** is fine: rows are claimed with `FOR UPDATE SKIP LOCKED` and a lease (two minutes plus the time the
  batch could take), and the call is made outside any transaction. A Refresh now or `refresh run` takes records whether due or
  not, so it can ask about one that another instance (or the app, for the command) is asking about at that moment.
- **Tables.** State is kept in `refresh_state` and `refresh_definition_state`. The
  runner makes a record's row the first time it sees it. They are in the backup like any table.
- **Secrets.** A source's key is a secret; see the table below.

## Secrets

Secret values are never in the repo, and backups don't include them. This is the record of which ones exist and how to get
each one back.

| Key | What it's for | Needed when | If you lose it |
| --- | --- | --- | --- |
| `ConnectionStrings:Linkbase` | The app's connection to Postgres | Always | Run `./scripts/init-dev.ps1`, which rebuilds it from the password in `.env` |
| `Anthropic:ApiKey` | Reading text with AI | Only for reading text | Create a new key in the Anthropic Console, because existing keys can't be viewed again |
| `Upload:Token` (or the setting `Upload:TokenName` names) | Bearer token the built-in HTTP destination sends | Only if the destination wants one | Ask the destination's owner for a new one |
| `Llm:ApiKey` | Reading text through an OpenAI-compatible server | Only with `Llm:Provider` set to `openai`, and only if that server wants a key | Create a new key with that provider |
| `Auth:Oidc:ClientSecret` | The client secret the identity provider issued, for sign-in | Only with `Security:Identity` set to `oidc` and a confidential client | Create a new secret at the identity provider |
| `Refresh:Sources:<name>:Key` (or the setting `Auth:Secret` names) | The key the runner sends to that refresh source | Only for a source whose `Auth:Scheme` isn't `none`. The ArchiMate demo's `apm` source uses a fixed made-up `demo-only`, set in `docker-compose.demo.yml` and `deploy/kustomize/overlays/openshift-demo`, as does its `scanner` source's `Refresh:Sources:scanner:ClientSecret` | Ask the source's owner for a new one |
| The setting a model's `tokenSetting` names, such as `Security:DirectoryToken` | A bearer token for the directory that holds people's security grants | Only for a security part whose source is `api` | Ask the directory's owner for a new one |

`POSTGRES_PASSWORD` in `.env` is the other secret. It sets the password when the database volume is first created.

The Azure demo keeps its secrets in a Key Vault instead, by these names: `anthropic-api-key`, `postgres-password` and the
four `cs-*` connection strings. `deploy/azure/deploy.ps1` writes them, and `-ReplaceAnthropicKey` changes the Anthropic one.

To see which secrets are set, without printing their values:

```powershell
dotnet user-secrets list --project src/Linkbase | ForEach-Object { $_ -replace ' = .*$', '' }
```

To set or remove one:

```powershell
dotnet user-secrets set Anthropic:ApiKey "<your key>" --project src/Linkbase
dotnet user-secrets remove Anthropic:ApiKey --project src/Linkbase
```

Plain `dotnet user-secrets list` prints the values, so don't paste its output anywhere.

Things worth knowing:

- **Where they live:** `%APPDATA%\Microsoft\UserSecrets\b25134c3-dbf8-4dda-adbb-c5b225737b25\secrets.json`, in plain text,
  outside the repo. The id comes from `src/Linkbase/Linkbase.csproj` and isn't itself secret.
- **Per Windows account:** a program running under another profile sees a different, possibly empty, store. That's what
  "The ConnectionString property has not been initialized" means.
- **`.env` and an existing volume:** Postgres only reads the password when the volume is first created. If `.env` is lost
  while the volume is kept, a new password won't match and connections will fail. Restore `.env`, or back up from inside
  the container (`backup-db.ps1` doesn't need the password), then recreate the volume and restore.
- **Development only:** ASP.NET Core only loads user secrets, and the app only loads `appsettings.Development.local.json`, in the Development environment. Anywhere else, set environment
  variables such as `ConnectionStrings__Linkbase` and `Anthropic__ApiKey`.
- **Keeping them safe:** keep the Anthropic key and `.env` password in a password manager. Don't put them with the backups.

## From before the rename

On 7 November 2026 the app was renamed from Logbook to Linkbase, and the database moved with it: backed up, restored into
the new `linkbase-db-1` container with a `linkbase` database and user, and checked table by table. The old container, its
volume and the old `ConnectionStrings:Logbook` secret have since been removed. The backup taken just before the move is
`backups/20261107-143137`, and `restore-db.ps1` still reads backups from before the rename, which hold `logbook.dump`.

The sample container was renamed in place to `linkbase-samples`, with its role renamed to `linkbase` and `example` to
`consultancy`. An unused 7 GB copy of the Swiss data from before models had their own databases was dropped.

## Still to do

- Choose where backups are copied to, and consider scheduling them.

## Migration history

`20261208000000_InitialCreate` creates the whole schema, and the migrations after it change it in place. The ones before
it were removed without an upgrade path. A database made before it fails to migrate with "already exists" and is left as it was, so drop it
and set it up again. That goes for a backup taken from such a database too.
