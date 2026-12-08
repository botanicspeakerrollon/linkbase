# Refresh sources

How a field fetched from an outside system is split between the model file, configuration and code, and how to write a
source of your own when configuration isn't enough. Running one is in [operations](operations.md#property-refresh).

## Who decides what

| Where | Says | Example |
| --- | --- | --- |
| Model file, `refresh` on a field | Which source and request give the value, what of the record to ask about, how often | `scanner`, `worst-open-severity`, `{ "app": "{key}" }`, `5m` |
| Configuration, `Refresh:Sources:<name>` | Where the source is, how to sign in, how fast to ask it, and for `http-json` how each request is made and its answer read | An address, a rate, `Requests:health:Path` |
| Code, an `IRefreshSourceKind` | How to talk to a source that configuration can't describe | Signing in for a token, following pages |

The model file says nothing about paths or answers, so the same model works against a real system, a test one or a file.

## First choice: `http-json`, no code

`http-json` is the default kind. It sends one request for each record and reads one value from the JSON answer. Use it when
that is all the source needs. The demo's monitoring system is one:

```json
"Refresh": { "Sources": { "apm": {
  "BaseUrl": "https://monitoring.example.com",
  "Auth": { "Scheme": "bearer", "Secret": "Refresh:Sources:apm:Key" },
  "Requests": { "health": {
    "Path": "/v1/services/{id}/health",
    "Value": "$.status",
    "Map": { "up": "true", "down": "false" } } } } } }
```

and in the model file:

```json
{ "key": "is_running", "type": "boolean",
  "refresh": { "source": "apm", "request": "health", "with": { "id": "{key}" }, "every": "1m" } }
```

`{id}` in the path is a **parameter** of the request. `with` gives each parameter its value for a record, made from `{key}`,
`{name}`, `{id}` (the app's own id) and the type's fields. Here the `{id}` of the path is filled with the record's key.

| Request setting | Means |
| --- | --- |
| `Path` | The address after `BaseUrl`. Parameters are URL-encoded |
| `Method`, `Body` | `GET` or `POST`; with a `Body` it is `POST` unless you say otherwise. Parameters in a body are JSON-escaped |
| `Value` | Where the value is in the answer: `$.status`, `$.data[0].rating`, `$['odd key']`. Names and `[n]` only |
| `Map` | Turns the source's words into the field's values. An answer it doesn't list is a failure |
| `Min`, `Max`, `Pattern`, `OneOf` | Checks on the answer before it is stored |
| `Require` | `unique` makes an answer with more than one match a failure, for a lookup by name |

## When that isn't enough

Settings can't express a conversation with the source, or working a value out. Write a kind when the source:

- wants a token you have to sign in for, and renew;
- answers in pages;
- needs two calls, such as finding an id and then asking about it;
- holds nothing that is the value, which has to be counted, compared or chosen;
- doesn't speak JSON over HTTP.

## The worked example: a vulnerability scanner

[`VulnerabilityScannerSourceKind`](../src/Linkbase/Core/Refresh/Examples/VulnerabilityScannerSourceKind.cs) is real code that
is built, tested and run in the demo. It gives `worst_open_finding` on the ArchiMate model's application components: the
worst severity among a component's open findings. Its stand-in is
[`models/archimate/scanner/server.py`](../models/archimate/scanner/server.py).

The scanner is awkward in three ways:

```text
POST /oauth/token                         {"client_id": "...", "client_secret": "..."}
     200  {"access_token": "...", "expires_in": 60}                 1. a token, which expires

GET  /v1/applications/<id>/findings?page=1      Authorization: Bearer <token>
     200  {"findings": [{"severity": "high", "status": "open"}, ...], "next_page": 2}
                                                                    2. pages
                                                                    3. no field says how bad it is
```

Configuration has no requests at all, because the code knows them:

```json
"scanner": {
  "Kind": "vulnerability-scanner",
  "BaseUrl": "https://scanner.example.com",
  "Settings": { "ClientId": "linkbase" },
  "Auth": { "Secret": "Refresh:Sources:scanner:ClientSecret" }
}
```

and the model file looks like any other:

```json
{ "key": "worst_open_finding", "type": "choice", "options": [ "none", "low", "medium", "high", "critical" ],
  "refresh": { "source": "scanner", "request": "worst-open-severity", "with": { "app": "{key}" }, "every": "5m" } }
```

## Writing your own

1. Implement [`IRefreshSourceKind`](../src/Linkbase/Core/Refresh/HttpJsonSourceKind.cs): `Id`, `Problems` and `FetchAsync`.
2. Register it in `Startup.cs`: `services.AddSingleton<IRefreshSourceKind, YourKind>();`
3. Set the source's `Kind` to your `Id`.

You write only the asking. The runner does the rest for every kind: scheduling and spreading, the rate and concurrency
limits between records, back-off and blocking, writing a changed value with its history, and the Refresh page.

| You get | Holds |
| --- | --- |
| `request.Source.Options` | The source's settings, including your own under `Settings` |
| `request.Definition` | The model's `request` and `with` |
| `request.Field` | The field's type and options |
| `request.Key`, `Name`, `NodeId`, `Values` | The record being asked about |

| You return `RefreshAnswer` with | When | What the runner does |
| --- | --- | --- |
| `Value` | You have a value the field can hold | Stores it if it changed |
| `Skipped` | The record lacks something the request needs | Asks again at its next turn |
| `Transient` | Timeout, 429, 5xx: later may work | Backs off, honouring `RetryAfter` |
| `Permanent` | Asking the same way won't help | Shows why; blocks the field if every record fails alike |

### What a kind must get right

The numbers match the comments in the example.

1. **Say what is missing** in `Problems`, before anything is asked. The sentences are shown to people: name settings, never
   a secret's value.
2. **Encode what goes into a path.** `HttpJsonSourceKind.Render` fills parameters from `with`, URL-encodes them and says which
   value a record lacks. Don't join strings yourself.
3. **All or nothing.** If page 2 fails, the record fails. Part of an answer stored as the whole one is worse than no answer:
   here it could report `low` for an application with a critical finding.
4. **Bound every loop.** The source decides what `next_page` says. Stop after a fixed number of pages, and if it goes backwards.
5. **Return a value that fits the field.** The runner stores what you give it without checking. For a choice, return the
   field's own option; for a number or yes/no, a JSON number or boolean.
6. **Report HTTP failures with `RefreshAnswer.Failure`**, so retries and blocking behave as for other sources.
7. **Keep secrets in their place.** Read one with `RefreshSources.Secret`, send it only to the source, and never put it, or
   the response body, in a detail, a log or the source URL.
8. **Use the transports** (`HttpTransport`, `ReplayTransport`) rather than an `HttpClient` of your own. They hold the
   address checks (public addresses only unless `AllowInsecure`, no redirects), the 10-second wait and the 1 MB limit, and
   replay lets the same code run from a file.

Two more that the example shows but are easy to miss: share a token between records, which are asked side by side, with only
one signing in at a time; and sign in again once, not forever, when the source stops accepting a token.

A kind is one instance for the whole app, so anything it keeps must be safe to use from several calls at once, and keyed by
the source's name. `PerSecond` counts records, not your calls: a record that takes three calls uses the source three times.
Allow for that when choosing the rate. `FetchAsync` shouldn't throw for a source that misbehaves; say how in the answer.

## Trying it

```powershell
dotnet run --project src/Linkbase --launch-profile http -- refresh test archimate worst_open_finding <record key>
```

asks about one record and shows the answer without storing it. In the demo, replay is the default. To make real calls to both
stand-ins:

```powershell
$env:APM_MODE = "http"; docker compose -f docker-compose.demo.yml --profile apm up --build
```

[`VulnerabilityScannerSourceKindTests`](../tests/Linkbase.Tests/VulnerabilityScannerSourceKindTests.cs) show how to test a kind
without a server: a fake transport, covering a token expiring, several pages, a failed page, and pages that never end.

## Replay files

A source with `"Mode": "replay"` answers from a CSV of `at_seconds,path,body`: what a request for that path answers from that
many seconds after the app started. It loops at the end, and a path with no row is a 404. The path includes any query, such
as `?page=2`. A `POST` is matched by its path alone, which is how the scanner's sign-in is replayed.
