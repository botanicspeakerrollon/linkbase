# Performance and the large sample

The climbing data is small: about 5,000 nodes and 10,000 links. To see how the stack copes at a realistic size for a
product, there's a large sample of real data, in its own Docker container, that the real app can run against.

## The large sample

It's the Swiss national public transport timetable from [gtfs.geops.ch](https://gtfs.geops.ch/), loaded as a generic model
from `models/swiss-rail/model.json`: 3,586,271 nodes and 45,564,262 relationships. That's 2,573,093 services, 943,759 lines,
68,942 stops, 477 agencies and 41,970,007 stop calls.

Switch to it in the rail as "Swiss public transport". It lives in the `swiss_rail` database of the `linkbase-samples` container,
on port 55433, beside the small `consultancy` model. The container starts with Docker, listens only on this PC, and has no
password, because it's public data. It's not in the backups: if it's lost, load it again.

## Loading it

```powershell
New-Item -ItemType Directory data/samples/gtfs-ch
curl.exe -L -o data/samples/gtfs-ch/gtfs_complete.zip https://gtfs.geops.ch/dl/gtfs_complete.zip
Expand-Archive data/samples/gtfs-ch/gtfs_complete.zip data/samples/gtfs-ch/extracted
docker run -d --name linkbase-samples --restart unless-stopped -e POSTGRES_DB=linkbase -e POSTGRES_USER=linkbase -e POSTGRES_HOST_AUTH_METHOD=trust -p 127.0.0.1:55433:5432 postgres:16-alpine
docker exec linkbase-samples psql -U linkbase -d postgres -c "CREATE DATABASE swiss_rail"
dotnet ef database update --project src/Linkbase --connection "Host=127.0.0.1;Port=55433;Database=swiss_rail;Username=linkbase"
dotnet run --project src/Linkbase --launch-profile http -- model load models/swiss-rail/model.json swiss-rail
```

The load takes about 100 minutes, most of it on the 42M stop calls, and the database comes to 9 GB. The source files are 2.4 GB unzipped, in `data/samples/gtfs-ch` (git-ignored). The terms are those of
[opentransportdata.swiss](https://opentransportdata.swiss). geOps also asks that results don't misrepresent the raw data and
that published data is kept up to date, so check them before showing it to anyone.

## Measuring

```powershell
$env:LINKBASE_PERF_CONNECTION = "Host=127.0.0.1;Port=55433;Database=swiss_rail;Username=linkbase;Command Timeout=0"
$env:LINKBASE_PERF_REPORT = "perf.md"
dotnet test -c Release --filter "Category=Performance"
```

This runs the repository's real queries three times each. Without the variable, the test is skipped.

## Results

The figures on this page were measured on an earlier schema, before the migrations were squashed on 15 November 2026, and
have not been re-measured. In particular, opening the page used to sample the data to learn its schema. Types a model defines
are now read from the definition tables, and only types with no definition are sampled.

On 4 November 2026, on this PC with Postgres's default settings, one user at a time, on the `all` tier: 3.6M nodes and 45.6M
links. Medians of three runs. "Before" is before the search column below.

| What | Before | Now |
| --- | --- | --- |
| Open the page: schema | 1.8 s | 1.0 s |
| Graph model: node counts | 164 ms | 150 ms |
| Keystroke: suggestions for `Zür` | 5.1 s | **354 ms** |
| Keystroke: suggestions for just `Zü` | not measured | 1.7 s |
| Keystroke: values of a property | 103 ms | 21 ms |
| Search: first 100 of a type | 759 ms | 591 ms |
| Search: name contains, within a type | 413 ms | 35 ms |
| Search: free text across everything | 10.6 s | **262 ms** |
| Search: following two relationships | 1.3 s | 904 ms |
| Expand: a Zürich HB platform, 5,104 links, first 100 | 73 ms | 72 ms |
| Right-click menu: its counts | 860 ms | 74 ms |
| Draw: nodes and links for 100 nodes | 18 ms | 8 ms |

On the smaller `rail` tier, before the search column, free text took 1.7 s. Before sampling the schema query, opening the page
took 20.6 s.

A type with no definition has its schema read from 5,000 of its rows, so on a bigger type, a property or link that only
appears on later rows isn't offered.

## JIT is off

Postgres compiles a query to machine code (JIT) when the planner's cost estimate passes `jit_above_cost`, 100,000 by
default. The graph views look expensive to the planner even when the work is small, so the compiling took longer than the
query. The app turns JIT off for all its connections, in `ModelCatalog.ConnectionString`, which adds `Options=-c jit=off`.
The databases keep their default settings.

Measured on 7 November 2026, medians of five runs on the real climbing data. Every other query on the Ascents and
Insights pages, and the rest of Explore, came within 2 ms either way.

| Climbing | JIT on | JIT off |
| --- | --- | --- |
| Explore: schema | 710 ms | 60 ms |
| Insights: climbing days by month | 466 ms | 18 ms |
| Insights: ascents by month and country | 35 ms | 8 ms |
| Graph model: link counts (measured separately, before this change) | 1.5 s | 70 ms |

On the Swiss sample, medians of three runs from the performance test. The test ran twice in each order, and the results
agreed. The rows not shown changed by less than the difference between runs.

| Swiss sample | JIT on | JIT off |
| --- | --- | --- |
| Open the page: schema | 1.2 s | 565 ms |
| Search: following two relationships | 961 ms | 418 ms |
| Expand: a Zürich HB platform, first 100 | 75 ms | 33 ms |
| Right-click menu: its counts | 789 ms | **23 ms** |
| Keystroke: suggestions for `Zür` | 272 ms | 213 ms |

Nothing got slower. JIT pays off on long analytic queries over millions of rows, which this app doesn't run. Turn it back on
for one query with `SET LOCAL jit = on` inside a transaction if that changes.

## How search works

`graph_nodes` has a `search_text` column holding a node's name and property values. Free text and suggestions search that,
and near misses on names use pg_trgm's `%` operator, because unlike `similarity()` it can use an index.

It comes from `node.search_text`, a stored generated column with a trigram index, and the name has its own. This is the same
for every model.

### Things to watch

- **Sorting with a limit.** Adding the index on `label` took expanding from 73 ms to over 2 minutes, because the planner chose to
  walk every node in label order, hoping to reach the limit early. The neighbour query now finds its rows first, in a
  materialized CTE, and sorts them afterwards. Any new query with `ORDER BY label ... LIMIT` over `graph_nodes` needs the same.
- **Two-letter searches** have too few characters for a trigram index, so they scan: 1.7 s for `Zü`. Each new keystroke cancels
  the last lookup, so it's only felt on a pause.
- **Re-measure after adding an index.** The performance test fails if any query takes over 2 minutes.

## Row security

Measured on a copy of `swiss_rail` with row security on (3.6 million nodes, 45 million links), comparing the owner, who
bypasses policies, with `linkbase_app` as a viewer who sees everything, so the policy filters nothing and only costs:

| Query | Owner | As `linkbase_app` |
| --- | --- | --- |
| 5,000 nodes of a type, with their links | 10 ms | 24 ms |
| `order by name limit 100` | 200 ms | 344 ms |
| Shortest path | 10 ms | 31 ms |

Three findings, each worth knowing before changing the policy:

- **Write the test inline in each policy.** Behind a SQL function, Postgres can't inline the sub-selects, so
  `current_setting` ran per row and everything was 12 times slower.
- **No GIN indexes on the label arrays.** With every row `{*}` they aren't selective, and the planner scanned all
  3.6 million entries as a bitmap, 3 to 30 times slower than no index.
- **Links cost the most**, because each needs its two end nodes checked by primary key. That is the 3 times above.

A narrow viewer (few rows visible) has not been measured on a large model; do that before relying on it there.

A viewer with hidden fields searches `graph_search_text(name, props - hidden)`, which the stored `search_text` column and its trigram
index can't serve, so free text for them scans. Everyone else, and every model without field labels, uses the index as before. It
hasn't been measured on the large sample.

With row security on, the relationship counts in Explore's model view are counted live through the policies
(`GraphRepository.ConnectionCountsAsync`) instead of read from `link_definition.links`, because the kept totals include links
the viewer can't see. That is a grouped count over every link, joined to both ends, so on tens of millions of links it will be
slow. Not measured on the large sample; if it hurts, cache it per viewer shape for a few minutes.

## Several users at once

`LoadTests` (`Category=Performance`) simulates people using one model together. Each simulated user loops over the queries
the Explore page runs, through the real `GraphRepository`, pausing about 200 ms between steps, and all of them share one
connection pool as the circuits of a real server would. What it searches for and expands is sampled from the model, so
it runs on any model. It reads only.

```powershell
pwsh -File scripts/load-test.ps1                      # small, medium and large samples, 1/5/10/25 users
pwsh -File scripts/load-test.ps1 -Users 1,10,50 -Seconds 30 -Think 0 -Models "mine=Host=...;Database=..."
```

The script sets `LINKBASE_LOAD_MODELS` (`name=connection` pairs separated by `|`), `LINKBASE_LOAD_USERS`, `LINKBASE_LOAD_SECONDS`
and `LINKBASE_LOAD_THINK_MS`, then writes a markdown report. Without `LINKBASE_LOAD_MODELS` the test is skipped. It never
writes, but point it at the samples container, not at the real logbook.

Measured on 15 November 2026 on this PC, which also ran the load generator and Docker, so the figures are indicative. Each level
ran 15 seconds after a warm-up, with JIT off.

| Model | Records | Users | Requests per second | Median | 95th | Slowest |
| --- | --- | --- | --- | --- | --- | --- |
| Small (consultancy) | 25 | 1 / 25 | 4.7 / 114.7 | 4 / 4 ms | 12 / 15 ms | 18 / 43 ms |
| Medium (demo climbing) | 2,267 | 1 / 25 | 4.6 / 114.5 | 5 / 5 ms | 11 / 16 ms | 24 / 60 ms |
| Large (Swiss public transport) | 3.6 M | 1 | 2.8 | 21 ms | 921 ms | 1.1 s |
| | | 5 | 14.0 | 18 ms | 606 ms | 1.3 s |
| | | 10 | 27.3 | 24 ms | 722 ms | 2.2 s |
| | | 25 | 38.4 | 54 ms | 2.4 s | 3.3 s |

- **Small and medium models don't notice 25 people.** Throughput grew in step with the users and latency didn't move, so the
  limit is people, not the database.
- **The large model's typical request is still fast, but the slow ones queue.** At 25 users the median stayed at 54 ms and the
  95th percentile went from 0.9 to 2.4 s. By step, the slow ones were opening the page (1.9 s median: the schema query samples
  5,000 rows of each type), the first 100 of a type, keystroke suggestions and free text. Expanding, drawing, the right-click
  menu and name-contains stayed under 100 ms at the 95th percentile.
- **Opening the page is the one to fix first for many users.** It costs about 1 s alone and 2 s at 25 users, and every new
  visitor pays it. Defined types are no longer sampled (see Results above).
- **The sample container fails under parallel queries.** At 25 users 4 of 605 requests failed with `could not resize shared
  memory segment ... No space left on device`: parallel query workers share the container's 64 MB `/dev/shm`. Recreate it with
  `--shm-size=1g`, or set `max_parallel_workers_per_gather = 0`, before reading much into a run at that level. A real server
  needs enough shared memory for its expected concurrency.
- **An unfiltered relationship search is the worst case.** Following a relationship from every record of a type took 11 s for
  one user on the large model, so the scenario starts from a named record, as a person would.

Not covered here: row-security viewers (the test connects as the database owner, who bypasses the policies), writes alongside readers,
and the real climbing logbook. Circuits and what one costs are measured under "Many circuits at once" below.

### Limits: what more hardware fixes and what it doesn't

Measured on the large model only, because the small and medium ones were never the limit. The samples container had 14 CPUs
available (`docker update --cpus 14`; `--cpus 0` does *not* remove a limit) with PostgreSQL's default settings, and users
paused 1 ms between steps, so each number is capacity, not a realistic crowd. `LINKBASE_LOAD_ONLY=<text in a step's name>`
runs one step alone.

**One step at a time, 10 users, 10 s:**

| Step | Requests per second | Median | 95th |
| --- | --- | --- | --- |
| Open the page: schema and counts | 8.6 | 1169 ms | 1198 ms |
| Search: following a relationship from a named record | 21 | 457 ms | 496 ms |
| Keystroke: suggestions | 25 | 152 ms | 1335 ms |
| Search: first 100 of a type | 14 | 416 ms | 1982 ms |
| Search: free text, everything | 54 | 80 ms | 1138 ms |
| Search: name contains, within a type | 204 | 4 ms | 17 ms |
| Expand, right-click counts, draw, values of a property | 1,300 to 2,600 | 2 to 5 ms | under 11 ms |

Five steps cost a database core each for a second or so; the other four are close to free. A realistic mix is dominated by
the five, and opening the page is the worst per visit.

**What more resource fixes**

- **Database CPU.** Under load, the database is the bottleneck, and it is CPU-bound. Throughput rose roughly with the cores
  given to it (2, 4 and 14 CPUs gave about 8, 17 and 43 requests per second at 10 users). A bigger database tier or
  more cores moves the ceiling in proportion.
- **Shared memory.** The failures above are a container limit. `--shm-size`, or `max_parallel_workers_per_gather = 0`, removes
  them. On a managed server this is not a concern.
- **Not measured: `shared_buffers`.** The sample uses 160 MB for a 9.5 GB database. Changing it needs a restart of the samples
  container, which I did not do. Expect it to help the uncached scans (suggestions, first 100, free text) before anything else.
- **Per-session planner and memory settings changed nothing.** `work_mem`, parallel workers and the like, set through the
  connection's `Options`, made no measurable difference. Don't spend time there.

**What it doesn't fix**

- **Overload collapses, it doesn't degrade.** With all 14 CPUs and a pool of 20, throughput went 41.8, 34.5, 19.3 requests per
  second at 25, 50 and 100 saturated users, and the median went from 0.14 s to 2.5 s. Adding users past the database's
  capacity lowers throughput, because every query is a parallel plan fighting for the same cores. With the default pool of 100
  the same test reached 11.7 per second at 100 users, so a smaller pool helps a little (less contention) but only moves the
  collapse. The fix is to do less work per visit, not to queue it differently.
- **Nothing is cached.** Every visitor's page open reruns the schema queries, every keystroke reruns suggestions and every
  circuit asks for the same counts. For a model that changes only on import, the schema, the node counts and the per-type
  counts could be cached per model and invalidated by a write, which would take opening the page (the costliest step) from
  about 1 s of database CPU per visit to none. This is the single largest gain available and it is code, not hardware.
- **One server process holds every circuit.** Blazor Server keeps each user's session in memory on one replica. More
  replicas need sticky sessions (the Helm chart sets ingress cookie affinity; the Azure template pins one replica). It scales
  out, but a replica that restarts drops its users' sessions. Per-circuit memory and CPU are measured under "Many circuits at
  once" below, but only for one replica, so don't plan replica counts from them.
- **Connection arithmetic.** Each replica's pool defaults to 100 connections, and PostgreSQL defaults to 100 in total (a small
  Azure tier allows fewer). Two replicas at the default can exhaust the server. Size the pool times the replicas under
  `max_connections`, leaving room for migrations and admin.
- **Heavy queries scale with the data, not the users.** First 100 of a type, free text and suggestions read more as the model
  grows. A 3.6 M record model is fine for one person (under 1 s) and starts to queue at about 10 people searching at once on
  one 14-CPU database. Models a tenth that size sit in the comfortable zone, as the medium results show.

In short: for models up to hundreds of thousands of records, the architecture is not the limit, and one modest database serves
dozens of people. For millions of records, database CPU is the limit and buying cores helps in proportion, but caching the
schema and counts, and keeping the heaviest searches opt-in, buys more than the next hardware tier.

## Many circuits at once

`CircuitLoadTests` opens real Blazor Server circuits to a running app, so it measures what `LoadTests` cannot: the prerender, the
SignalR connection, the page's own code and what a circuit costs to keep. Each simulated person signs in on the demo
identity, opens Explore on the ArchiMate example (47,302 records, about 540,000 links), then **searches once every 10 s**: types a
word of 5 to 12 letters at 120 ms a key, waits 400 ms, presses Enter, and clears the search. The test counts a search as done when the page tells the
graph to draw. The client is `CircuitLoad/HeadlessCircuit.cs`: it speaks the blazorpack protocol, acknowledges render batches,
answers the page's JavaScript calls with empty results, and finds the search box's event handlers in the render batches. It
runs no scripts and draws nothing, so the browser's own cost is not in the numbers. Reads only.

```powershell
bash scripts/circuit-load-rig.sh 8 0 100 400                       # a copy of the demo stack on :8081: 8 database CPUs, pool 100, 400 connections
pwsh -File scripts/circuit-load-test.ps1 -Url http://127.0.0.1:8081 -Users 100,200,300 -Seconds 45 -Ramp 20 `
    -Containers linkbase-load-app,linkbase-load-db
```

Run the rig script again between runs. A collapsed run leaves the app holding connections and memory, and the next run then
starts from a worse state.

Measured on 9 December 2026 on one PC (14 logical CPUs, 7.5 GB for Docker) that also ran the client, so the figures are
indicative and, if anything, pessimistic. The database was PostgreSQL 16 with `shared_buffers` 512 MB and `max_connections` 400,
the app's pool was 100, and the app was not limited. Each level ran 45 s after a 20 s ramp. "Lost" is circuits that died
during the level; every one of them died of a database timeout.

| Database CPUs | Circuits | Lost | Search median | 95th | Slowest |
| --- | --- | --- | --- | --- | --- |
| 4 | 50 | 0 | 38 ms | 171 ms | 389 ms |
| | 100 | 0 | 180 ms | 429 ms | 683 ms |
| | 150 | 21 | 375 ms | 1.0 s | 2.0 s |
| 8 | 100 | 0 | 39 ms | 106 ms | 226 ms |
| | 150 | 0 | 106 ms | 286 ms | 465 ms |
| | 200 | 6 | 149 ms | 377 ms | 812 ms |
| | 250 | 56 | 233 ms | 719 ms | 1.4 s |
| 14 | 100 | 0 | 35 ms | 71 ms | 104 ms |
| | 200 | 0 | 85 ms | 219 ms | 388 ms |
| | 300 | 68 | 172 ms | 847 ms | 2.3 s |

The demo stack as it ships (`shared_buffers` 128 MB, `max_connections` 100, pool 100, 14 CPUs) held 25 and 100 circuits (95th
percentile 230 ms at 100), then lost every circuit at 200 with connection timeouts, and was fragile after that: a later cold
run lost circuits at 100 because pooled connections from the earlier run were still held. The pool and the server's limit were
the same number, so one busy app used every connection. This test also starves the demo's own app of connections, which is why
the rig script copies the databases instead.

**What the circuits cost.** Not much. The app container grew by about 2 to 4 MB per circuit (peak minus start, so it includes
garbage not yet collected), and peaked at 1.8 GB with 300 circuits. App CPU stayed under 240% of the 14 CPUs at 300 circuits.
The database was the limit every time: it ran at the CPU it was given (about 400% on 4, 800% on 8, 1,200% on 14) at the point
the searches slowed.

**What the database spends it on.** From `pg_stat_statements` on the 8-CPU run: 70% was the suggestions the search box asks
for on each keystroke (`MatchPropertiesAsync`, 15,269 calls, 61 ms each), 22% was the search itself (4,387 calls, 68 ms
each), and 7% was fetching the nodes and links to draw. Each search typed about 7 letters, so each search cost about 7
suggestion lookups and one search. Only the last lookup of a word is ever used.

**How it fails.** It collapses rather than slows. When the database falls behind, a query passes the 30 s command timeout or
a new connection passes the 15 s connect timeout, the exception reaches the page unhandled, and Blazor ends the circuit. The
person loses their page and their search, not just time. This is the same collapse seen in the database-only test above.

**Since then,** Explore catches a database that does not answer (`DatabaseTrouble`). A search, expansion or other busy action
shows "The database is busy or didn’t answer" and leaves the page and the search box as they were, a failed suggestion lookup is
ignored, and a page that cannot open says why. The circuit survives, so a person who is told can press Enter again. The
losses in the tables above and below were measured before this, and the load test counts them the same way, so rerun it to
see what a lost circuit becomes under this change: it should show as failed searches rather than lost circuits.

### After waiting for a pause in typing

The search box now waits 250 ms after the last key before asking the database for matching values and properties
(`PatternSearchBar.LookupDelay`). Types, relationships and property names still show at once. The same test, on the 14-CPU
database with the image built from that change:

| Circuits | Lost | Search median | 95th | Slowest | Database CPU at peak | App memory at peak |
| --- | --- | --- | --- | --- | --- | --- |
| 200 | 0 | 30 ms | 62 ms | 187 ms | 203% | 0.8 GB |
| 300 | 0 | 31 ms | 72 ms | 253 ms | 336% | 1.3 GB |
| 400 | 0 | 33 ms | 68 ms | 208 ms | 500% | 1.9 GB |
| 500 | 0 | 36 ms | 75 ms | 151 ms | 613% | 1.8 GB |
| 550 | 0 | 44 ms | 131 ms | 328 ms | 795% | 1.8 GB |
| 600 | 4 | 49 ms | 189 ms | 1.3 s | 1,089% | 2.8 GB |
| 650 | 11 | 66 ms | 619 ms | 1.7 s | 1,072% | 3.0 GB |
| 700 | 3 | 63 ms | 231 ms | 623 ms | 950% | 3.0 GB |

Before the change 300 lost 68 circuits (95th percentile 847 ms) and the database was pinned at 1,200%. Now 500 is comfortable and
the database at 300 circuits is at about a quarter of the CPU it used. The suggestion query fell from 15,269 calls for 4,387
searches to about one per search (4,766 for 4,764), and its mean from 61 ms to 23 ms, because it no longer competes with
itself. From 600 the database is near its limit again (about 1,100% of 1,400) and the app holds 3 GB, so memory per circuit starts to matter
too. The ceiling on this PC moved from about 200 to about 550: 550 was clean, 600 lost 4 circuits (0.7%) and 650 lost 11
(1.7%). The 700 row came from a separate run that started with a restarted app, so the rows past 500 are not one smooth
curve, and the knee is somewhere between 550 and 700.

This is the best case for the change. The test types 120 ms a key, so a word is one lookup. Someone who pauses for more than
250 ms between keys, or who types slowly, still makes a lookup at each pause. The saving is smaller for them, and was not measured.

### Resources against architecture

| Lever | What it buys | Evidence |
| --- | --- | --- |
| More app CPU or memory | Nothing yet. One process held 300 circuits in 1.8 GB at under 240% CPU, and the app was never the limit. Thousands per process look possible but were not measured. | Measured to 300 |
| More database CPU | The clean ceiling moved from about 100 circuits on 4 CPUs to about 150 on 8 and about 200 on 14. Real, but less than proportional: each doubling bought about 1.4 times the users. | Measured |
| Postgres settings | The stock demo settings broke at 100 to 200. `max_connections` above the pool, and a larger `shared_buffers`, are free. The two were changed together, so which mattered more isn't separated. | Measured, confounded |
| Fewer suggestion lookups (wait for a pause in typing) | Done. It took the ceiling from about 200 circuits to about 550 on the 14-CPU database, with no new architecture. | Measured, for fast typists |
| Cache the schema, counts and suggestions per model | The model changes only on import, so they can be kept until a write. See "What it doesn't fix" above. | Estimated |
| Catch database errors in the page | A slow database would show a message instead of ending the circuit. It doesn't raise the ceiling, but it turns a collapse into a slow patch. | Observed failure, fix not built |
| More replicas of the app | Spreads circuits but not the database, so it doesn't help while the database is the limit. Needs sticky sessions, and a restart drops sessions. | Not measured |
| Read replicas of the database, or a separate search index for suggestions | The way past one database's CPU. Explore only reads, so reads could go to replicas, but nothing in the app routes them yet. | Not built |

So the architecture was not what stopped a few hundred people. A single Postgres was, and within it a query that ran on
every keystroke. Before the change, 200 people at one search every 10 s was comfortable on this PC and 300 was not. After it, 500 is
comfortable. Boosting the app tier changed nothing, boosting the database helped with diminishing returns, and the large gain
was less work per search. The
hard limits are the two the design chose: one Postgres that every circuit reads from, and a server round trip for every
keystroke. Past what one database can serve, the answer is read replicas or moving suggestions into a precomputed index, not
a different framework.

Not covered: the browser's own cost (it draws and runs scripts), writes alongside readers, row-security viewers (the demo's
`guest` sees the whole ArchiMate model), several replicas, and anyone typing slower than 120 ms a key or searching less
than once in 10 s.

## Timing a slow Explore load

Explore shows a thin bar over the canvas while it works (opening the page, applying a link or saved view, searching,
expanding). It appears only after 300 ms, so quick loads don't flash it. It logs where the time went, at Information level:

- `Explore first load took ...`: the schema, the history start, and the graph libraries, before any link is applied.
- `Explore restored N nodes and M links: query ... ms, draw and layout ... ms`: the database read, then the browser's
  fcose layout. A view saved with its layout pinned skips the layout, which `(positions pinned)` marks.

The table above times the queries only, so a slow load that is mostly "draw and layout" is the browser, not the database.

## What this does and doesn't show

- **Fine at this size:** expanding, drawing and searching. Expanding and drawing follow indexes, so they barely changed with
  16 times more links than the `rail` tier. The canvas is never the limit, because it only ever draws what's asked for, 100 at
  a time.
- **Not re-measured:** the generic store as it is now (see Results). Climbing's Insights queries (the `WITH` clause in `ClimbingInsightsSql`) are written for a logbook's size and have not been measured on a model this big.
- **Not tested:** writes, including how much the indexes slow them. Several users at once is measured above, for reads only,
  and a real server with real circuits under "Many circuits at once". The busiest stop
  measured is the busiest one named Zürich HB, so a stop with more links may exist.

## The everyday-use queries

Measured by hand in `psql` on 13 November 2026 against the same 3.6M nodes, not by the performance test:

| What | Time |
| --- | --- |
| Home: records added per month (`HomeRepository.GrowthAsync`) | 2.3 s. It reads every record, so the page draws first and asks for it afterwards. A model can hide it with `Home:Hide` |
| Home: recent records, changes, imports | Read the audit trail and import batches by id, so they don't depend on the record count |
| Cleanup: duplicate names across four types | 2.3 s |
| Cleanup: records with no links, across four types | 9.1 s, 67 ms for one small type. It is on demand, and a type narrows it |
| Path search: one level from 5,000 stops | 350 ms. Each level is capped at 5,000 records and 50,000 links, and the search says when it was cut short |

## Row security on the large sample

Measured on 14 November 2026 by hand in `psql`, on a copy of the sample (`swiss_rail_sec`, cloned with `CREATE DATABASE ...
TEMPLATE swiss_rail`, migrated, and given row security with the real `EnableAsync` script). Labels are made up: 12% of
nodes above the lowest level, 5% restricted to one department, 3% needing one project, and 1% of links above the lowest
level. Each query ran three times, with JIT off, and the table gives the median in ms. "Owner" is the table owner, whom
the policies don't apply to, so it stands for security off. "Wide" is a viewer who sees everything and "narrow" one
who sees about 80% of nodes. Parallel query was off for every run, because the container's shared memory is too small for it.

| What | Owner | Wide viewer | Narrow viewer |
| --- | --- | --- | --- |
| Node counts by type | 422 | 2,700 | 2,050 |
| Name contains, within a type | 50 | 75 | 57 |
| Free text, first 100 | 22 | 1 | 1 |
| Expand a hub stop, first 100 links | 0 | 1 | 1 |
| Links of that stop, counted | 0 | 1 | 1 |
| **First 100 of a type, by name** | **1** | **0.7** | **0.9** |

Expanding, counting a stop's links and searching are unaffected, because they follow indexes and the policy is a cheap filter.
Two things are not fine for a restricted viewer:

- **First 100 of a type, by name** went from 1 ms to about 1 s (7 s cold) with the first version of the policy. It wrapped the
  viewer's settings in `(select ...)`, which hides them from the planner; it guessed almost no row passed, and chose to read the
  whole table and sort it. The node policy is now unwrapped, so the planner reads the settings while planning. Measured again
  the same way: 0.5 to 1 ms for both viewers, using the index. Databases that already have security on get the new policy
  when security is switched on again (`model security on`).
- **Node counts** are 3 to 6 times slower (about 2 to 2.7 s after the change, up from 1.5 to 1.8 s), since the count has to test
  every row, now reading the settings for each. It's a full scan either way, and the unrestricted figure comes from a cheaper path.
  Name-contains in a type went from about 36 to about 57 ms for the same reason.

Not covered: the app's own queries with a viewer (these are the views' shapes by hand, not `GraphRepository`), several users
at once, writes, and hidden fields (those are masked in code, so they cost nothing in the database). The labels on links are
few, so a model that labels most links will cost more on expand.

## Per-record property labels

A record can carry a label on one property (`node_property_label`). The extra read is one primary-key lookup for the records a
page returns: about 1 ms for 100 rows, and 9 to 26 ms for a 5,000-row read. A model with no overrides skips it entirely, and
filtering and search stayed within noise. Only while overrides exist, SQL that reads values uses a derived table with the hidden
keys removed (`props - failing keys`) and the stored search column is bypassed for a secured viewer, so those queries lose their
text index until the overrides are removed.

## Property refresh

Measured on 7 December 2026 by hand in `psql`, in a scratch database of the `linkbase-samples` container (since dropped), with
`node`, `refresh_state` and its `next_due_at` index shaped like the real ones: 1,000,000 records of one type with one refreshed
field, half of them due. The runner's claim (take the 25 oldest due rows, push each out by the two-minute lease, in one
transaction) ran in about 1 ms, using the `next_due_at` index and primary-key lookups, and stayed that fast with 500,000 rows due,
because it reads 25 rows in index order and never the table. Making the million rows took about 2.5 s for `node`, about 4 s for
`refresh_state` and 0.3 s for the index. This is the due query alone, not a full pass: the cost of a pass is the calls to the source,
which `PerSecond` limits (2 a second by default, so a million records at `1d` needs about 12 a second, and the Refresh page warns
when the rate is too low for the period). The Refresh page's counts group `refresh_state` by field, which reads every row of it, so
it takes a second or so at a million rows; it is read when the page opens, not on a timer.

### Calling a source

Measured on 7 December 2026 with the ArchiMate demo in Docker (14 CPUs and about 7.5 GB, with Postgres, the app and the source all on
one PC): all 4,552 application components of `archimate` refreshed by `refresh run`, with `PerSecond` 1000, from a small threaded
stand-in server that waits a set time before answering. The time is the stand-in's, from the first call to the last answer. One run
of each, so read them as sizes, not exact figures.

| Source takes | `Concurrency` | Values | Time | Calls a second |
| --- | --- | --- | --- | --- |
| 50 ms | 4 | unchanged | 117 s | 39 |
| 50 ms | 16 | unchanged | 29 s | 156 |
| 50 ms | 50 | unchanged | 11 s | 424 |
| 50 ms | 100 | unchanged | 7 s | 629 |
| 50 ms | 100 | all changed | 9 s | 538 |
| 500 ms | 4 | unchanged | 691 s | 7 |
| 500 ms | 16 | unchanged | 158 s | 29 |
| 500 ms | 100 | unchanged | 27 s | 170 |
| none | 100 | unchanged | 6 s | 712 |

- Asking about all 4,552 once a minute needs 76 calls a second. The default `Concurrency` of 4 doesn't reach it (39 a second at
  50 ms); 16 does at 50 ms, and a source taking 500 ms needs more than 16.
- With few calls at once the rate is about half of `Concurrency` divided by the source's time (39 against 80 at 4 and 50 ms): rows are
  claimed and written a batch at a time, and no call is in flight while that happens.
- The app and database topped out around 700 calls a second here.
- The HTTP client logs four lines at Information for every call, about 18,000 lines for one pass of this size. Turning them down
  (`Logging:LogLevel:System.Net.Http.HttpClient` = `Warning`) made little difference to the time (7.2 s to 6.8 s).
- This measured `refresh run`, which asks everything in one go. The scheduled pass uses the same code every 30 seconds, but wasn't
  measured on its own.
