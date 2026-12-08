# Read-path audit (2026-12-07)

> **Audit record.** What was found on 7 December 2026 and what became of each finding. The rule for new work is in
> `CLAUDE.md`, and how each table is protected is in `RowSecurity.Tables`.

The question: can anything show a person something about records they aren't allowed to see? The rule it is judged against:
what a person may **do** (administrator) says nothing about what they may **see**.

## Why there is no single pipe

Two separate mechanisms protect reads, and only the first is a pipe.

1. **Row security** (the database). Policies on `node`, `node_link`, `external_ref` and `node_property_label`, applied to
   every connection that Entity Framework opens for the app. Anything read from those four tables is filtered, whoever
   wrote the query.
2. **Everything else** (the code). Other tables hold copies of record data or facts about records: history, imports,
   refresh state, attachments, notifications, link counts. They have no policy. Field masking is not in the database at
   all. Each repository has to remember to filter, and some don't.

So the cause is more than a few forgotten tables: nothing made a new table or a new query declare how it is protected.

**Since (2026-12-08).** `change` holds old and new values, so a single read that forgot to filter it would have leaked them.
It now has a row policy: an entry about a record or link is readable only with it, and one about something since deleted is
not readable at all, which is the rule `HistoryRepository` already applied. Entries about the model or an import point at no
record and are still filtered in code, as are `change_set`, `justification` and the other tables marked so in
`RowSecurity.Tables`. A viewer can no longer change or remove an entry. With part of a change hidden, a viewer can't count the
rest, so each change set keeps its own count; without it, Home would have shown the reason of a change that was partly about
a hidden record (a test proved this before the count was added).

## Findings

*Proved* means a test failed on the old code. *Read* means found by reading the code, and still to be proved by a test.

| # | What can be seen or done | Where | Evidence | State |
| --- | --- | --- | --- | --- |
| 1 | Importing ran as the database owner: change hidden records, add labels not held, learn of hidden links | Staging, commit, CSV link check | Proved | Fixed |
| 2 | The Model page counts every link, hidden ones included | `ModelEditor.OutlineAsync` reads `link_definition.links` | Proved | Fixed |
| 3 | Home lists every recent change with its reason and how many things it touched | `HomeRepository.RecentChangesAsync` | Proved | Fixed |
| 4 | "As of" on Explore puts back old values of fields masked from the viewer | `TimelineRepository.AsOfAsync` | Proved | Fixed |
| 5 | Reverting a change can name a masked field's current value in its refusal | `ChangeReverter.RevertUpdateAsync` | Read | Fixed: refused, with a test |
| 6 | Undoing a deletion brings the record back without the label it had | `ChangeReverter.RevertDeleteAsync` | Read | Fixed: refused for anything labelled, with a test |
| 7 | Anyone who can open a review address sees the staged file's rows and notes, whoever staged it | `ImportStagingService.GetAsync`, `RecentAsync`, `ReviewAsync` | Proved | Fixed |
| 8 | An update review shows the current value of a masked field, and an import can overwrite one | `ImportStagingService` review and commit, `CsvImportService` | Read | Fixed, with a test |
| 9 | A watcher is told of a hidden link, or of a link to a record they can't see (its kind, not its name) | `WatchRepository.NoticesAsync` | Read | Fixed, with a test |
| 10 | The climbing logbook ignores field masking | `LogbookRepository` | Read | Fixed, no test of its own |
| 11 | Home lists recent imports with their source addresses; only the page decides whether to show them | `HomeRepository.RecentImportsAsync` | Read | Fixed |
| 12 | Refresh state of a record is read without checking the record | `RefreshRepository.ForRecordAsync` | Read | Fixed: row policy and field policy |
| 13 | The viewer's database role may read `api_key` and `data_protection_key`, though nothing asks it to | `RowSecurity` grants everything in `public` | Read | Fixed: grants are listed per table |
| 14 | History of a relabelled record names labels the viewer may not hold | `HistoryRepository` | Read | Fixed, with a test |

## Checked and found filtered

Records, record lists, search, graph queries and pattern search, the read API, saved views (each person's own), Cleanup,
Timeline's list, Home's record counts and growth, attachments (checked in code against the record and the file's label),
record and link history values (masked in code), live link counts on Explore for restricted viewers.

## Deliberately outside row security

Command line (`model load`, migrate, setup, ascent import), the refresh runner, health checks, data protection keys, API key lookup (before
anyone is known), the account page's read of model settings, and change hooks. **A change hook receives every change** with
record ids and field names, so an external hook is trusted as much as the database is.

## Not leaks, but worth knowing

- Deleting or merging a record fails if something hidden still links to it, which reveals that something does.
- **Editing the model from a partial view** changed or checked only the rows the editor could see, so hidden records could
  be left with an old name, an orphaned value or breaking a new rule. Fixed (2026-12-08), proved by a test first: such an
  edit is refused unless the editor sees every record of the type or link of the relationship (SEC-22). The refusal shows
  that something hidden exists, but not how many or what it holds.
- **Field masking and the model editor.** A rename left behind the locks records had on the field, so the value was
  unmasked; history and "as of" showed a masked field's old values once it was renamed or deleted; and a refused type
  change quoted values masked from the editor. Fixed (2026-12-08), each proved by a test first (SEC-23).
- **A hidden value in a record's name.** The model editor let a name template use a labelled or locked field, and a field in
  a template could be locked, though names are never masked. Fixed (2026-12-08), proved by a test first (SEC-24). Model
  files already refused a labelled field. Templates, locks and names made before are not repaired.
- **A hierarchy by a hidden field** let a refused link name the levels of records to someone who couldn't see them. Fixed
  (2026-12-08), proved by a test first (SEC-25). Hierarchies and locks made before are not repaired.
- An import that collides with a hidden record's key skips it, so the count shows the key is taken.
- Under row security, derived records (trips) and hierarchy checks work only from what the person triggering them can see.
  That is a correctness problem, not a disclosure.

## Plan

1. **Closed by default.** The viewer's role gets only what it needs. Tables holding record data get a policy where one can
   express the rule.
2. **A test that makes every table declare itself**: protected by policy, holding no record data, or filtered in code with
   the reason. A new table fails the build until someone decides.
3. **A restricted viewer against every page and API route**, looking for a hidden record's name or value anywhere in the
   output. This catches the next forgotten query, which a list of tables can't.
4. Fix the findings above, each with a failing test first.
