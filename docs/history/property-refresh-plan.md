# Property refresh plan

> **Design record, and out of date in important ways.** Written before the work, to decide how refreshing should behave.
> Built as INT-7 on 7 December 2026 and changed since: how a request is made and its answer read moved from the model file to
> the source's configuration or code, so the model file examples below no longer load; `{key}` means the record's key;
> sources can be written in code and ask several records at once; and the Refresh page is for administrators. For how it
> works now, read [models](../models.md#refreshing-a-field-from-a-source), [refresh sources](../refresh-sources.md) and
> [operations](../operations.md#property-refresh). What is still worth reading here is why: spreading by fixed slots,
> overwriting rather than proposing, and what happens on failure.

This plans keeping a field up to date from an outside source on a schedule: an application's running state from a
monitoring system, a route's star rating from a guide site. It is a new requirement (INT-7 when it's built, see
[requirements](../requirements.md#311-integration-int)).

The [change hooks](change-hooks-plan.md) go the other way. They are driven by our own events and tell other systems about
them. This is driven by the clock and asks another system a question, then writes the answer into the model. The two share
a pattern (a background service, a lock so one instance does each piece of work, a failure that loses nothing) but not code.

## Decisions

- **Core, declared in the model file.** Core knows no domain, so nothing here mentions climbing or rail. A field says
  `"refresh": {...}` beside its `type` and `column`, so the rule for a value sits next to the value.
- **A refreshed field is owned by the refresher**, like a trip is by `ClimbingRecordHook`. People can't edit it; the page
  shows it read-only with its source and when it was checked. This removes any rule about whose edit wins.
- **Per field definition, not per record.** One definition, one interval. People don't configure it from the UI.
- **Written through `ChangeRecorder`**, in the same transaction as the value, as a new justification kind `refresh` whose source
  is the URL asked. So history says where a value came from, `ChangeRecorderCoverageTests` covers the new path, and the
  [change hooks](change-hooks-plan.md) (including watch notifications) hear of it with no extra code.
- **Every record has a fixed slot, so traffic is spread by design, not by luck.** A record's place in the cycle comes from a
  hash of its id and the field key, so it is the same after a restart, a reload or a new instance. A model of tens of thousands
  of records asks the source for one every few seconds across the window the definition allows, not all of them at once when the
  clock ticks over. See [Scheduling](#scheduling).
- **Overwrite only.** There is no "propose and wait for approval" mode in this plan. It would need somewhere to hold a pending
  value and a page to review it, and history already lets anyone see and undo a bad overwrite. Revisit if a source turns out
  to be unreliable.
- **Declarative first, code as the escape hatch.** A definition describes a request, how to find the answer in the response
  and how to attach a secret. Anything that needs more (an OAuth flow, signed requests, a response that needs real
  transforming) is a code-registered *source kind*, the same pattern as `ChangeHookKinds`.
- **The response is untrusted**, like the model's answer in Extraction (`Core/Extraction`). A value that doesn't parse as
  the field's type, or is outside its limits, is dropped and recorded as a failure. It is never stored.
- **Facts and the source URL only** (the copyright rule). A star rating or a running state is a fact. No text from the response
  is kept except the one value, and `raw_payload` is never used.

## The definition

In a model file, on a field:

```json
{
  "name": "Route",
  "source": { "file": "routes.csv", "key": "id", "name": "name" },
  "fields": [
    { "key": "external_id" },
    {
      "key": "stars", "type": "number",
      "refresh": {
        "kind": "http-json",
        "every": "1d",
        "window": { "from": "22:00", "to": "06:00" },
        "source": "guide-site",
        "request": { "path": "/api/routes/{external_id}" },
        "response": { "path": "$.rating", "min": 0, "max": 5 }
      }
    }
  ]
}
```

| Key | Meaning |
| --- | --- |
| `kind` | Which source kind runs it. `http-json` unless a domain registers another. Unknown kinds stop the app at start-up with the reason, as hooks do. |
| `every` | How often each record is asked: a number and `m`, `h` or `d`. At least 1 minute. With a `window` it must be a whole number of days. |
| `window.from`, `window.to` | The hours of the day in which calls may be made, as `HH:mm`. `to` earlier than `from` means past midnight (22:00 to 06:00). Default is the whole day. |
| `source` | The name of a source in the app's configuration (see [Sources](#sources)), which supplies the host, the secret and the rate limit. The model file names no host. |
| `request.path` | A path and query template, added to the source's base address. `{key}` is replaced with the record's field of that key, URL-encoded, so any field can be an input (`{lat}`, `{full_name}`, `{external_id}`), not just the name. `{name}` and `{id}` are also available. A key that names no field stops the app at start-up. |
| `request.method`, `request.body` | `GET` unless said. A body is a template under the same rules, sent as JSON. |
| `response.path` | A JSONPath to the one value wanted. It must match exactly one. |
| `response.min`, `max`, `pattern`, `oneOf` | Checks on the value, by type. Failing one is a failure, not a stored value. |
| `select` | Optional filter on which records refresh, such as `{ "field": "location_type", "equals": "1" }`. Default is every record of the type. |

### Sources

A source is a named outside system, and it lives in the app's configuration, not the model file, because where a system is
and how to sign in to it differ between a laptop, the demo and production, while the field's meaning doesn't:

```json
"Refresh": {
  "Sources": {
    "guide-site": { "BaseUrl": "https://guides.example", "PerSecond": 5,
                    "Auth": { "Scheme": "header", "Name": "X-Api-Key", "Secret": "Refresh:Sources:guide-site:Key" } },
    "apm":        { "Mode": "replay", "Replay": { "File": "demo/apm/replay.csv" } }
  }
}
```

| Key | Meaning |
| --- | --- |
| `Mode` | `http` (the default) or `replay`, which answers from a file inside the app. See [the demo](#demo-a-monitored-archimate-model-with-no-extra-infrastructure). Read at start-up. |
| `Replay.File`, `Replay.Speed` | For `replay`: the file, and how much faster than real time to run it (default 1). |
| `BaseUrl` | For `http`: the scheme and host (and port, and any fixed path). Must be `https` unless `AllowInsecure` says otherwise. |
| `AllowInsecure` | Allows `http` and a private, loopback or link-local address, for one source. Off by default, and only settable here, so a model file can never turn it on for itself. It is how the demo reaches a container on its own network. |
| `PerSecond` | How hard to call this source. Shared by every definition that names it. Default 2. |
| `Auth.Scheme` | `none`, `header`, `bearer`, `query` or `basic`. |
| `Auth.Name`, `Auth.Secret` | The header or parameter name, and the *configuration key* that holds the secret. The value is never in a model file or in this section. |

A definition naming a source that isn't configured stops that model's refresh at load with the reason, and the rest of the
model loads as before, so a model file shared with a deployment that has no such source still works without refreshing.

Rules checked when the model loads:

- A record missing any field the URL or body names is **skipped**, not sent with a blank. The state says `skipped: missing lat`.
- The source is configured, and its address is `https` and public unless `AllowInsecure` is set for it (see [Safety](#safety)).
- The field is `type`d, so `response` is coerced to it: `number`, `boolean`, `text` or `date`. Anything else fails the load.
- A field with `refresh` can't also be a CSV `column` that a reload rewrites. If it is, the CSV value is the starting value
  and the first refresh replaces it.

## The tables

One per model database, in a migration (so `model migrate` adds them to every model; ask before running it on the real one).

`refresh_state` holds one row per record and refreshed field:

| Column | Holds |
| --- | --- |
| `node_id`, `field_key` | The record and field. Primary key together. The record's foreign key never cascades, like the others, so code deleting a node deletes these rows in the same transaction. |
| `next_due_at` | When to ask again: always one of the record's own slots (see [Scheduling](#scheduling)). Indexed. A new record starts at its first slot, not at once. |
| `last_checked_at`, `last_changed_at` | When we last asked, and when the answer last differed. |
| `status` | `ok`, `skipped`, `failed` or `blocked`. |
| `detail` | A short reason for anything but `ok`. Never response text. |
| `failures` | Consecutive failures. Zero after one success. |
| `source_url` | The URL asked last time, as written into history. |

Rows are created when a record is created or imported, and when a definition is added. If they're missing, the runner
creates them. A definition removed from the model leaves its rows alone and stops using them, and `model migrate` tidies them.

`refresh_definition_state` holds, per definition, a hash of the definition as last seen. When the hash changes (a new URL, a new
path) every record of that field is moved to its next slot. Without it, a corrected definition wouldn't take effect for `every`.
It is deliberately *not* made due now, because tens of thousands of records due at once is the flood this plan exists to prevent. When a
correction can't wait for the next slot, `refresh run` (below) pulls records forward, still at the rate limit.

## Scheduling

Two ideas keep the load on a source flat: each record has a **fixed slot**, and calls are only **made inside the window**.

**The slot.** From a stable hash of the record's id and the field key (SHA-256 from the framework, not `GetHashCode`, which
changes between runs) take a fraction `f` between 0 and 1. It is the same every time and doesn't depend on the definition, so
editing a URL doesn't reshuffle everyone.

- **With a window**, `every` is a whole number of days, `N`. The record's slot falls on every `N`th calendar day (day number
  `floor(f × N)`, counted in the app's time zone), at `from + frac × length` within that day's window, where `frac` is the
  fractional part of `f × N`. A daily refresh therefore lands somewhere in 22:00 to 06:00, every record at its own minute, and a
  weekly one is also spread over the seven nights, so 70,000 records at `every: 7d` are about 10,000 a night.
- **Without a window**, the slot is `f × every` past a fixed origin, repeating each `every`. Records are spread evenly over
  the interval, which replaces random jitter.

**Choosing the next time.** After a check, `next_due_at` is the record's first slot *after the moment of the check*, never
`now + every`. So a late check (an outage, a slow source) can't drag a record's slot later, and a record that missed whole
cycles jumps to its next future slot instead of queueing up the ones it missed. A new record, or one whose definition changed,
is due at its first slot after that moment.

**Time zone.** The window is in the app's one time zone, `Time:Zone` ([OPS-9](../requirements.md)), read through the same
`TimeProvider` (`Core/Time/AppTime.cs`) as everything else, so a definition has no zone of its own and a model file moves
between deployments without editing. The cost is that one app has one window clock: a source in another zone has its quiet hours
expressed in the app's. Stored times stay UTC instants.

**Daylight saving.** Slots are worked out from local dates and the zone's rules, so the window is 22:00 to 06:00 local time
on the night the clocks change too, and is 7 or 9 hours long that night. The slot is still the same fraction of it.

**Inside the window only.** A pass claims nothing while the clock (in the app's zone) is outside it. Anything overdue,
because the app was down or a source was failing, is picked up at the rate limit when the window next opens, so a backlog
can't spill into the day. The one exception is `refresh run` and Refresh now, which are a person's explicit request.

**Is the window big enough?** Records ÷ (window length × days in `every`) is the rate the slots ask for. If that is more than
the source's `PerSecond`, records stay overdue and the backlog grows. This is worked out when the app starts and on the Refresh
page, which shows the rate wanted against the rate allowed and says "too small" with the figures. It is a warning and not a
failure, because a model may legitimately outgrow its window and the cap is the more important of the two limits.

## Running

`PropertyRefreshService` is a `BackgroundService`, like `ChangeDispatcherService`. Every instance runs one. A pass:

1. **Claim.** For each model and refreshed field whose window is open now, in one short transaction: select the due rows
   `WHERE next_due_at <= now() ORDER BY next_due_at LIMIT n FOR UPDATE SKIP LOCKED` and push their `next_due_at` forward by a short lease (two
   minutes). Commit. Other instances skip these rows, and if this one dies the lease runs out and they come back. Unlike the hook
   dispatcher no transaction is held open across the HTTP call.
2. **Ask.** For each claimed record, build the request, wait for the host's rate limit, call it with a timeout (10 seconds,
   and no more than 1 MB of response), and read the value at `response.path`.
3. **Write.** In one transaction per batch: for each changed value, update the field and write the change through
   `ChangeRecorder` (kind `refresh`, source the URL), and set `refresh_state`. Unchanged values only move `last_checked_at`
   and `next_due_at`, and write no history, so a stable value doesn't fill the history with nothing.
4. **Schedule.** `next_due_at` is the record's next slot (see [Scheduling](#scheduling)), so a million records loaded together
   still come due spread across the interval.

The "find due rows" query is the kind that can go wrong on a big graph. It reads `refresh_state` only, by its index on
`next_due_at`, never `graph_nodes`. It is checked against a synthetic `refresh_state` of a million rows (see [performance](../performance.md)) before this is
called done.

The pass runs every 30 seconds and does at most as many calls as the rate limits allow, so a large model catches up over time
rather than in a burst. The refresh page (below) shows the backlog.

### Failures

- A timeout, a 5xx or a 429 is a **failure**: the old value stays, `failures` goes up and the next try is later:
  `every` times 2 to the power of `failures`, up to a day, so a down service isn't hammered. A `Retry-After` is honoured. A
  retry is placed at the first moment inside the window after the back-off, and then returns to the record's own slot after
  its next success.
- A 4xx other than 429, or a response that doesn't hold the value, is a **failure** too, after which the definition is flagged
  `blocked` for that host once 20 records in a row fail the same way. This usually means the definition is wrong, so it stops
  and says so rather than spending the whole quota on it. A changed definition clears it.
- A value outside `min` and `max` (or not matching `pattern`/`oneOf`) is a failure, and is the main protection against a
  source that starts answering with something else.
- The old value is never blanked by a failure. A value that is too old to trust is a display matter (see below), not a data one.

## Safety

- **Secrets by name only.** A source's `Auth:Secret` is a configuration key. The value comes from configuration (user-secrets locally, the
  environment in deployment) and is never logged, never in `refresh_state.detail` and never in history's source URL (a `query`
  scheme's parameter is added after the URL is recorded). Each secret gets a row in the Secrets table in
  [operations](../operations.md), by name only.
- **Server-side request forgery.** The host comes only from the source's configured `BaseUrl`; a definition supplies a path,
  so a field value can't change where a request goes. The resolved address is checked against private, loopback and
  link-local ranges, which a source may be excused from only by `AllowInsecure` in configuration. Redirects aren't followed
  to another host.
- **Injection through values.** Substituted values are URL-encoded in a URL and JSON-encoded in a body, never pasted.
- **Rate and size limits** as above, so a runaway definition can't flood a source or the app.
- **Field-level security.** The input fields of a request leave the app, so they follow the future field-level security work in
  [security-roadmap](security-roadmap.md): a field marked sensitive can't be named in `request` unless the definition says
  it may.

## What people see

- **A record's page** shows a refreshed field read-only, with `checked 3h ago from <host>`, and greyed with `last updated 9 days ago`
  when `failures` is non-zero. History shows each change with its source URL like an import's.
- **A Refresh page** (`/refresh`, one row per definition): the model, type and field, `every`, how many records are ok, skipped,
  failed or due, the oldest unchecked, and whether it's blocked. A **Refresh now** button per record and per definition
  sets `next_due_at` to now and nothing else, so the same rate limits and checks apply. Keyboard-drivable like the other pages.
- **`refresh` commands**: `refresh status`, `refresh run <model> <field>` (one pass, for trying a definition) and
  `refresh test <model> <field> <record>`, which makes one request and prints what it read without writing it. That last one
  is how you debug a definition without waiting.

## The first source kind: `http-json`

The only one built first, as above. Registered in a `RefreshSourceKinds.All` list the way hooks are, behind one interface:

```csharp
public interface IRefreshSourceKind
{
    string Id { get; }

    // Checks a definition when the model loads, and throws with the reason if it can't work.
    void Validate(RefreshDefinition definition);

    // One value for one record, or why there isn't one. Never writes anything.
    Task<RefreshResult> FetchAsync(RefreshRequest request, CancellationToken cancellationToken);
}
```

A domain that needs something beyond this (a signed request, a scraped page read through `Core/Extraction`) adds a kind to its
`IDomainModule` and names it in `kind`. Reading text through Extraction keeps its rule that the model's answer is untrusted.

## Other uses and tests

A route's star rating works the same way as the definition above: `{external_id}` in the path, a source for the guide site, a
nightly window. Matching by an external ID is preferred to a name, because names collide (several routes are called the same
thing at one crag) and a wrong match is worse than a stale value. A name lookup is allowed but is a candidate only: the
definition may say `"require": "unique"`, so a response with more than one match is a failure.

A keyed source is covered in the tests rather than a model: a local test server that checks the header, so each
`Auth.Scheme` is covered without any real key.

## Demo: a monitored ArchiMate model, with no extra infrastructure

The demo (`docker compose -f docker-compose.demo.yml up`) should show the feature working with nobody touching it: for a few
hours after start-up, an application component's `is_running` flips now and then, history records each flip with its source,
and the Refresh page shows the checks. There's no real monitoring system to call, so a script is replayed, and the replay can
come from a file read inside the app (the default, nothing else to run) or from a small server in a second container that
answers the same questions over HTTP.

**The replay file**, `demo/apm/replay.csv`, in the repository: `at_seconds,path,body`. Each row says *what a GET of this path
would have answered from this many seconds after the start*:

```csv
at_seconds,path,body
0,/v1/services/order-management-system/health,"{""status"":""up""}"
47,/v1/services/order-management-system/health,"{""status"":""down""}"
```

- One event about every 10 seconds for 3 hours (about 1,100 rows), plus a row at 0 for each service so every one starts known.
  A script makes it from a fixed seed (like `models/archimate/generate.py`), so it is reproducible and reviewable. Services
  mostly stay up, drop and come back, and a few are flaky. The ids are real component ids from the model, and nothing in it comes
  from the real logbook (the repo is anonymous).
- The body is whatever the source would send, so the same `response.path` and `map` rules read it as they read a live one. A
  path with no row yet is a 404, a failure like any other.
- The state of a path is its last row at or before the time since the start. When the script ends it loops, so a demo left
  running for a day doesn't go quiet.

**The setting: a source's `Mode`.** Sources are in configuration ([Sources](#sources)), so switching is one value, and the
model file and the definition are the same either way:

```json
"Refresh": { "Sources": { "apm": { "Mode": "replay", "Replay": { "File": "demo/apm/replay.csv", "Speed": 1 } } } }
```

```json
"Refresh": { "Sources": { "apm": { "Mode": "http", "BaseUrl": "http://apm:8081", "AllowInsecure": true,
  "Auth": { "Scheme": "header", "Name": "Authorization", "Secret": "Refresh:Sources:apm:Key" } } } }
```

- **`replay` (the demo's default)** answers from the file inside the app: no network, no address checks, no secret, and nothing
  else to start. The clock starts when the app does (so a restart starts the script again) and runs on the app's
  `TimeProvider`, so tests control it. `Speed` multiplies it, so someone presenting can set 10 and see in minutes what takes
  hours. The Refresh page says plainly that a source is replaying a file.
- **`http`** is the real path, and the one the plan is really about. The demo offers it as a choice: `docker compose -f
  docker-compose.demo.yml --profile apm up` starts an `apm` service (about 40 lines of standard-library Python in the stock
  `python` image, the replay folder mounted, no published port) that serves the same file, checks the `Authorization` header and
  is set to `Refresh__Sources__apm__Mode=http` by that profile. Without the profile the service doesn't exist and the demo
  stays in `replay`.
- Mode is read at start-up, so changing it needs a restart. Stored values stay as they are; the next check asks the other way.
- **One definition, two ways of answering.** Replay is a *transport* under the same `http-json` kind, not a different kind. The
  request is built the same way (the template, the path with the record's values in it) and only the sending differs, so
  offline mode exercises the templates, the response path, `map`, the checks, the slots, the writes and the history. It skips
  only what the network adds: addresses, auth and the rate limit (which is the source's `PerSecond` and still applies to
  the pace of the pass, so the demo behaves like the real one).

**The model**: `ApplicationComponent` in `models/archimate/model.json` gains

```json
{ "key": "monitored", "type": "boolean", "description": "Whether the monitoring system watches it." },
{
  "key": "is_running", "type": "boolean", "description": "Whether the monitoring system says it is up.",
  "refresh": {
    "kind": "http-json", "source": "apm", "every": "1m",
    "select": { "field": "monitored", "equals": "true" },
    "request": { "path": "/v1/services/{id}/health" },
    "response": { "path": "$.status", "map": { "up": true, "down": false } }
  }
}
```

**Why these choices**

- **Only about 60 components are `monitored`.** The model has 4,552, and polling all of them each minute would be 76 calls a
  second. The flag is set in the CSV (and its generator) on a fixed set that the replay file names. It also makes `select`
  visible: most components show no `is_running` at all, as in real life.
- **`every: 1m`, no window.** At 60 components that is one call a second, spread by slots across each minute, so changes
  reach the model as a steady trickle and not a minute-long burst. A flip in the script shows within a minute. A window isn't
  used because a demo is only watched in the day.
- **`map` is new**: `response.map` turns the source's words into the field's values (`up` to `true`), and an answer it doesn't
  list is a failure. Without it a boolean would need the source to say `true` and `false`, which is a rare thing for a real API
  to do. It is added to [The definition](#the-definition) when this is built.
- **The stand-in is not Elastic's API.** Elastic APM has no one-call "is this service up" endpoint of this shape, so this stands
  in for "a monitoring system with a health check", and the Refresh page's help text says so. A real Elastic or Kibana source
  would be a different path, an `ApiKey` header (the `header` scheme covers it) and probably a source kind of its own.
- **Nothing the demo writes is special.** Each flip is an ordinary change with history, a change event and watch notifications,
  so a person who watches a component in the demo sees the notifications arrive. That is the best part of the demo.

## Build order

1. **Definition, validation and the slot calculation.** Parse `refresh` on fields, check it when a model loads, with tests for
   every rule in [The definition](#the-definition). The slot and next-slot functions are pure (a clock and a zone in, an instant
   out) and tested hard with no database or network: stable across runs, even spread (a histogram of 100,000 ids over a night
   has no hole), midnight-crossing windows, both daylight-saving changes, a record that missed several cycles, and `every`
   that isn't whole days with a window.
2. **Tables and state**, migration, creating rows for new records and the delete rule. `ChangeRecorderCoverageTests` learns the
   new path.
3. **The `http-json` kind** and its two transports. `http` is tested against a local test server (no real network in tests):
   templates, JSONPath, auth schemes, size and time limits, the address checks. `replay` is tested against a file on a fake clock.
   Both run the same request-building and response tests, so they can't drift apart.
4. **The runner**: claim, ask, write, schedule, failures and back-off. Database tests (Testcontainers) cover two instances
   claiming at once, a lease expiring, an unchanged value writing no history, and a changed one writing history, an event and the
   source URL in one transaction.
5. **The `refresh` commands**, then the **page** and the record page's read-only display, with `UiTestBase` page tests.
6. **The demo**: the replay file and its generator, the `replay` transport (with `Speed`, on a fake clock in tests), the demo's
   source, and the `monitored` and `is_running` fields. A test checks that every path in `replay.csv` names a monitored
   component in the model, and that the state at each second is the last row at or before it. Then the optional `apm` container
   and its profile. Run the demo for a few minutes and watch history fill. The **performance check** (a million-row
   `refresh_state`, and the due-row query) is recorded in [performance](../performance.md).
7. **Docs and requirements**: INT-7 and its sub-requirements, the `/refresh` route in §5.1, the change log, [models](../models.md)
   for the `refresh` key, [reference](../reference.md), the in-app guide, and the Secrets table in [operations](../operations.md).

## Not in this plan

- Proposing a value for approval instead of overwriting (see Decisions).
- Pushing from the source (a webhook that tells us), which is the opposite direction again and would be an input to the same
  write path.
- Refreshing links, or creating records, from a source. This updates a field of a record that already exists.
- Non-JSON responses (XML, HTML, CSV). They arrive as further source kinds.
- A cadence set per record, or by people. It stays on the definition.
- OAuth. A source needing it is a code-registered kind.

## Open questions

- One request often answers several fields (a health check gives status and latency). As planned each field is its own
  refresh, so two fields cost two calls. Allowing one definition to fill several fields (`response.also`) saves that, at the
  price of a more complex definition and state. Left out of the first build; the demo uses one field.
- Should a window be allowed on only some days (weekends, or not the day a source publishes)? Left out until a source needs it.
- Should definitions share a budget for one host, so a daily and a weekly field against the same API don't add up to more than
  the host's limit? The rate limit is already shared per host, but their windows aren't coordinated.
- Should a refreshed value that hasn't been confirmed for many multiples of `every` be hidden rather than greyed? Left as a
  display choice for now.
- JSONPath needs either a NuGet package or a small path reader of our own. `System.Text.Json` can follow a simple dotted path with no new
  dependency, and that is probably enough; a real JSONPath library is asked for first if it isn't.
