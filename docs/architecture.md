# Where things live

A map of the code for anyone about to add a feature, a domain or a security rule. Rules for writing code are in `CLAUDE.md`;
what a model is, is in [models](models.md).

## Containers

The C4 level 2 view. Each box outside the boundary is the general form of an interface; its amber panel says what the demo
puts there. "Compose" is `docker-compose.demo.yml` and "Azure" is [deploy/azure](../deploy/azure/README.md).

![Linkbase container diagram (C4 level 2): the web application, admin commands and databases, with every external interface and its demo footprint](diagrams/c4-containers.svg)

Postgres is the only thing outside the app's own image that it needs. The background services run inside the web
application, so they aren't containers of their own. Each interface is set up by these, described in
[operations](operations.md#configuration):

| Interface | Direction | Set up by |
| --- | --- | --- |
| API consumer | In | `Api:Enabled`, `Api:Scheme`, the `api-key` commands, `Auth:Jwt:*` |
| Identity provider | In | `Security:Identity`, `Auth:Oidc:*` |
| Grant directory | Out | A security part's `source` in the model file ([models](models.md#security)) |
| Ingress and platform | In | Environment variables, `/health/*` ([deploy](../deploy/README.md)) |
| Language model | Out | `Llm:*`, `Anthropic:*`, `Extraction:Enabled` |
| Web pages | Out | `Extraction:Enabled`, `Extraction:AllowPrivateAddresses` |
| Refresh source | Out | `Refresh:Sources:<name>`, and `refresh` on a field in the model file; [refresh sources](refresh-sources.md) |
| File destination | Out | `Upload:*`, or `AddFileDestination<T>()` |
| Telemetry collector | Out | `OTEL_EXPORTER_OTLP_*` |
| Log collector | Out | Standard output; `Hooks` for change events |
| Source files | In | The Import and New model pages, `model load`, and the climbing import commands |

The diagram is a hand-maintained SVG. Update it, and this table, when an interface or a demo stand-in changes.

## Layout

```
src/Linkbase/
  Program.cs            The pipeline, health probes and command-line commands
  Startup.cs            The services (AddLinkbaseSecurity, AddLinkbaseCore, AddLinkbaseLlm, AddLinkbaseApi), the security headers and the /model/{key} switch
  Components/           App shell and layout (MainLayout, theme, Quick-find, hotkeys help) and the guide's frame (Guide/)
  Core/                 Generic. Knows no domain
    Api/                The read-only HTTP API (`/api/v1/{model}/search` and `/records/{type}/{key}`): ApiEndpoints, API keys (ApiKeys, ApiKeyAuthentication) and the `api-key` commands
    Models/             ModelCatalog (configured and app-made models), ModelCreator and NewModelPage (a new model with its own database), CurrentModel (this circuit's model), ModelFile, ModelLoader
    Graph/              GraphRepository (behind IGraphRepository) and GraphPattern: the graph_nodes / graph_edges views and pattern search
    Explore/            The Explore page (CanvasGraph holds the nodes on the canvas, AsOfState the chosen day and PatternPaging how far through a search it has got), pattern search bar, Ask box, table, export, label styles (GraphStyles, injected, looks them up from the registered domains)
    Ask/                Plain-English questions: the compiler, PatternChecker (checks the answer), QuestionService
    Records/            Generated list, record and edit pages, RecordRepository (behind IRecordRepository: writes, with the reads in RecordReader, derived records in DerivedRecordWriter, merging in RecordMerger and the hierarchy checks in RecordHierarchy), RecordHooks, ExternalRefRepository
    History/            ChangeRecorder (writes the audit trail and the `change_event` outbox row, in the change's transaction), HistoryRepository (reads it), ChangeReverter
    Hooks/              Change hooks: IChangeHook, ChangeHookKinds (the kinds the app knows, `console`, and `watch-console` as the example for telling people), WatchChangeHook (the built-in `watch` hook that writes people's notifications; `Core/Watching` holds WatchRepository, the notifications page and the rail count), ChangeDispatcher (hands events to hooks, each with its own position) and the background service that runs it
    Views/              Saved views and the state a page keeps in its address (ViewState)
    Paths/, Timeline/   Find a path, Trace (TraceRepository), and the timeline page
    Cleanup/, Home/     The cleanup page, and what the home page reads
    Import/             The Import page: one tab for each way in
    CsvImport/          CSV upload and column mapping, and what New model starts from
    Extraction/         Reading text with AI: the model call, the validator, matching to existing records
    Staging/            Stage, review, commit and undo for any import (ImportStagingService)
    Security/           Who is asking, row and field security, labels, sign-in (Oidc/) and the Account page
    Refresh/            Fields fetched from outside sources on a schedule (INT-7): ModelRefresh (the model file's `refresh`), PropertyRefreshRunner (claims due rows from `refresh_state`, asks, writes changes through ChangeRecorder), PropertyRefreshService (the background tick), RefreshSources and transports (http, replay), source kinds (`http-json`, and the worked example in `Examples/`), RefreshRepository, the Refresh page and the `refresh` commands
    Upload/             Attaching files to records, and the IFileDestination they can be sent to
    Llm/                The language-model providers behind Read text and Ask (Anthropic, or any OpenAI-compatible server)
    Time/               The one place the app's time zone is decided (AppTime)
    Docs/               Shows chosen repo documents inside the app (`Docs:Pages`)
    Telemetry.cs        OpenTelemetry export, off unless OTEL_EXPORTER_OTLP_ENDPOINT is set
    IDomainModule.cs    What a domain plugs in
  Data/                 The one LinkbaseDbContext, entities, enums, and the migrations ([schema](schema.md) lists them)
  Domains/Climbing/     Everything climbing-specific
    ClimbingDomain.cs   The IDomainModule: nav items, label styles, import sources, services, command-line commands
    ClimbingEnums.cs    Climbing's vocabularies: area kinds, grade systems, disciplines, styles, date precision
    Data/               ClimbingRecordHook, GradeRanking, trips (TripBuilder, GenericTripService), LogbookRepository,
                        InsightsRepository
    Import/             UKC and Mountain Project parsers and their sources (ClimbingSources), corrections, GenericAscentImportService and its commands
    Features/           Pages: Logbook, Insights, and the climbing guide
  wwwroot/js/           graph.js (draws the graph and reports clicks), hotkeys.js, download.js
models/                 Model files (JSON plus CSV): climbing, climbing-demo, consultancy, swiss-rail, linkbase-code, archimate and financial-demo
tests/Linkbase.Tests/   One project: unit, Postgres (Testcontainers), bUnit page and Playwright browser tests
```

## How a request reaches data

1. A page or component injects a repository or service. Components never touch a `DbContext`.
2. The repository asks `IDbContextFactory<LinkbaseDbContext>` for a short-lived context. In the app that factory is
   `ModelDbContextFactory`, which opens the database of the model the circuit is on (`CurrentModel`).
3. Reads project to DTO records; writes go through `RecordRepository` or a service, inside one transaction.
4. Writes through `RecordRepository` run the model's domain hooks (`RecordHooks`) and keep `link_definition.links` in step.
5. Every write path calls `ChangeRecorder` in the same transaction, which writes the audit trail (when the model keeps history) and
   a `change_event` row (always) naming what changed but holding no values. The events are the outbox for change hooks;
   `ChangeRecorderCoverageTests` fails when a write path forgets it. A background dispatcher (`Core/Hooks`) hands the events to the
   hooks named under `Hooks` in configuration, after commit ([operations](operations.md#change-hooks), INT-2).

Over HTTP the path differs only at the start: `/api/v1/{model}/...` authenticates with the scheme `Api:Scheme` names, selects the
model from the route, and then uses the same repositories as the pages, so row and field security apply as that caller.

The one exception is a scoped `LinkbaseDbContext` registered in `Startup.cs` for Data Protection's key store only.

## Extension points

| To add | Do this |
| --- | --- |
| A new model with no code | A model file under `models/`, loaded with `model load` ([models](models.md)) |
| Behaviour for some types | An `IRecordHook` in a domain: it sets fields people can't edit (`BeforeSave`), derives records and links when others change (`AfterChangeAsync`), and helps Read text with `ExtractionNotes` and `CheckExtracted` ([models](models.md)) |
| Tell another system about changes | An `IChangeHook`: a class that takes batches of change events, a `ChangeHookKind` that makes it from settings, and one line in `ChangeHookKinds.All`. `ConsoleChangeHook` is the example; an HTTP or bus hook is planned ([change-hooks-plan](history/change-hooks-plan.md)) |
| Let another program read the data | The read API (`Core/Api`). To change how callers sign in, register an authentication scheme and name it in `Api:Scheme` ([operations](operations.md#http-api)) |
| A domain | A folder under `Domains/`, an `IDomainModule`, and an entry in `RegisteredDomains`; models opt in with `Domains` in their configuration |
| Pages for a domain | `Domains/<Domain>/Features/<Feature>/`, listed in the module's `NavItems` |
| Somewhere to send attached files | An `IFileDestination`, registered with `services.AddFileDestination<T>()` ([operations](operations.md#configuration)) |
| Another language-model provider | An `ILlmToolClient` and an entry in `LlmProvider` ([models](models.md#adding-a-language-model-provider)) |
| A new importer | Work out records and links, then stage them with `ImportStagingService` so review, commit and undo come free |
| A new table or column | Change the entities and add a migration ([migrations](migrations.md)); add a view to the migration's SQL if the graph needs it. List a new table in `RowSecurity.Tables`, and read a new value through `FieldPolicy` |

## Where access control lives

Built, and off unless a model turns it on (`model security on`). The design is in [security-design](history/security-design.md);
what a model file says is in [models](models.md#security). Where each piece is:

- **Who is asking.** `ICurrentUserAccessor` (`Core/Security/CurrentUser.cs`) gives the user, from `Security:Identity`:
  `configured`, `oidc` (sign-in through an
  OpenID Connect provider), `principal` (whoever ASP.NET Core authentication signed in) or `demo`. `DirectoryViewerResolver` turns that
  user into a `Viewer` using the grant sources the model names (its `users` table, a directory API, claims or a custom
  provider). With no identity a viewer holds nothing and sees nothing of a model that uses levels. Over HTTP,
  `/api/v1/...` (`Core/Api`) takes the user from the scheme `Api:Scheme` names (API keys by default) through
  `ApiUserAccessor`, so the API reads as its caller under the same row and field security. See [api-plan](history/api-plan.md).
- **Rows.** Postgres row-level security does it (`RowSecurity.cs`). `ModelDbContextFactory` gives every context a
  `ViewerConnectionInterceptor`, which tells the database the viewer each time a connection opens, so raw SQL, the graph views
  and free-text search are covered as well as LINQ. A model with security off pays nothing.
- **Values.** Row security can't mask one field of a visible record, so `FieldPolicy` does it in code: a hidden value shows
  as a mask and can't be filtered, sorted or searched on. Every reader of values has to ask it, which is why a new read joins
  `RestrictedViewerTests`. `PropertyLabelSql` covers the per-record locks in SQL.
- **Other tables.** History, imports, refresh state, notifications and counts hold copies of, or facts about, records.
  `RowSecurity.Tables` says how each table is protected: by a policy, by code, or not given to viewers at all.
- **Labels.** `LabelRepository` changes them, in bulk or one at a time, as one history change set. `LoaderLabels` reads them
  from the model file and CSVs, and `DefaultLabels` the installation's defaults.
- **One rule.** `VisibilityRule` states it in C#; the policies and the field policy are tested against it.
- **Writes.** Row policies apply to them too, so a viewer can't change what they can't see. Who may do administrators' work (labelling, importing, changing or making a
  model, Refresh) is set by `Auth:Admin` and checked by `AdminAccess` in the service doing it ([operations](operations.md#administrators)). Writes still go through `RecordRepository.Writes`, `ImportStagingService` and the loader,
  each in one transaction.
- **Sign-in.** Built for OpenID Connect and off by default ([operations](operations.md#sign-in-openid-connect)). A deployment
  can instead add its own scheme and use `principal`. Without either, run the app only where you trust everyone who can
  reach it.
- **Model choice.** `ModelCatalog` decides which models exist and `/model/{key}` switches; per-customer instances are
  configured by listing only their models.
