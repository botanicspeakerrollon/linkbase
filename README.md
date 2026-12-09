# Linkbase

Load any connected data, such as people and projects, suppliers, a rail network or a climbing logbook, then explore it as a
graph and edit it, with no query language and no graph database. One ASP.NET Core app (Blazor Interactive Server) and
Postgres, with a database per model.

A model can be started from CSV files or a model file and edited in the app. Every change is kept in an audit trail. Records
can be watched and have files attached, other programs can read them over an HTTP API, and sign-in and row and field security
are there for deployments that turn them on.

It started as a climbing logbook, which is still its one model with code of its own. See
[models](docs/models.md) for the rest.

## Try the demo

Needs only Docker. No .NET SDK, no `.env`, no key:

```
docker compose -f docker-compose.demo.yml up --build
```

Open <http://localhost:8080>. A fresh Postgres starts, a setup step creates a database for each example model, applies the
migrations and loads the data (the demo climbing logbook, the example consultancy, a map of this code base and a large ArchiMate model of about 540,000 links, a few
minutes the first time), and then the app starts. The four models are in the switcher by the model's name. Running `up`
again keeps what's there, and `docker compose -f docker-compose.demo.yml down -v` deletes the demo's data. It's a project
of its own, so it never touches the database the Prerequisites below set up. Reading text with AI is off, as there's no key.
You can attach a file to any record (open the record, then **Attach a file** or `u`); it is kept in the demo's database.
The requirements specification is in the demo's rail, under Requirements, so you can read what the app is meant to do.
In the ArchiMate model, 60 application components have an `is_running` value that the app refreshes every minute from a pretend
monitoring service, and a `worst_open_finding` refreshed every five minutes from a pretend vulnerability scanner, both played
from files inside the app; see the **Refresh** page. The scanner is read by [code](docs/refresh-sources.md) rather than
settings. To make real HTTP calls to two small stand-in
servers instead, run `$env:APM_MODE="http"; docker compose -f docker-compose.demo.yml --profile apm up --build`.

## Prerequisites

- [.NET 10 SDK](https://dot.net) (the exact version is pinned in `global.json`)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) for the database and for the database tests (on Linux, Docker Engine with the Compose plugin)
- [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) (`pwsh`) for the scripts in `scripts/` and the Playwright browser install. It is cross-platform. On Windows, Windows PowerShell 5.1 also runs the scripts, but commands below use `pwsh`.

## First-time setup

```powershell
dotnet tool restore
./scripts/init-dev.ps1
```

`init-dev.ps1` creates a random database password in `.env` (git-ignored) and stores the matching
connection string in `src/Linkbase/appsettings.Development.local.json` (also git-ignored).

Reading text and the Ask box need a model provider. The app works without one; those features are just unavailable.
For Anthropic, add your API key to
[user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets):

```powershell
dotnet user-secrets set Anthropic:ApiKey "<your key>" --project src/Linkbase
```

To use an OpenAI-compatible server instead (including a local one), set the `Llm:*` keys; see [Configuration](#configuration).

## Everyday commands

New to the stack? See [learning](docs/learning.md). Before changing the schema, see [migrations](docs/migrations.md).

| Task | Command |
| --- | --- |
| Start the database | `docker compose up -d --wait` |
| Apply migrations to every model's database | `dotnet run --project src/Linkbase -- model migrate` |
| Run the app | `dotnet run --project src/Linkbase` (or `dotnet watch --project src/Linkbase`) |
| Run all tests (needs Docker and Chromium) | `dotnet test -c Release` |
| Run tests that don't need a browser | `dotnet test -c Release --filter "Category!=Browser"` |
| Run tests that don't need Docker | `dotnet test -c Release --filter "Category!=Database&Category!=Browser"` |
| Measure coverage | `dotnet test -c Release --settings coverage.runsettings --collect "Code Coverage;Format=Cobertura"` |
| Add a migration | `dotnet ef migrations add <Name> --project src/Linkbase --output-dir Data/Migrations` |
| Stop the database | `docker compose down` |
| Load a model file | `dotnet run --project src/Linkbase --launch-profile http -- model load <file> <model>` (see [models](docs/models.md)) |
| Create, migrate and fill every model that has a `Seed` | `dotnet run --project src/Linkbase --launch-profile http -- model setup` (see [models](docs/models.md#setting-up-the-example-models)) |
| Back up the database | `./scripts/backup-db.ps1` (see [operations](docs/operations.md) for restoring and rebuilding) |
| Look at the tables and query them | `docker exec -it -e PGOPTIONS="-c default_transaction_read_only=on" linkbase-db-1 psql -U linkbase -d linkbase` (read-only; see [Postgres](docs/postgres.md)) |

The app runs at <http://localhost:5173>. Its home page shows whether the database is reachable and
up to date. The user guide is in the app, under Guide in the rail (`/guide`), with a page of its own for each domain
(`/guide/climbing`), written for people using the app, not for people running it. A domain adds its page through
`IDomainModule.GuideHref`. What the app contains, feature by feature, is in the [reference](docs/reference.md). `docker compose down` keeps your data; adding `-v` deletes it.

### Tests

There are three kinds. Unit tests need nothing. Database tests, including those that render pages with bUnit, start
their own Postgres in Docker, so they never touch your data. Browser tests start the real app against that
same test database and drive it in Chromium. The tests install Chromium themselves the first time it's missing (this needs
network access, and on Linux root for the system libraries). To install it ahead of time, for a CI cache or an offline run,
use the script in the test output folder after a build:

```
pwsh -File tests/Linkbase.Tests/bin/Release/net10.0/playwright.ps1 install chromium
```

Without Docker, point the tests at any Postgres server whose user can create databases. Each run creates its own databases
there and drops them all at the end:

```powershell
$env:LINKBASE_TEST_CONNECTION = "Host=...;Database=postgres;Username=...;Password=..."
dotnet test -c Release
```

**CI** runs the same build and every test on GitHub Actions for each push to `main` and each pull request
(`.github/workflows/ci.yml`), on Ubuntu with the runner's Docker. Results are kept with each run for two weeks. The
performance and load tests are skipped there, as they are locally unless `LINKBASE_PERF_CONNECTION`, `LINKBASE_LOAD_MODELS` or `LINKBASE_CIRCUIT_URL` is set (see `scripts/load-test.ps1` and `scripts/circuit-load-test.ps1`).

Coverage measures the code we wrote, leaving out migrations and generated code. It uses Microsoft's collector rather
than coverlet, because Windows Smart App Control blocks the rewritten copy of `Linkbase.dll` that coverlet produces.

## Importing existing data

Migration jobs are console commands of the app, so they need no UI and are easy to re-run. They run
instead of the web app. Re-importing is safe: rows already imported are recognised and skipped.

Put the UKC export at `data/samples/import.csv`, the Mountain Project ticks at `data/samples/ticks.csv`, and your
corrections at `data/corrections.json`. All are git-ignored. `docs/history/import-mapping.md` describes the mapping.

| Task | Command |
| --- | --- |
| Import both files and derive trips | `dotnet run --project src/Linkbase --launch-profile http -- climbing import <model> all` |
| Import one file | `dotnet run --project src/Linkbase --launch-profile http -- climbing import <model> ukc [path]` (or `mp`) |
| Rebuild the logbook from the files alone | the same with `--fresh --same-database`, which empties the model's records first |

`<model>` is the model's key under `Models`, such as `climbing`, or `default` when none are configured. Trips follow from the
ascents, and each file is one import batch that can be undone.

## Reading text and web pages

**Import** → **Read text** finds records and links of the current model's types in an article or list. Paste the text, or
give it an address to fetch. Pasting is the more reliable option, and the right one for sites that block fetching or forbid
scraping. The model provider extracts the facts, and you review them before anything is written. An import can be undone
later.

Only facts and a brief summary are stored, never the page's own text. Extraction needs a model provider: `Anthropic:ApiKey`, or the `Llm:*` settings for an OpenAI-compatible server (see Configuration).

To try the whole flow without a key or any API cost, run the app with canned results, then paste the text of
`tests/Linkbase.Tests/Fixtures/web/crag-article.txt`:

```powershell
dotnet run --project src/Linkbase -- --Extraction:Fixture=tests/Linkbase.Tests/Fixtures/web/crag-article.extraction.json
```

## Running in a container

The `Dockerfile` builds the image a platform runs. It works with Docker, Podman, Buildah and Kaniko, and under OpenShift's
restricted policy: any user id, a read-only root filesystem with `/tmp` mounted, port 8080. Logs are JSON on stdout, the
probes are `/health/live` and `/health/ready`, and everything is configured by environment variable (see
[operations](docs/operations.md#configuration)).

```powershell
docker build -t linkbase .
docker run --rm -e ConnectionStrings__Linkbase="<connection string>" linkbase model migrate
docker run -p 8080:8080 -e ConnectionStrings__Linkbase="<connection string>" linkbase
```

Migrations are that separate step, never part of start-up. To run the image against the compose database, use the `app`
profile, which `docker compose up` leaves out:

```powershell
docker compose --profile app run --rm app model migrate
docker compose --profile app up -d --build
```

CI builds the image on every push, scans it with Trivy and keeps an SBOM. `.gitlab-ci.yml` does the same on a
self-hosted GitLab without Docker-in-Docker: tests against a `services: postgres` container, the image built with
Buildah and pushed to the project's registry, then scanned. See [deploy](deploy/README.md) for
Kubernetes, OpenShift, Argo CD and Azure.

## Graph explorer

The Explore page draws with Cytoscape.js and its fcose layout, which come with the app in `src/Linkbase/wwwroot/lib`,
each in a folder named with its version, beside its MIT licence. So Explore works offline and depends on no third party.

To update one, download the new version's file and licence from `https://cdn.jsdelivr.net/npm/<package>@<version>/`,
check the file against the SHA-256 that `https://data.jsdelivr.com/v1/packages/npm/<package>@<version>?structure=flat`
lists for it, put both in a new versioned folder, and change its path at the top of `src/Linkbase/wwwroot/js/graph.js`.
fcose needs layout-base and cose-base at the versions its own package names.

## Configuration

| Key | Purpose | Where |
| --- | --- | --- |
| `ConnectionStrings:Linkbase` | Postgres connection | `appsettings.Development.local.json` or environment variable |
| `Anthropic:ApiKey` | Reading text with AI (Anthropic provider) | user secrets or environment variable |
| `Anthropic:Model` | With the Anthropic provider: model for extraction | `appsettings.json` |
| `Llm:Provider` | `anthropic` (the default) or `openai`, which is any server that speaks the OpenAI chat completions format: OpenAI, Ollama, LM Studio, vLLM, OpenRouter and most gateways. Chooses who reads text and answers Ask | `appsettings.json` or environment variable |
| `Llm:BaseUrl` | With `openai`: the server's address, such as `http://localhost:11434/v1`. Defaults to `https://api.openai.com/v1` | `appsettings.json` or environment variable |
| `Llm:ApiKey` | With `openai`: the key, if the server wants one. Local servers usually don't | user secrets or environment variable |
| `Llm:Model` | With `openai`: the model name the server knows. Required | `appsettings.json` or environment variable |
| `Llm:MaxTokensField`, `Llm:Strict` | With `openai`: `max_tokens` for servers that reject `max_completion_tokens`, and `true` to ask the server to enforce the tool's schema | environment variable |
| `Api:Enabled` | Set to `false` to turn off the read-only HTTP API (`/api/v1/...`). Keys are made with `api-key create`; see [operations](docs/operations.md#http-api) | `appsettings.json` or environment variable |
| `Api:Scheme` | The authentication scheme the API requires, so another (such as OpenID Connect bearer tokens) can replace API keys | `appsettings.json` or environment variable |
| `Security:Identity` | Where the current user comes from: `configured` (the default), `oidc`, `principal` or `demo`. `oidc` signs people in through your identity provider; needs `Auth:Oidc:Authority` and `Auth:Oidc:ClientId` (and `Auth:Oidc:ClientSecret` for a confidential client). See [operations](docs/operations.md#sign-in-openid-connect) | `appsettings.json` or environment variable |
| `Auth:Admin:Claim`, `Auth:Admin:Values` | Who the administrators are, by a claim they hold. Only they may label records, import, change the model, make a new model and use the Refresh page. Unset, everyone is one, as in the demo. It says nothing about what anyone sees. See [administrators](docs/operations.md#administrators) | `appsettings.json` or environment variable |
| `Auth:Jwt:Audience` | Also accept the provider's bearer tokens on `/api`, beside API keys | `appsettings.json` or environment variable |
| `Auth:ClaimPaths` | Nested claims to read by path, such as `realm_access.roles` | `appsettings.json` or environment variable |
| `Extraction:Enabled` | Set to `false` to hide every import, and Explore's Ask box, that sends text to the model provider | `appsettings.json` or environment variable |
| `Ask:Fixture` | Canned answer to every question in Explore's Ask box, as a JSON pattern, instead of calling the API | environment variable |
| `Extraction:KeepWording` | Set to `true` to let Read text keep values up to 2,000 characters and copy the text's own wording. Off by default, and set for everyone, not per user | `appsettings.json` or environment variable |
| `Extraction:AllowPrivateAddresses` | Set to `true` to let Read text fetch pages on a private network. Off by default, so a web address can't reach the network the app runs in | `appsettings.json` or environment variable |
| `Hooks:<name>:*` | Change hooks told of each committed change; see [operations](docs/operations.md#change-hooks) | `appsettings.json` or environment variable |
| `Watch:Enabled` | Set to `false` to turn off watching and notifications | `appsettings.json` or environment variable |
| `Docs:Pages` | Repo documents to show inside the app, such as `requirements`. Off with none | `appsettings.json` or environment variable |
| `Models:<key>:*` | The models and their databases; see [models](docs/models.md#configuring-models) | `appsettings.json` or environment variable |
| `Time:Zone` | The zone times are shown in and days start in, as an IANA name such as `Europe/London`. Defaults to UTC. Stored times stay UTC, so changing it only changes what people see. An unknown name stops startup | `appsettings.json` or environment variable (`Time__Zone`) |
| `Extraction:Fixture` | Canned extraction from a file, instead of calling the API | `linkbase-fixture-extraction` launch config or environment variable |
| `Refresh:Enabled`, `Refresh:Sources:<name>:*` | Fields a model fetches from outside sources on a schedule: whether the runner is on, and each source's kind, requests, mode (`http` or `replay`), address, rate and key; see [refresh sources](docs/refresh-sources.md) and [operations](docs/operations.md#property-refresh) | `appsettings.json` or environment variable |
| `Upload:Url` and `Upload:*` | Attach a file to a record, kept in the database (`Upload:Store:Database`), sent to an address, or both, with an optional security label; see [operations](docs/operations.md#configuration). Or register your own destination with `services.AddFileDestination<T>()` | `appsettings.json` or environment variable |

Environment variables use a double underscore, for example `ConnectionStrings__Linkbase`. See
[operations](docs/operations.md#secrets) for how to list secrets, and how to get each one back if it's lost.

## Layout

```
Linkbase.sln
src/Linkbase/
  Components/   App shell, layout, and shared components
  Core/         Generic: the graph queries, Explore, models, record pages, CSV import, the read-only API and IDomainModule
  Data/         The one DbContext, entities and migrations
  Domains/      RegisteredDomains, and one folder per domain
    Climbing/
      Data/     Repositories and services
      Features/ One folder per feature: Logbook, Insights, Guide
      Import/   Parsers, corrections, trip rules and admin commands
tests/Linkbase.Tests/
data/samples/   Your export files (git-ignored)
docs/           Index in docs/README.md: the reference, requirements, architecture, models, schema, operations, performance and querying Postgres
  history/      Plans and designs from building it (security, audit trail, deployment, extensibility), kept for the record
models/         Model files and their CSVs, such as the example consultancy and the demo climbing logbook
deploy/         Kubernetes, OpenShift and Docker files for the image
scripts/        Local setup, backup, restore and recovery rehearsal
backups/        Database backups (git-ignored)
```

See [CLAUDE.md](CLAUDE.md) for the architecture rules.
