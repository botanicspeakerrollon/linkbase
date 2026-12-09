# Linkbase — Requirements Specification

Status: **Draft**, derived from the current build (revised 2026-12-04). Document owner: n/a (single maintainer).

This is a formal requirements specification in the IEEE/ISO 29148 tradition, scaled down to one maintainer's needs: numbered,
testable requirements with a priority and a status, rather than prose. [reference.md](reference.md) describes what the
product *does*, feature by feature, for a reader; this document says what it is *required* to do, for traceability against
tests and against the plans in [history/](history/). It describes the app as built: each requirement was checked against the
code, and one that no longer matches is reworded or Withdrawn, not left standing. Where this file and the app disagree, the
app is right and this file is a bug.

## Conventions

- **Requirement ids** are `<AREA>-<n>`, stable once assigned. A requirement is never renumbered, only retired (marked
  Withdrawn, never reused).
- **Priority**: **M**ust (the product doesn't make sense without it), **S**hould (expected, deferrable), **C**ould (nice to
  have).
- **Status**: **Met** (built and covered by a test), **Partial** (built with a stated gap), **Planned** (agreed, not built),
  **Deferred** (set aside on purpose — see [1.5](#15-out-of-scope-for-now)), **Withdrawn** (no longer required, and the id is
  never reused).
- "Shall" is a binding requirement. "Should" inside a requirement's text is a recommendation within it, not a lower priority
  (priority is the separate column).

---

## 1. Introduction

### 1.1 Purpose

Linkbase lets someone with no query language and no graph database see how their own data connects — people, projects,
suppliers, a transport network, a climbing logbook — and edit it safely. This specification fixes what "safely" and "lets
someone... see" mean in testable terms, for the one app and one database design described in `CLAUDE.md`.

### 1.2 Scope

One ASP.NET Core / Blazor Interactive Server app, one Postgres instance holding one database per model. In scope: the
generic data model and its pages (Explore, lists, records, import, the model editor, home, timeline, cleanup, history, saved
views, watching, attached files, Quick-find, the guide), the climbing domain module (logbook, insights, trips, importers),
sign-in and label-based row and field security, change events and the read API for other systems, the operational
requirements to run one instance, and the demo (one command, and on Azure).

### 1.3 Intended readers

The maintainer, when changing behaviour and deciding what a test should check; anyone reviewing a change against what was
agreed; future-self deciding whether a gap is a bug or a known limit.

### 1.4 Definitions, acronyms

See [reference.md Appendix D](reference.md#appendix-d-glossary) for **model**, **record/node**, **link/edge**,
**relationship**, **pattern**, **hook**, **domain module**. Additionally here: **SRS** = this document. **LLM** = the
model, Anthropic or OpenAI-compatible, that reads text for Read text and Ask.

### 1.5 Out of scope for now

Deliberately not required by this version, and not to be treated as a defect:

- Roles beyond one administrator claim, and a provider's group overage, which needs a custom claims provider (**SEC-14**,
  **SEC-16**; see [security-design.md](history/security-design.md)).

### 1.6 References

`CLAUDE.md` (architecture and working rules); [reference.md](reference.md) (feature-by-feature description);
[models.md](models.md), [schema.md](schema.md), [audit-history-plan](history/audit-history-plan.md),
[security-design.md](history/security-design.md), [security-roadmap.md](history/security-roadmap.md),
[change-hooks-plan](history/change-hooks-plan.md), [operations.md](operations.md), [performance.md](performance.md), [deploy/README.md](../deploy/README.md) and
[deploy/azure/README.md](../deploy/azure/README.md).

---

## 2. Overall description

### 2.1 Product perspective

Self-hosted. The app is the only writer of its databases; nothing else may write `node`, `node_link` or the history tables
directly; other systems learn of changes through change hooks and read through the API (INT-\*), never
from the tables. Postgres is the only external dependency the app needs. Each of the others is optional: an LLM provider
(Anthropic or an OpenAI-compatible server, for Read text and Ask), an OpenID Connect provider (SEC-14), a directory API
for grants (MOD-6), a destination for attached files (INT-6) and an OpenTelemetry collector (OPS-8).

### 2.2 User classes

| Class | Wants | Representative needs |
| --- | --- | --- |
| **Owner/user** | Explore, edit and import their own data without learning a query language | FUN-\*, UI-\* |
| **Operator** (may be the same person) | Run, back up and upgrade the instance | OPS-\*, maintains `CLAUDE.md`'s rules |
| **Viewer** (on a model with row security on) | See only what their grants allow, and not be able to tell what is hidden | SEC-\* |
| **Demo visitor** | Try the app on example data with nothing to install, or at a hosted address | DEM-\* |
| **Builder of a new model** | Stand up a model from their own CSVs with no code | MOD-\* |

The stored data belongs to the instance, not to a person (**ASM-1**), and several people can use one instance. With sign-in (SEC-14), each sees what
their grants allow (SEC-\*), has their own saved views and watches, and is named on the changes they make (HIS-9).

### 2.3 Assumptions and dependencies

- **ASM-1.** The data in a model's database belongs to the instance: records, links, import batches and justifications have
  no owner, and signing in changes what is *visible* (SEC-\*), not who owns it. What belongs to a person is held under their
  signed-in id: saved views, watches and notifications, API keys, and the name on a change
  (HIS-9) or an import.
- **ASM-2.** Postgres is reachable and migrated before the app serves traffic other than `/health/*`.
- **ASM-3.** The LLM provider may be unconfigured (no `Anthropic:ApiKey`, or no `Llm:Model` with `Llm:Provider` set to `openai`); features that need it (Read text, Ask) are then unavailable, not broken.
- **ASM-4.** A model's database holds only that model's data; the app never joins across two models' tables.
- **ASM-5.** The person pasting or fetching text for Read text has the right to use it under copyright and any site's
  terms; the app's job is only to avoid storing more than facts (REQ **IMP-8**).

### 2.4 Constraints

- **CON-1.** No lazy loading, no scoped `DbContext` held across a Blazor circuit (`CLAUDE.md`).
- **CON-2.** Foreign keys never cascade.
- **CON-3.** Raw SQL is permitted where EF can't express the work or is too slow at it (such as graph and recursive queries,
  the audit writer, row-security policies and bulk writes), and only inside repository and service classes (MNT-1).
- **CON-4.** The container image runs under OpenShift's restricted SCC (arbitrary UID, read-only root FS).
- **CON-5.** Warnings are build errors; MudBlazor v9's analyzer rules apply.

---

## 3. Functional requirements

Each requirement is independently testable. "Record" and "link" are as defined in §1.4.

### 3.1 Data model (DAT)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| DAT-1 | M | The system shall represent domain data as typed records and named, directed relationships between them (a graph), never as free-form rows with no type. | Met |
| DAT-2 | M | Every record shall belong to exactly one model, and no relationship shall be creatable between records of two different models. | Met |
| DAT-3 | M | A record's identity (id) shall be derived from its type and key and shall not change when the model is reloaded, so that saved canvases and external references survive a reload. | Met |
| DAT-4 | M | A field shall be one of: text, number, date, boolean, choice (≤ 50 options), list of text, or image (DAT-10); a field may be declared `required` and/or `multiple`. | Met |
| DAT-5 | S | A relationship may declare a maximum number of links per source record (`max`), enforced on every write path (form, link dialog, import commit). | Met |
| DAT-6 | S | A relationship may carry its own values ("link attributes"), distinct from either endpoint's fields; a search may filter on them (and Ask may use that), and a CSV re-import may update them. | Met |
| DAT-7 | S | A type's records may be constrained to a hierarchy (levels, parent relationship, which level may sit under which), enforced on create, link, edit and import commit. | Met |
| DAT-8 | C | A type's name may be computed from a template over its own fields, so the record's name need not be entered separately. | Met |
| DAT-9 | C | A type's fields may be put in named groups, shown as headings on the record page, the form and Explore's panel. | Met |
| DAT-10 | S | An `image` field holds one address, an `http` or `https` one or a path on the app's own site such as `/img/logo.svg`, and any other value (`javascript:`, `data:`, `file:`, spaces, over 2,000 characters) is refused by the form and CSV import. The record page and Explore's panel draw it as a picture linked to the full-size image, loaded lazily with no referrer; a stored value that isn't a safe address is shown as text and never put in a `src`. Lists and exports show the address. | Met |
| DAT-11 | C | A relationship may name its inverse (`inverse` in the model file, "Inverse name" in the model editor), such as EMPLOYS for WORKS_FOR. Links are still stored once, in one direction; the inverse is only the name the other end reads. The record page, Explore's relationship menu and pattern builder, the trace and the link dialog show it in place of `← WORKS_FOR`, and the API gives each link group a `name`. A name has one inverse, shared by every relationship with that name; an inverse may not be another relationship's name or inverse; an inverse equal to the name means it reads alike both ways (`WORKS_FOR ↔`). A relationship with no inverse reads as before. The example consultancy and ArchiMate models name inverses. | Met |

### 3.2 Exploring and searching (FUN)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| FUN-1 | M | The system shall let a user build a multi-step graph search (type, filter, relationship, type, …) without writing a query language, through guided suggestions. | Met |
| FUN-2 | M | The system shall render search results as an interactive node/link diagram and, interchangeably, as a table of the same result or as cards (one per record, showing only its non-empty fields). | Met |
| FUN-3 | M | A node already on the canvas shall not move when further nodes are added by expansion (dragging a node is the one exception: its linked nodes follow it a few hops, like springs). | Met |
| FUN-4 | S | The system shall let a user ask a question in natural language and shall convert it to a graph search pattern, which the user can read and edit before it runs. | Met |
| FUN-5 | M | A natural-language answer (FUN-4) shall be rejected, with no search performed, if it names any type, field, relationship or direction the model does not have, or exceeds 7 steps, 6 conditions on a step or 100 characters in a value. A question is at most 300 characters, and only it and the model's type, field and relationship names shall be sent to the provider. | Met |
| FUN-6 | M | A natural-language answer shall be rejected if any filter value it introduces is not present in the question text. | Met |
| FUN-7 | S | The system shall compute count, sum, minimum, maximum and average for every numeric field across a search's matches, on request. | Met |
| FUN-8 | S | The system shall find the shortest connecting path, in either direction, between two chosen records, up to a bounded number of hops (6 by default), and shall say when it stopped searching through a high-degree node rather than claim there is no path. | Met |
| FUN-9 | S | The system shall list every change made, since a chosen date, to a record, to the records linked to it, and to those links (up to 500 entries), and shall list a selected link's own changes under its values. | Met |
| FUN-10 | S | The system shall let a user view the graph as it existed on a past date, using only data already captured in the audit trail, and shall not claim completeness for a record deleted since or a link that predates audit capture. | Met |
| FUN-11 | S | The current search, canvas contents (up to 150 nodes; beyond that only the search is kept and its first page of matches reopens), expansion filters, graph, table or cards choice and totals state, and a record list's search, sort and filters, shall be encodable in the page's own address (at most 8,000 characters; a longer one is ignored), so it can be reopened or shared by URL. Whatever the address names shall be checked against the model before use. | Met |
| FUN-12 | C | A named "view" (a page's address state, for Explore or a record list) may be saved, reopened, replaced by saving under the same name, deleted, and optionally pinned to the home page. Views are each person's own (by the signed-in user's id): nobody sees, replaces, pins or deletes another's, and with nobody identified, as in a deployment with no sign-in, they share one list. A saved Explore view may also pin the canvas's node positions ("Keep nodes exactly where they are"), so reopening it places the nodes where they were instead of laying them out afresh. | Met |
| FUN-13 | C | ~~A named "scene" (canvas layout only) may be saved and reloaded.~~ | Withdrawn — there is no separate scene; a layout is saved as a view with its positions pinned (FUN-12) |
| FUN-14 | S | The canvas's nodes and links shall be exportable as CSV (nodes), CSV (links), combined JSON, or a PNG image. The nodes CSV shall have a column for every field the model defines for the types shown that the viewer may see, even when no node has a value, so it can be filled in and imported again. The `id` column (and the links CSV's `source_id` and `target_id`) holds the record's key alone, with no `type:` prefix, so the file imports back cleanly. | Met |
| FUN-15 | C | The selected node's own page shall open from Explore by keyboard (`o`), in the same tab or, with `Ctrl+O`, a new one so the graph stays as it is. | Met |
| FUN-16 | C | A natural-language question about "the most" of something shall be answerable as a ranking: the records of one type with the most distinct linked records of another, counted in the database over every match of the search, shown with a plain-words description, kept as a visible, editable part of the search phrase, and addable by hand by typing "rank" once the phrase has two steps. A search with no ranking shall look and behave as before. | Met |
| FUN-17 | C | A ranking shall be able to use more than a count of different records: a count of every match with repeats included, or the total, average or highest of a number field of the counted type, listed biggest first or smallest first (among records with at least one match). The choice shall be a visible part of the ranking in the search bar, in the plain-words sentence and in the panel heading, shall be set from a question by Ask, and shall be checked against the model so only a real number field is used. A ranking with no change shall behave as before. Absence ("none") and branching patterns are out of scope. | Met |
| FUN-18 | S | The system shall follow a selected record's links level by level as a tree ("Trace"): downstream, upstream or both ways, optionally for chosen relationships only, 1 to 4 levels (2 by default), 50 links per record with *Show more* for the rest, a count of the links beyond each record (stopping at 100+), a record already above it in the tree left out so loops end, and keyboard navigation of the tree. What the tree shows shall be drawable on the graph (up to 500 records). | Met |
| FUN-19 | S | Expanding a node shall add at most 100 neighbours at a time with *Show more* for the rest, and may be limited to chosen relationships or to a property condition; links may be labelled with their own values; the zoom shall be kept. | Met |
| FUN-20 | S | A model's types may carry a colour, an icon and a caption that Explore, the lists and Quick-find use; typing `graph` shall show the model itself (types as nodes, relationships as links). | Met |

### 3.3 Records and editing (REC)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| REC-1 | M | Every type defined in a model shall automatically get a list page and a record page; no code shall be required to view or edit a generic type's records. The list pages shall be linked from a collapsible *Records* group in the rail, shut unless the current page is one of them, so a model with many types leaves the rail usable. | Met |
| REC-2 | M | The record list shall show 50 records a page and support free-text search over the record's name and values, per-field filtering (contains for text and lists, one value for choices and booleans, a range for numbers and dates), and sorting by any shown field (a column heading goes ascending, then descending, then back to unsorted), with blank values last. | Met |
| REC-3 | M | Creating or editing a record shall validate every field against its declared type and `required` flag before saving; an invalid save shall be rejected with the reason and nothing partially written. | Met |
| REC-4 | M | A record that still has any link shall not be deletable; the system shall say that links must be removed first. | Met |
| REC-5 | S | Creating a record that requires a link to another type shall allow creating that other record inline, in the same unsaved form, recursively, with the whole tree saved in one transaction or none of it saved. | Met |
| REC-6 | M | A field or type a domain module owns shall not be editable, addable or deletable through the generic forms or CSV import. | Met |
| REC-7 | S | Two or more records may be merged: the kept record retains its own values, gains values it lacked from the others, inherits their links and external references, and the others are deleted, in one transaction with a history entry saying what went where; a merge that would violate DAT-5 or DAT-7 shall be refused with no change made. | Met — a merge cannot be reverted |
| REC-8 | M | A record page shall show every value, every link grouped by relationship in either direction (25 per group, with a count), the record's identifiers in other systems, and its history. | Met |
| REC-9 | S | A new record's key shall be made from its name unless given, and shall not change afterwards. Fields with `multiple` and lists shall be entered one per line. | Met |

### 3.4 Import (IMP)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| IMP-1 | M | The system shall import records and links from a CSV file, guessing type, key, name and link-end columns, with every guess correctable before import. | Met |
| IMP-2 | M | A CSV or text import shall support "check" (report what would happen) separately from committing, with nothing written during check. | Met |
| IMP-3 | M | A CSV or text import shall support staging for review: the user may exclude individual items before committing, and may discard the whole batch with no effect. | Met |
| IMP-4 | M | Every committed import shall be undoable, and undoing shall restore the pre-import state except where doing so would discard a later, independent change — which shall instead be listed to the user, with the import left committed. | Met |
| IMP-5 | S | A CSV import may update, rather than skip, a record whose key already exists, changing only the fields the file actually provides (an empty cell never clears a value), and shall record each changed field in the audit trail; it needs history on. It may likewise update a link's own values, but only where the two records are linked that way exactly once. | Partial — a link file still needs a real key column on both ends, and Read text updates records only (**IMP-11**), never links |
| IMP-6 | S | The system shall let an administrator (SEC-15) build a new model directly from a set of CSV files with no hand-written model file, inferring types (named from the file), keys, fields and links, with every guess correctable before a no-write check. The model shall get a database of its own, made and migrated on the spot and recorded in the default model's `user_model` table, and the database shall be dropped again if the import fails. Each file's records and then links shall be one undoable import. | Partial — no hierarchies or link values from the files; the model editor (**MOD-4**) covers the rest afterwards |
| IMP-10 | S | A CSV file (comma or semicolon, up to 100 MB) shall be importable as records of one type or links between records already there, with types guessed from the first 1,000 rows; a row with no key column may be identified by name instead. List values split on `\|`. | Met |
| IMP-7 | S | Text pasted or fetched from a web page may be read by an LLM to propose records and links of the current model's types; every proposed name and value shall be verified against the source text before being kept, and anything not verified shall be dropped and reported. | Met |
| IMP-11 | S | Reading text may update, rather than skip, a record already here, unless the user unticks *Update records that are already here* (ticked to begin with; a model without history must untick it). Only a record with exactly the same name (ignoring case and spacing) is updated, never one that is merely similar; only the values the text gives that differ change, each is shown in the review before anything is written, and each is recorded in the audit trail so undoing the import puts it back. It needs history on, and it never updates links. A type a domain module watches (in climbing: Area, Crag, Route and Ascent) is updated like any other: the module's hooks set the fields it keeps, such as a route's grade rank, and are told afterwards. A *notes* field is appended to, not replaced, and a note already written is not repeated. A *notes* field is the one text value that need not appear in the text, because it is a brief summary in the model's own words, still capped at 200 characters. | Met |
| IMP-8 | M | An import from text shall store only extracted facts and a brief, paraphrased summary with the source address; it shall never store the source page's full text. | Met |
| IMP-9 | M | Reading text or asking a question (FUN-4, IMP-7) shall be disableable by configuration, and shall be unavailable (not merely hidden) when no model provider is configured. The provider is Anthropic or any OpenAI-compatible server, chosen by configuration, and a further provider is added by one client class and one entry in `LlmProviders` (`models.md`). | Met |

### 3.5 History and audit (HIS)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| HIS-1 | M | Every creation, edit, deletion and link change to a record shall be written to an append-only audit trail in the same transaction as the change itself. | Met |
| HIS-2 | M | A manual change shall require a brief reason before it is saved, unless the model has explicitly made the reason optional. | Met |
| HIS-3 | S | A model may disable history entirely; doing so shall not retroactively remove history already recorded. | Met |
| HIS-4 | S | A single manual change (a field edit, a link add/remove/edit, a record creation, or a record deletion) shall be revertible from its entry in the record's history, and reverting a creation shall also remove the links it was created with, but be refused if the record has gained a link since; the revert shall itself be logged ("Reverted change #n") and shall run the same validation and module hooks as any other change. Bringing back a record or link that had a security label, reverting a value masked from the person, or, with row security on, reverting a change part of which is about a record or link the person can't see or one since deleted, shall be refused. | Met — reverting a deletion has no button, because a deleted record has no page |
| HIS-5 | M | A revert shall be refused, with no change made, if the state it would restore no longer matches what the audit trail recorded as "before" (something changed again since). | Met |
| HIS-6 | C | A change set spanning more than one record (an import, a correction, a derived rebuild, a merge) shall be revertible as a unit. | Planned — a revert of such a change is refused with the reason; import undo (IMP-4) is the current substitute |
| HIS-8 | S | A save, delete or link shall record a justification of kind manual, import, derived or correction, with a brief note (up to 500 characters) and an optional source (an address, a kind and a comment); a model file may list the source kinds on offer. | Met |
| HIS-9 | S | A change shall record who made it (the signed-in person's id, as the model's security grants name it), and an import batch who ran it, and the record's History shall show it. A change made with nobody identified, or before this was recorded, has no one named. | Met |
| HIS-7 | S | An import's record creations shall be represented by the batch's own entry rather than one audit row per created record, so that an import of millions of links does not write millions of audit rows. | Met |

### 3.6 Models and extensibility (MOD)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| MOD-1 | M | A new model shall be definable without writing application code, via a declarative model file (types, fields, relationships, sources). | Met |
| MOD-2 | M | Loading a model file shall validate the whole file before writing anything, and shall report every row or record that fails, not only the first. | Met |
| MOD-3 | S | Domain-specific behaviour (derived fields, derived records, custom pages, custom importers) shall be addable by implementing one documented extension point (`IDomainModule`) without modifying generic code; what a module adds is set out in MOD-9 to MOD-17: record hooks (MOD-9 to MOD-12), pages (MOD-13), data (MOD-14), importers (MOD-15), commands (MOD-16) and presentation (MOD-17). | Met |
| MOD-4 | C | A model's types (with colour and icon), fields (description, group, required, a choice's options; rename; change of type between text, number, date, yes/no and choice; delete, discarding values only on a second confirmation), relationships (add, rename, delete, required, `max`), link values and hierarchy rules shall be editable from within the app once the model exists, without re-loading the model file (which would discard data entered since). A change the existing records or links can't satisfy shall be refused with the reason, as shall one the editor can't see enough to make (SEC-22), and each change shall be one transaction written to the history. Only an administrator (SEC-15) shall be able to make a change; anyone may read the model. | Partial — no bulk edit, and a type can't be renamed |
| MOD-7 | S | Several models shall be usable side by side, each in a database of its own with no links between them: the rail's switcher (hidden when there is one model) shall change the current model, `/model/<key>` shall switch directly, and the choice shall be remembered in a cookie for a year. | Met |
| MOD-8 | M | A model file shall be loadable, and a model's security switched on or off, from the command line (`model load`, `model security`), and migrations shall be applied by a separate `model migrate` command; a load shall replace the model's generic data in one transaction. | Met |
| MOD-5 | M | A field or type a domain module owns (MOD-3) shall not be alterable through MOD-4's editor. | Met |
| MOD-6 | S | A model file may declare security parts (level, any-of, all-of) with their names, the ordered levels, the CSV columns that label rows, field labels, and where each part's grants come from (the model file, a directory API, sign-in claims, or code). It shall not set default labels for records or links (SEC-19); one that does is refused. | Met |
| MOD-9 | S | A domain module shall be able to register a record hook (`IRecordHook`) naming the types it watches. A hook shall run only for a model that lists the module under `Domains`, and shall not run when a model file is loaded (MOD-8) or for the module's own writes, so a module can't trigger itself. | Met |
| MOD-10 | S | Before a record of a watched type is saved, by the edit form, an inline create or the CSV import, a hook shall be able to set the fields its module owns, in the same transaction as the save; setting a field the module doesn't own shall fail rather than be ignored. Those fields stay protected from hand editing (REC-6, MOD-5). | Met |
| MOD-11 | S | Once changes to watched types are saved, a hook shall be given every change one action made (records created, updated or deleted with their values before and after, links added, removed or edited once for each end) and the id of the change set that logged them, so it can keep derived records up to date and trace its rebuild to its cause as one `derived` change (HIS-8). A hook runs in the app and can't refuse a change. | Partial — it runs in memory after commit, so a restart before it finishes loses the rebuild; INT-1 (change events) is the durable route |
| MOD-12 | S | When a model reads text (IMP-7), a hook's module shall be able to add what it knows about its types to the extraction prompt, and to remove any value it can tell is wrong from each record read, with a warning for each; the generic checks (a name or value not in the source text) run first and a hook can't loosen them. | Met |
| MOD-13 | S | A module shall be able to add its own pages, with entries in the navigation rail and quick find. The entries shall appear only for a model that lists the module under `Domains`, and a module page shall read through repositories as the viewer (SEC-2), never through a context of its own. | Met |
| MOD-14 | S | A module shall add no tables or views to a model's database. What it keeps shall be records and links of the generic store, with the types and fields it derives owned by the module (MOD-5, REC-6) and any derived records written through the generic derived-record writer, so history (HIS-8) and security apply to them as to any record. | Met |
| MOD-15 | S | A module shall be able to add its own ways of importing as tabs on the Import page, for models that list it. A way that sends text to the language model shall be hidden when reading text is disabled (IMP-9). A module's file importer shall commit one undoable batch for each file (IMP-4), shall be re-runnable without duplicating records, and shall bring the module's derived records up to date, since hooks don't run for the module's own writes (MOD-9). The module names the sources its importers record on batches and external ids, and the generic pages show those names (Home's recent imports, a record's ids elsewhere) without knowing the sources. | Met |
| MOD-16 | S | A module shall be able to add command-line commands, offered each command line before the app starts and ignored when they aren't its own, so a module's batch work (such as a bulk import) runs without the web app. | Met |
| MOD-17 | C | A module shall be able to set how its types look and are found, without changing generic code: the colour, icon and shape of its types in Explore, types whose name is another record's (so free-text search skips the name instead of matching every one), properties too long to suggest in search, and a page in the user guide linked from its front page for models that list the module. | Met |
| MOD-18 | S | A model load shall require of a CSV file only the columns something depends on (the key, a named name column, a link's two ends, required fields and label columns), shall leave any other field it has no column for empty, and shall warn naming each such file and field. | Met |

### 3.7 Navigation and keyboard (UI)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| UI-1 | M | Every common action shall be reachable from the keyboard alone, without the mouse. | Met |
| UI-2 | S | A single shortcut (Quick-find, `Ctrl K`) shall jump to any record, page, or per-type list from anywhere in the app, including while a text field has focus, and shall start creating a record of any type that is not derived by a module ("Add *Type*"). Records match by name; pages and actions match on every word, those starting with the text first. | Met — adding is the only action |
| UI-6 | S | Keys shall work as follows, and be ignored while typing in a field except where stated: `g` then `h`, `e` or `1`–`9` go to Home, Explore or the nth rail item; `/` focuses the page's search or first field; `?` opens the shortcut list; `g n` goes to Notifications. Pages add their own keys (Explore: `t` `x` `s` `v` `a` `f` `c` `n` `p` `e` `w` `r` `d` `o` `Ctrl O` `Delete` `Esc`; Cleanup: `d` `u` `m` `r`; a record: `w` `u`; Notifications: `m` `u`; Model: `t` `r` `s`). While a dialog is open only it reacts. | Met |
| UI-3 | M | The in-app help for keyboard shortcuts and the actual key handling shall be driven from one shared list, so they cannot disagree. | Met |
| UI-4 | S | The home page shall show the database's status first (unreachable, or migrations pending and what to run), then the pinned views, a chip per type with its record count, each relationship's link count, and recent activity: records added or edited, changes with their reasons, imports (a staged one linking to its review), and records added per month, without requiring navigation elsewhere. Recent records and changes shall be empty where history is off. | Met |
| UI-5 | C | The home page's `records`, `changes`, `imports` and `growth` panels shall be hideable per model via configuration (`Models:<key>:Home:Hide`). | Met |
| UI-7 | S | The app shall be dark only; colours shall come from the theme, not be hard-coded on a page. | Met |
| UI-8 | S | An in-app guide shall be available for every model (`/guide`) and for the climbing model (`/guide/climbing`); its keyboard table shall come from the same list as the `?` dialog. | Met |

### 3.8 Data housekeeping (CLN)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| CLN-1 | S | The system shall surface likely duplicate records (names matching apart from case/spacing), records with no links, and records missing a required value or link, for a given model, by type (50 groups and 200 items shown), with keys `d`, `u`, `m` and `r` to look again. | Met — fuzzy (misspelt) duplicates are not found |
| CLN-2 | C | Records a domain module derives shall be excluded from duplicate/orphan detection (CLN-1), since the module, not the user, is responsible for them. | Met |

### 3.9 Timeline (TIM)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| TIM-1 | C | The system shall lay out the records of a chosen type by one of its single-valued date fields, newest first (300 at a time), with a bar per month (up to 600 months), a date range filter, and selecting a month narrowing the list. | Met |
| TIM-2 | S | Explore shall offer a date picker and a slider (from the earliest recorded change to today) that show the graph as it was on a past day: records and links that did not exist yet are left out, and the rest show the names and values they had, rewound from the audit trail. The graph, table, cards and exports all follow the chosen day. | Partial — a record deleted since is not shown, and a link made before history was kept looks as if it always existed |

### 3.10 Climbing domain (CLM)

The one domain module (`Domains/Climbing`), for models that list it under `Domains`. Its types are Area (country → region → area),
Crag, Route, Ascent, Partner and Trip.

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| CLM-1 | M | As a module page (MOD-13), the logbook (`/logbook`) shall list every ascent, newest first, 50 a page and sortable, filtered by date range, area, crag, grade system, discipline and style, with a summary of the hardest clean ascent per grade system and counts per discipline and per year (a fall, hangdog, second or top-rope climb is not clean); an ascent shall be addable and editable there. | Met |
| CLM-2 | S | As a module page (MOD-13), Insights (`/insights`) shall have five tabs: Trips, Places, Seasons, Partners and On this day, each read as the viewer (SEC-2) from the logbook's ascent, trip and partner facts. | Met |
| CLM-3 | M | The climbing module shall use its record hook (MOD-9 to MOD-11) to derive a route's `grade_rank` from its grade, name an ascent after its route, and rebuild trips when an ascent's date or country changes, so trip pages are read-only and a hand edit to a trip is not kept. Multi-country trips shall merge from `data/corrections.json`. Through MOD-12 it shall tell Read text how grades are written and drop an implausible length, pitch count or coordinate. | Met |
| CLM-4 | S | Climbing shall provide file importers (MOD-15) for the UKC export and the Mountain Project ticks, run from the command line (MOD-16) as `climbing import <model> ukc\|mp\|all`, which rebuild trips after loading; crags and routes may also be added from text through Read text. | Met — the importers don't check hierarchy rules, and the real model's areas have none |
| CLM-5 | S | Climbing shall keep its data as MOD-14 requires: its pages and Insights queries read the generic store, and what it derives (a route's `grade_rank`, an ascent's name, the Trip records) shall be protected from hand editing. | Met |

### 3.11 Integration (INT)

How other systems learn of changes and read records without the browser. The read API, change events, the dispatcher and the watch hook are built; the HTTP hook and separate processes are not.

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| INT-1 | M | Every committed change to records or links (a create, edit or delete, and the change sets that import, import undo, revert, merge, correction and derived rebuild write) shall raise a change event, recorded in the same transaction as the change, so a change that rolls back raises nothing and a change that commits is never lost. This shall hold whether or not the model records history (HIS-3). An event shall carry the model, the change set's id and justification kind, and each record or link affected with its id (a record's id carries its type), operation and changed field keys, but no values; a bulk change shall be one event, not one per record (as HIS-7), naming the import batch instead of each record it created. | Partial — events are written in the change's transaction (table `change_event`, capped at 1,000 listed entries), with history on or off; the dispatcher (INT-2) reads them. [change-hooks-plan](history/change-hooks-plan.md) |
| INT-2 | M | Change events shall be handed, after commit and in commit order per model, to any number of hooks: code registered through one documented extension point, each configured by settings, with a built-in hook that posts the event to an HTTP address. Delivery shall be at least once, with retry and back-off, each event with a stable id; a hook that fails or is slow shall never delay, block or undo the change that raised the event, nor hold up another hook; each hook's position and failures shall be visible to the operator. | Partial — built: the dispatcher (a background service, polling every 5 seconds, one instance serving a hook at a time through an advisory lock), a position per hook (table `hook_position`), the registered-kinds extension point (`IChangeHook`, `ChangeHookKinds`) and a `console` hook that writes each event as a line of JSON to standard output. Not built: the HTTP hook, back-off on failure (a failed hook is tried again every 5 seconds), a way to see a hook's position and failures, and removing old events. [change-hooks-plan](history/change-hooks-plan.md) |
| INT-3 | M | An HTTP API shall let another program read a model's records without the browser: at least a free-text search (`GET /api/v1/{model}/search?q=…`, up to 20 matches as Quick-find finds them, `type` optional and repeatable), and a record by type and key with its values, masked field keys and links (`GET /api/v1/{model}/records/{type}/{key}`), as JSON. It shall be read-only, versioned in the path, shall authenticate every caller with a bearer token, and shall read as that caller so row and field security apply exactly as on the pages (SEC-2, SEC-3, SEC-9); a record the caller can't see is 404. Callers use API keys (`lbk_…`, stored only as a hash, made with `api-key create <user> <name> [days]`, revocable, optionally expiring); `Api:Scheme` names another authentication scheme, such as OpenID Connect bearer tokens, to take their place with no change to the endpoints, and `Api:Enabled=false` turns the API off. | Met — [api-plan](history/api-plan.md). Not yet: paging a record's links, listing a type's records |
| INT-4 | S | The pages, the API and the event dispatcher shall be startable as one process (as today) or as separate processes from the same image, chosen by configuration, sharing only the database; no feature shall depend on two of them sharing memory. | Planned |
| INT-5 | S | A signed-in person shall be able to watch a record and be told, inside the app, when it changes: it is edited or deleted, or a link to or from it is added, changed or removed. Watches and notifications belong to the person (whatever the identity setting, including the demo's users) and to the model, so nobody can read or change another's. A notification names the record, what happened and the changed field keys, never values; it shall be shown only for a record the person can see (SEC-2) with hidden fields' keys left out, and a record that can't be seen can't be watched. People shall see an unread count in the rail, a Notifications page (`/notifications`) listing what changed and what they watch, mark one or all notifications read, and watch or unwatch from the record's page (`w`). The matching shall be a built-in change hook (INT-2), so it never delays a save, and a `watch-console` hook shall show how to send the same news to another channel. | Met — [watch-notifications-plan](history/watch-notifications-plan.md). Not built: mail or chat delivery (the example hook is the route), watching a type or a search, leaving out a person's own edits (events carry no actor), and removing old notifications |
| INT-6 | C | A person who may add to a record shall be able to attach a file to it from the record's own page (Attach a file, key `u`; not through the Import page). The deployment chooses where files are kept, and each way works alone or with the other: a destination that code registers (`services.AddFileDestination<T>()` for an `IFileDestination`; an HTTP one is built in and set by `Upload:Url`), the database itself (`Upload:Store:Database`, table `upload_content`), both (the person may choose to keep it here only), or neither, which turns attaching off. The record is found only among records the person can see. The person may give the file a security label, never above their own grants or outside the model; `Upload:SendLabel` sends the label to the destination, and `Upload:KeepLog` records who attached what, where and with which label (table `upload_log`; a database-kept file always has its line). A failed send is reported and logged; a file also kept in the database is still attached, and the message says the send failed. A record's page lists its files (name, size, who, when, label) and each can be downloaded on demand (`GET /uploads/{model}/{id}`, from the model the page shows, since each model numbers its files), from the database or fetched from its destination, which gives a reference when it can (the HTTP one reads the `Location` header or a JSON `url`/`id`, and fetches only from the server of `Upload:Url`), and only for a person who can see the record and whose grants cover the file's label; anything else is a 404. Downloads are always attachments. Files are limited to `Upload:MaxMegabytes` (10 by default). | Met |
| INT-7 | C | A field shall be able to refresh from an outside source on a schedule, set in the model file (`refresh` on a field, MOD-1) and never by people: `source` (a name configured under `Refresh:Sources`, with its `Kind`, base address, `PerSecond` limit, `Concurrency` and `Auth`), `request` (the name of one of that source's requests), `with` (the request's parameters, each from `{id}`, `{key}`, `{name}` or another field of the record as `{field}`), `every` (`15m`, `6h`, `1d`, at least a minute), an optional daily `window` (`from`, `to`, in the app's `Time:Zone`, which may cross midnight) and an optional `select` (`field`, `equals`) saying which records. The model file shall hold nothing about how a source is asked or its answer read, and any other setting under `refresh` is refused. For the default kind `http-json`, a request is configuration (`Requests:<name>`: `Path`, `Method`, `Body`, `Value` as a JSON path, `Map` of words to values, `Min`/`Max`/`Pattern`/`OneOf`, and `Require: unique` for a lookup by name); other kinds are written in code (INT-8). Each selected record shall be asked once an `every`, at a stable per-record time spread evenly across the window (or the interval), so a large model never sends its calls at once; a call is never made outside the window, and a definition that cannot fit its records in the window at the source's `PerSecond` shall be reported (`/refresh`, `refresh status`, a log warning). The background service runs on every instance and takes due rows in the database (`SKIP LOCKED`, with a lease of 2 minutes plus the time the batch could take to pace out and time out), so the scheduled passes of several instances never ask about the same record, and nothing is held open during a call. A source shall have at most `Concurrency` calls (1 to 100, 4 by default; a replay 1) waiting for an answer at once from one instance, and one instance shall run a field's scheduled pass and a person's request one at a time. A scheduled pass asks at most `PerSecond` x 30 records of a field; a person's request (Refresh now, `refresh run`) asks every record. An answer from `http-json` shall be checked against the field's type (and options, min and max); every value is written, with the audit trail (HIS-1), as one change set for each batch (25 records, or 4 x `Concurrency` if more) with the justification `refresh`; an unchanged value writes nothing, and a failure never blanks the old value. A record whose value for a referenced field is missing is skipped. A transient failure (no answer, 429, 5xx) backs off by `every` × 2 for each failure in a row, to at most a day, and honours `Retry-After`; a permanent one (404, other 4xx, a redirect, an answer that does not parse) keeps its slot and counts. 20 permanent failures of the same kind with no success shall block every record of that field (not that host) until its definition changes, and a changed definition (in the model file, or the source's kind, settings or request) moves each record to its next slot, never to now. Refreshed fields are read-only (they are left out of the edit forms), and a record's page shall say when each was checked and from which host (or that it was replayed from a file), and warn when the last check failed. The Refresh page (`/refresh`, in the rail where a model has one) shall show each definition's counts (ok, skipped, failed, blocked, not yet asked, due), oldest check, warnings, and a Refresh now button that starts asking every record of the field and returns without waiting, saying so when that field is already being asked for; while any field is being asked, the page shall reload its counts every 1.5 seconds without hiding the table, and stop when none is. The page, its link in the rail and Refresh now are for administrators (SEC-15), which decides who may use them and not what they see: the counts shall cover only records the person can see, and a field masked from them is left out. The record page shows no refresh note on a field masked from the person; `refresh status [model]`, `refresh run <model> <field>` and `refresh test <model> <field> <record>` do the same from the command line. A source's `Mode` of `replay` (settable by `Refresh:Sources:<name>:Mode`) shall answer from a file of `at_seconds,path,body` rows instead of HTTP, so a demo needs no other service. Secrets are named in configuration (`Auth:Secret` is the name of a setting) and never written into a model file. | Partial — Not built: several fields filled from one call, days of the week in a window, one budget shared by all sources of a host, a rate and concurrency limit shared between instances, keeping a person's request off records another instance is asking about, a Refresh now that survives a restart, proposing a change for approval, and webhooks. The ArchiMate demo model refreshes `is_running` and `worst_open_finding` for 60 monitored components, from replayed scripts by default or from the `apm` and `scanner` services with `--profile apm` |
| INT-8 | C | A deployment shall be able to add a source kind in code, by implementing `IRefreshSourceKind` and registering it, and choose it with a source's `Kind`. The kind says what its source is missing, asks about one record and returns a value or why not; scheduling, limits between records, back-off, blocking and writing with history stay the runner's, and the kind is responsible for returning a value the field can hold. A worked example, `vulnerability-scanner`, shall sign in for a token that expires, follow pages up to a limit, fail the record when any page fails, and work out the worst open severity, with a stand-in server and a replay file. | Met — [refresh sources](refresh-sources.md), `Core/Refresh/Examples` |

---

## 4. Non-functional requirements

### 4.1 Performance (PERF)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| PERF-1 | M | Graph search and record lists shall remain usable (sub-second typical queries) on a model of at least 3.5 million records and 45 million links, verified against the Swiss rail sample. | Met — see [performance.md](performance.md) |
| PERF-2 | S | A query that sorts the graph view with a `LIMIT` shall be written so Postgres can find matching rows first, not scan the whole graph. | Met (standing rule, checked per change) |
| PERF-3 | C | Counting links for display (home page, graph-type view) shall use a maintained counter rather than a live count, on models where counting live is too slow. | Met (`link_definition.links`) |
| PERF-4 | S | The app shall be measured with several users at once on models of small, medium and large size, using a repeatable load test that reports throughput and latency percentiles. | Partial — `LoadTests` and `scripts/load-test.ps1` cover reads as the database owner; not covered: row-security viewers, writes; real circuits are PERF-5 ([performance.md](performance.md)) |
| PERF-5 | S | The app shall be measured with hundreds of people at once through real Blazor Server circuits, each searching Explore on a large model at a steady rate, reporting search latency percentiles, circuits lost and the CPU and memory of the app and database, so what resources buy can be told from what needs a different design. | Partial — `CircuitLoadTests`, `scripts/circuit-load-test.ps1` and `scripts/circuit-load-rig.sh` measure one app replica, reads only, with a client that draws nothing; the ceiling found is about 550 people on a 14-CPU database (about 200 before the search box waited for a pause in typing), with a database timeout ending the circuit (see performance.md). Not covered: the browser, writes, row-security viewers, several replicas |

### 4.2 Security (SEC)

Design: [security-design.md](history/security-design.md). A model opts in by declaring security parts and turning row
security on; a model that doesn't is unaffected (SEC-6).

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| SEC-1 | M | The system shall learn who is using it through one seam (a configured user, the signed-in principal, the demo picker, or an OpenID Connect sign-in), and a viewer with no identity shall see nothing of a model that uses levels. | Met — `configured`, `principal`, `demo` and `oidc` (SEC-14) |
| SEC-2 | M | Row visibility shall be enforced by the database for every read path, including raw SQL graph queries and free-text search, not only EF LINQ, and shall fail closed when the viewer is unset. The viewers' database role shall be given only tables that are listed with how they are protected. | Partial — row policies cover records, links, source ids, per-record labels, refresh state, attachments and the history's entries about records and links; the rest of history (change sets, reasons, entries about the model or an import), imports, watches and link counts are filtered in code, with the gaps listed in `history/read-path-audit.md`. Insights reads as the viewer. CSV and reviewed imports run as the viewer; the command line's `model load` and ascent import run as the database owner. The import paths and the trip rebuild still skip the field policy |
| SEC-3 | S | Individual fields (e.g. notes, partner identity, precise location) shall be hideable per viewer, independent of record-level visibility, and shown as a mask rather than left out. | Met — by the field definition's label and per-record overrides (the lock on the record page) |
| SEC-4 | M | Unless `Security:Identity` is `oidc` (SEC-14) or a deployment's own scheme, the system shall not be exposed beyond a single trusted operator's own machine or network, except behind something that decides who may open it (DEM-4). | Met (documented constraint, not a software control) |
| SEC-5 | M | Visibility shall follow a label of classification (at least), department (any of) and project (all of), on nodes, links and properties, and a link shall be visible only if both its ends are. | Met — nodes, links, field definitions and per-record property overrides |
| SEC-6 | M | A model with security off shall behave and perform as it does without the feature, and turning security off shall leave every record visible. | Met |
| SEC-7 | S | Labels shall be assignable in bulk by selection ("Label (n)…" on a record list), by every record a list matches ("Label all n…"), CSV import columns, a whole import (SEC-20) and configured default (SEC-19), each part offering "Leave as it is" so a bulk change touches only what is set. | Partial — for records; links are labelled only by import or default |
| SEC-8 | S | Only a person permitted to label shall be able to change labels, and import and saved views shall respect the viewer. | Partial — with `Auth:Admin` set, labelling, every import step and the Refresh page are refused in the services for anyone without the claim, and hidden from the menu (SEC-15). Without it everyone may. Saved views are each person's own (FUN-12). Who made a change is recorded and shown in History (HIS-9) |
| SEC-9 | M | History, counts, search hits and graph edges shall not reveal that anything the viewer can't see exists, and what a person may do (SEC-15) shall not widen what they see. | Partial — a delete or merge refused because of a hidden link, a model edit refused because of a hidden record or link (SEC-22), and an import skipping a hidden record's key, still show that something is there |
| SEC-10 | M | Fetching a web page for Read text shall connect only to public addresses: loopback, private, link-local (including a cloud's metadata address), carrier-grade NAT and multicast addresses shall be refused, whatever name or redirect leads to them, and the body shall be limited to 5 MB however it is sent. The reason a fetch failed shall not be shown. | Met — checked on the address connected to; `Extraction:AllowPrivateAddresses=true` lifts it for a deployment whose pages are on its own network |
| SEC-11 | S | Every response shall forbid being framed, sniffed or sending its address on (`X-Frame-Options`, `X-Content-Type-Options`, `Referrer-Policy`, and a Content-Security-Policy of `frame-ancestors`, `base-uri`, `object-src` and `form-action` only); the model cookie shall be `Secure` over HTTPS. | Met — no script or style policy, which Blazor and MudBlazor would need relaxed |
| SEC-12 | S | Demo sign-in shall be a POST carrying an anti-forgery token, so a link on another site can't sign a visitor in as someone. | Met — still no password (DEM-4) |
| SEC-13 | S | Only an administrator (SEC-15) shall be able to make a model in the app, refused before any database is made, and no more than 50 shall be made there. Abandoned CSV uploads shall be removed after a day. | Met |
| SEC-14 | M | With `Security:Identity=oidc`, a deployment shall need only `Auth:Oidc:Authority` and `Auth:Oidc:ClientId` (and a secret if the provider wants one) to sign people in through any OpenID Connect provider: authorization code flow with PKCE, the provider's own claim names kept, nested claims reachable through `Auth:ClaimPaths`, the sign-in ending after `Auth:Oidc:SessionMinutes` (default 480) and an open circuit told when it has, and sign-out that also ends the provider's session where the provider has an end-session endpoint. Everything but health probes and the sign-in routes shall need a signed-in person. A model's `claims` grant sources then supply the security triad (MOD-6). | Met — tested against Dex; Entra, Okta and Keycloak are configured the same way from their published metadata and not tried here. UserInfo-only claims and Entra group overage are untested |
| SEC-15 | S | `Auth:Admin:Claim` and `Auth:Admin:Values` shall name the administrators, who alone may label records, import (read text, CSV, undo), change the model (MOD-4), make a model or remove one whose import failed (SEC-13, IMP-6) and use the Refresh page and Refresh now (INT-7). The services shall refuse anyone else, whatever the page shows; the rail hides Import, New model and Refresh from them, and the Model page its buttons. With no claim set, or a blank one, everyone is an administrator, as in the demo; with a claim and no values, nobody is. Being one shall never change what someone sees. | Met |
| SEC-16 | S | When a provider's bearer tokens are to call the API (INT-3), `Auth:Jwt:Audience` shall turn on JWT validation against `Auth:Oidc:Authority` beside API keys, and `Bearer lbk_…` shall still mean an API key. | Met — validated by unit tests of the settings and scheme choice, not against a live token |
| SEC-17 | S | A signed-in person shall be able to see, on `/account`, the claims their sign-in carried and, for each model, what each security part makes of them: where the grants came from, which claim values the model's map ignored, and what is held. | Met |
| SEC-19 | M | A deployment shall set default labels in configuration (`Security:DefaultLabels:<model key>`: `Fallback`, `Types:<type>`, `Relationships:<From.TYPE.To or TYPE>`, each with `Level`, `AnyOf`, `AllOf`, each part from the most specific entry). They shall apply to every new record and link that nothing else labels, however it is added (model load, imports, by hand, derived records); a derived rebuild shall keep the labels already there. A setting that is wrong or names what the model doesn't have shall stop the write, and a writer who would not be able to see the result shall be told, with nothing written. | Met |
| SEC-20 | M | A person importing a CSV file, or committing any staged import, shall be able to give everything it adds one label. Each part set shall win over the default (SEC-19) and each part left empty shall take it; what is only updated keeps its label. Only values the person holds are offered, a label they couldn't see shall write nothing, and the choice shall stay with a staged batch until it is committed. | Partial — not on `model load` or the command line's ascent import, and records the app derives from an import take the default, not its label |
| SEC-21 | M | With row security on, an import and what is staged in it shall be listed, opened, committed, discarded and undone only by the person who made it, whether or not they are an administrator. | Met — an import made from the command line belongs to nobody, so it is not listed to a signed-in person |
| SEC-22 | M | With row security on, a model edit that rewrites or checks existing records or links (renaming, retyping or deleting a field or link value; removing a choice option; making a field or relationship required, or adding it so; lowering a `max`; setting a hierarchy; renaming or deleting a relationship; deleting a type) shall be refused, changing nothing, unless the editor can see every record of that type or every link of that relationship, whether or not they are an administrator. The refusal shall not say how many are hidden, and shall not depend on what the hidden ones hold. | Met — the command line's `model load` is not affected |
| SEC-23 | M | With row security on, renaming, retyping or deleting a field, removing one of its choice options or making it required shall be refused, quoting none of its values, if any of it is masked from the editor (SEC-3). Renaming a field shall keep the locks records have on it, and the old values of a renamed or deleted field shall stay masked in history and "as of", by keeping its label on each record under the old name. | Met — undoing the deletion of such a record is then refused, as for any labelled one (HIS-4) |
| SEC-24 | M | Record names are never masked, so a name shall not be made from a value that can be hidden: a model file and the model editor shall refuse a name template using a labelled field, the model editor one using a field any record has a lock on, and the record page a lock on a field its type's name template uses. | Met — a template or lock made before this stays as it was, and a lock can still be taken off |
| SEC-25 | M | A hierarchy's refusals say what level records are at, so the field giving the level shall not be one that can be hidden: a model file and the model editor shall refuse a hierarchy by a labelled field, the model editor one by a field any record has a lock on, and the record page a lock on a hierarchy's level field. | Met — a hierarchy or lock made before this stays as it was, and a lock can still be taken off |
| SEC-18 | S | A person removed at the provider shall lose access within `Auth:Oidc:SessionMinutes` for a new request and within about a minute for an open circuit (data already on the screen stays until the next interaction). The app does not ask the provider again before then. | Met — a documented revocation window, not instant revocation |

### 4.3 Reliability and data integrity (REL)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| REL-1 | M | A failed write (validation failure, constraint violation, exception) shall leave neither the data change nor its audit entry — both commit or neither does. | Met |
| REL-2 | M | No foreign key in the schema shall cascade a delete; deleting something still referenced shall fail with a reported error, never silently remove dependents. | Met |
| REL-3 | S | Re-running the same import (CSV or domain importer) with no new data shall change nothing and shall not duplicate records or links. | Met |
| REL-4 | M | Database migrations shall run as an explicit, separate step from application start-up, never implicitly on boot. | Met |

### 4.4 Usability (USE)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| USE-1 | M | A person with no query-language or graph-database background shall be able to find and relate records using only guided search, clicking and plain-English questions. | Met |
| USE-2 | S | The in-app guide shall describe the product in terms of what it does for the user, with no configuration keys, file paths, commands or infrastructure detail. | Met (this version) |
| USE-3 | C | Every page and dialog added to the app shall provide focus handling and at least the baseline keyboard interactions (UI-1). | Met (standing rule, checked per change) |

### 4.5 Operability (OPS)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| OPS-1 | M | The application shall run as a single container image under Docker, Podman, and OpenShift's restricted security context, with no root requirement. | Met |
| OPS-2 | M | The application shall expose separate liveness (`/health/live`) and readiness (`/health/ready`, including "every model's database is migrated") endpoints. | Met |
| OPS-3 | M | Every runtime setting shall be configurable by environment variable; no secret value shall be required to live in a committed file, and every secret shall be listed by name in the operations guide. | Met |
| OPS-4 | S | A documented, scriptable backup and restore procedure shall exist and shall be rehearsable without touching the real database. | Met |
| OPS-5 | S | Logs shall be structured (JSON) and always written to stdout; no reliance on a local log file. | Met |
| OPS-8 | C | Traces, metrics and logs shall be exported in OpenTelemetry's standard form to any collector, only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, with health probes left out of the traces. | Met |
| OPS-9 | S | The app shall have one time zone, set by `Time:Zone` (an IANA name; default UTC; an unknown name stops startup). Times are stored as UTC instants. Times shown on pages, "today", the month boundaries of the home page's growth chart, the as-of slider and export file names shall use that zone, never the server machine's. | Met — one zone for everyone; no per-user zone or in-app picker |
| OPS-6 | C | Off-site backup copies and per-customer monitoring shall exist before the system is operated for anyone other than its single owner. | Planned |
| OPS-7 | S | The system shall ask search engines to stay out (a `robots.txt` that disallows everything, an `X-Robots-Tag: noindex` header, and a meta tag). This is a courtesy, not access control. | Met |

### 4.6 Maintainability (MNT)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| MNT-1 | M | All database access shall go through named repository or service methods; UI components shall never hold or query a `DbContext` directly. | Met (enforced by review / `CLAUDE.md`) |
| MNT-2 | M | A new write path to `node` or `node_link` shall be covered by the audit-trail coverage test, which fails the build if a write path omits logging. | Met |
| MNT-3 | S | Column, table, key and enum naming shall follow one convention (snake_case, enums as snake_case strings) applied centrally, not per migration. | Met |

### 4.7 Testing (TST)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| TST-1 | M | Every change shall build with warnings as errors, pass a whitespace-format check and pass the whole automated test suite in CI before it is merged. | Met — `.github/workflows/ci.yml`, `Directory.Build.props` |
| TST-2 | M | Tests that touch the database shall run against a real Postgres started by Testcontainers, never a substitute, never the real database, and carry the `Database` category so they can be selected or left out. | Met |
| TST-3 | M | No test shall call a language-model provider or need an API key: the model client is mocked, and `Extraction:Fixture` gives the same without a key. | Met |
| TST-4 | S | Page behaviour shall be tested with bUnit against real repositories; layout, real mouse events and `graph.js` shall be tested in a real browser (Playwright, `Browser` category), which reaches only the test database. | Met |
| TST-5 | S | Test data shall be made up (people, places, dates), never taken from a real logbook, so the repository stays anonymous. | Met (standing rule, checked per change) |
| TST-6 | S | A bug fix shall come with a test that fails without it, and a change in behaviour shall change the test that states it. | Met (standing rule, checked per change) |
| TST-7 | S | Coverage shall be measurable on a developer's machine without rewriting assemblies on disk (`coverage.runsettings`, in memory). | Met |
| TST-8 | S | Tests shall not depend on each other's order, on the time zone or on data left by an earlier run, so the suite gives the same result on a developer's machine and in CI. | Partial — checked per change; no test randomises order |
| TST-9 | S | Performance shall be tested against the real database and the large sample (PERF-1, PERF-4, PERF-5), and recovery rehearsed without touching the real database (OPS-4). | Partial — the load tests (PERF-4, PERF-5) and `scripts/rehearse-recovery.ps1` are run by hand, not in CI |
| TST-10 | S | Test results shall be kept as a CI artifact for 14 days, so a failure can be read without re-running. | Met |

### 4.8 Demonstration (DEM)

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| DEM-1 | S | A person with only a container runtime shall be able to start the app with the four example models (a demo climbing logbook, an example consultancy, a map of this code base and a large ArchiMate model of about 540,000 links) loaded, from nothing, with one command and no .NET SDK, settings file or API key. Starting it again shall not reset what was changed. | Met — `docker-compose.demo.yml`, exercised by a CI job |
| DEM-2 | S | The demo shall include a model with row security on and several example users, so the feature can be shown without a directory. | Met |
| DEM-3 | S | The demo's sign-in shall be passwordless and say so, shall guard everything except the page itself, health probes and static files, and shall never be used with real data. | Met |
| DEM-4 | S | The demo shall be deployable to Azure from one script (Container Apps, Postgres, Key Vault), shall keep the model provider's key out of the repo, the image and the deployment history, and by default shall admit only the deployer's public address; its traces and logs shall go to Application Insights, and one example model's database shall be resettable so a changed model file can be reloaded (`-ResetModel`). | Met — not exercised by CI |
| DEM-5 | C | A hosted demo shall show this specification, so a visitor can read what the app is required to do without a source checkout. | Met — `Docs:Pages` in `appsettings.Demo.json`; off elsewhere |
| DEM-6 | C | The demo shall let a visitor attach files to records and download them again, with no extra setup. | Met — `Upload:Store:Database` in `appsettings.Demo.json` |

### 4.9 Delivery and deployment (DEP)

How a change becomes an image and how that image reaches a cluster. The manifests are examples to copy (see [deploy/README.md](../deploy/README.md)); none of them has been applied to a real cluster, and no CI job renders or lints them.

| Id | Priority | Requirement | Status |
| --- | --- | --- | --- |
| DEP-1 | M | Every push to `main` and every pull request shall run a pipeline that builds, checks formatting, runs the tests, builds the container image from the `Dockerfile`, scans it and keeps a software bill of materials (SBOM, CycloneDX) for 90 days. The scan reports high and critical findings that have a fix, but doesn't fail the build, because most come from the base image. | Met — `.github/workflows/ci.yml` (`build-and-test`, `image`); the scan is advisory by design |
| DEP-2 | S | The pipeline shall also exist for self-hosted GitLab runners with no Docker daemon: tests against a service Postgres, the image built with Buildah and pushed to the project's registry (`latest` on the default branch only), the same scan and SBOM, and every base image replaceable by a CI variable so it runs behind a registry mirror. | Partial — `.gitlab-ci.yml`; not run by this repository's own CI, and the browser tests are off by default |
| DEP-3 | S | One set of Kubernetes manifests shall deploy the image to any Kubernetes or OpenShift cluster: a shared base (Deployment, Service, ConfigMap, NetworkPolicy), an OpenShift overlay (Route, internal registry image), a Kubernetes overlay (Ingress) and a dev overlay with a throwaway Postgres that is never for real data. | Partial — `deploy/kustomize`; rendered and validated by hand, not by CI, and never applied to a real cluster |
| DEP-4 | S | The same deployment shall be available as a Helm chart, with a Route or an Ingress chosen by values, and the database secret either supplied by an existing Secret or made from values. | Partial — `deploy/helm/linkbase`; linted and rendered by hand, not by CI, and never installed on a real cluster |
| DEP-5 | S | A pod shall run under OpenShift's restricted security context with no changes (OPS-1, CON-4): non-root with no fixed user id, no privilege escalation, every capability dropped, a read-only root filesystem with a writable `/tmp`. | Partial — set in the base manifests and chart; not checked on a real OpenShift cluster |
| DEP-6 | S | Migrations shall run before a pod takes traffic, from the same image and settings, in an init container, so pods starting together take turns and a failed migration stops the pod. No platform hook shall be needed. | Partial — built into the manifests and chart; not exercised on a cluster |
| DEP-7 | S | Probes shall use the health endpoints (OPS-2): startup and readiness on `/health/ready`, liveness on `/health/live`. The default shall be one replica, and the examples shall say that more needs sticky sessions, because Blazor Server keeps each browser on one pod (PERF-4). | Partial — manifests and chart; not exercised on a cluster |
| DEP-8 | C | A deployment shall be rolled out by GitOps: Argo CD applications for the OpenShift overlay and for the Helm chart, and a GitLab job that, once `GITOPS_TOKEN` is set, points the chosen overlay at the image just built and pushes that commit for Argo CD to apply. | Partial — `deploy/argocd`, the `deploy-tag` job; never run against a real Argo CD |
| DEP-9 | C | Deploy secrets (the database connection string, API keys, the GitOps token) shall never be in the repository, in an image or in rendered output; a deployment supplies them from its own secret store, and each is listed by name in the operations guide (OPS-3). | Met for the examples, which ship only `secret.example.yaml` and an empty `existingSecret`, apart from the made-up values the `dev` and `openshift-demo` overlays give their throwaway databases; see DEM-4 for Azure |
| DEP-10 | C | Every deployment example shall be validated on each change (`kubectl kustomize` for each overlay, `helm lint` and a render of the chart, and kubeconform against the Kubernetes schemas), and the Azure template shall be compiled (`az bicep build`), so a broken manifest fails the pipeline. | Planned — done by hand and recorded in `deploy/README.md`, in no CI job |
| DEP-11 | C | An overlay shall run the demo on OpenShift from the same images and files as the Compose demo: the app with the example models loaded by `model setup`, a throwaway Postgres, and the stand-in monitoring system and vulnerability scanner as Python servers in stock images, which the ArchiMate model's `is_running` and `worst_open_finding` are refreshed from over HTTP (INT-7, INT-8). It shall use a project of its own, give the database and the stand-ins no Route and let only the app's pods reach them. | Partial — `deploy/kustomize/overlays/openshift-demo`; rendered, validated and its containers run in Docker under the same restrictions, but never applied to a real cluster |

---

## 5. External interface requirements

| Interface | Direction | Requirement |
| --- | --- | --- |
| Browser (Blazor Server, SignalR circuit) | In/out | The end-user interface. |
| HTTP API | In | Read-only JSON over HTTPS for other programs, under `/api/v1/{model}/`: search and read records as the authenticated caller, with a bearer API key or another scheme (INT-3). Not routable pages, so not listed in §5.1. |
| Change hooks | Out | Change events handed after commit, at least once, to hooks named under `Hooks` in configuration. Only a `console` hook (one JSON line per event on standard output) and the watch hooks (INT-5: the built-in `watch`, and the `watch-console` example) exist; an HTTP post or a message bus is planned (INT-1, INT-2). |
| Refresh sources | Out | HTTP requests to the sources named under `Refresh:Sources`: for `http-json` one GET or POST per refreshed record on its schedule, and for a kind written in code (INT-8) whatever it needs, such as a sign-in and several pages; paced to the source's `PerSecond`, at most its `Concurrency` records at once, and only to public addresses unless `AllowInsecure` is set in configuration (INT-7). A source's `Mode` of `replay` reads a file instead. |
| Postgres | Out | One connection string per model; `pg_trgm` extension required for trigram search. |
| LLM provider (Anthropic API, or an OpenAI-compatible server) | Out, optional | Used only for Read text and Ask (IMP-7, FUN-4); absence shall degrade those two features only (ASM-3). |
| Container runtime | In | Environment variables only (OPS-3); port 8080; no mounted config files required. |
| Identity provider | In, optional | Any OpenID Connect provider named by `Auth:Oidc:Authority` (SEC-14), whose discovery document, keys and token endpoint the app reads, or any ASP.NET Core authentication scheme a deployment adds, through the one identity seam (SEC-1). |
| Grant directory | Out, optional | A model's security parts may read people's grants from an HTTP directory with a bearer token (MOD-6). |

### 5.1 Pages

Every routable page, so that a new page cannot be added without being specified here. `RequirementsDocTests` fails when a
`@page` route is missing from this table.

| Route | Page | Requirements |
| --- | --- | --- |
| `/` | Home | UI-4, UI-5 |
| `/explore` | Explore | FUN-1 to FUN-20 |
| `/data/{Type}` | A type's list | REC-1, REC-2 |
| `/data/{Type}/{*Key}` | A record | REC-3 to REC-9, HIS-2, HIS-4 |
| `/logbook` | Logbook (climbing) | CLM-1 |
| `/insights` | Insights (climbing) | CLM-2 |
| `/timeline` | Timeline | TIM-1 |
| `/cleanup` | Cleanup | CLN-1, CLN-2 |
| `/import` | Read text | IMP-7, IMP-9 |
| `/import/review/{BatchId:long}` | Review a staged read | IMP-3, IMP-4, IMP-8 |
| `/import-csv` | CSV import | IMP-1, IMP-2, IMP-5, IMP-10 |
| `/import-csv/review/{BatchId:long}` | Review a staged CSV import | IMP-3, IMP-4 |
| `/model` | Model editor (read-only for anyone not an administrator) | MOD-4, MOD-5, SEC-15 |
| `/new-model` | New model (administrators) | IMP-6, MOD-1, SEC-13 |
| `/account` | Account (what the sign-in sent) | SEC-17 |
| `/guide` | Guide | UI-8 |
| `/guide/climbing` | Climbing guide | UI-8 |
| `/notifications` | Notifications: what changed in the records you watch, and what you watch | INT-5 |
| `/refresh` | Refresh: fields fetched from an outside source on a schedule, their counts and a Refresh now (administrators) | INT-7 |
| `/docs/{Slug}` | A listed document | DEM-5 |
| `/not-found` | Page not found | — |
| `/Error` | Error page | — |

---

## 6. Appendix A — Requirements → feature traceability

Maps each requirement group to where it is described for a reader and where its tests live.

| Group | Described in `reference.md` | Primarily tested in |
| --- | --- | --- |
| DAT | §1 (concepts), §3 Part III | `Core/Models`, model-loading tests |
| FUN | §4 Explore, §12 Saved views, §13 Ask | `Core/Explore`, `Core/Ask`, `Core/Paths` (path, trace), `Core/Views` tests, `SavedViewTests`, `AskTests` |
| REC | §5 Lists and record pages | `Core/Records` tests |
| IMP | §6, §7, §9 Importing | `Core/CsvImport`, `Core/Extraction`, `Core/Staging` tests |
| HIS | §11 History and revert | `Core/History` tests, `ChangeRecorderCoverageTests` |
| MOD | §2 Models, §7 New model, §8 Model editor, Part III | `ModelLoaderTests`, `ModelEditorTests`, `ModelEditorPageTests`, `ModelCreatorTests`, `ModuleOwnedTests` |
| UI | §14–§16, Appendix A | `QuickFindTests`, `GuidePageTests`, `BrowserTests` |
| CLN | §10 Home, Timeline and Cleanup | `Core/Cleanup` tests |
| PERF | Part IV | [performance.md](performance.md) |
| SEC | [security-design](history/security-design.md), [models.md](models.md#security) | `RowSecurityTests`, `SecurityRuleTests`, `SecurityLabelsTests`, `FieldPolicyTests`, `HistorySecurityTests`, `IdentityTests`, `LabelUiTests` |
| TIM, CLM | §10 Home, Timeline and Cleanup; §17 climbing | `EverydayUseTests`, `LogbookRepositoryTests`, `InsightsRepositoryTests`, `TripBuilderTests`, `ClimbingHookTests`, `GradeRankingTests` |
| INT | [api-plan](history/api-plan.md), [change-hooks-plan](history/change-hooks-plan.md) | `ChangeEventTests`, `ApiTests`, `ApiKeyRepositoryTests`, `ApiKeyTokenTests` |
| TST | `CLAUDE.md` (working style), [operations.md](operations.md) | CI `test` job; `coverage.runsettings`, `scripts/rehearse-recovery.ps1` |
| DEM | [deploy/azure/README.md](../deploy/azure/README.md), `docker-compose.demo.yml` | CI `demo` job; `ModelSetupTests` |
| DEP | [deploy/README.md](../deploy/README.md), [deploy/azure/README.md](../deploy/azure/README.md) | CI `image` job (build, scan, SBOM); the manifests, chart and `.gitlab-ci.yml` are checked by hand |
| REL, USE, OPS, MNT | Part IV | CI (`.github/workflows/ci.yml`), `.gitlab-ci.yml` |

## 7. Appendix B — Change log

| Date | Change |
| --- | --- |
| 2026-11-14 | First draft, derived from `reference.md` and the plans under `docs/`. |
| 2026-11-15 | SEC-\* no longer Deferred: restated against what is built (row security, field labels, identity seam, demo sign-in), with SEC-8 and SEC-9 added. MOD-4 and MOD-5 built (MOD-4 partial); MOD-6 added. New DEM group, DAT-9, FUN-15, OPS-7; DAT-6, IMP-9 and OPS-3 reworded; §1.5 and §2 updated; security links point at `history/`. |
| 2026-11-15 | DEM-5 met: the demo shows this document in the app (`Docs:Pages`). |
| 2026-11-15 | Security review fixes: SEC-10 to SEC-13 added (public addresses only when fetching a page, response headers and a Secure model cookie, demo sign-in as a POST with a token, a cap on models made in the app and a sweep of old uploads). |
| 2026-11-15 | Full check against the app. FUN-13 (saved scenes) Withdrawn: a layout is now a saved view with pinned positions (FUN-12 reworded). Added FUN-18 (trace), FUN-19, FUN-20, REC-8, REC-9, IMP-10, HIS-8, MOD-7, MOD-8, UI-6 to UI-8, OPS-8, and new groups TIM and CLM (timeline; the climbing domain). Reworded FUN-3, FUN-5, FUN-8, FUN-9, FUN-11, FUN-15, REC-2, REC-7, IMP-5, IMP-6, HIS-4, HIS-6, MOD-4, UI-2, UI-4, UI-5, CLN-1, SEC-7, OPS-5, DEM-1, DEM-4; §1.5's stale claim that the model editor can't edit link values, groups, descriptions or `max` removed; statuses stated where a limit is known. |
| 2026-11-15 | PERF-4 added: a load test simulates several users at once against small, medium and large models (`LoadTests`, `scripts/load-test.ps1`). |
| 2026-11-15 | FUN-2, FUN-11, FUN-14: Explore gains a cards view in the `t` cycle (graph, table, cards), `x` exports the nodes CSV, and that CSV carries every defined field of the types shown, even when empty. |
| 2026-11-15 | PERF-4: `LINKBASE_LOAD_ONLY` runs one step alone; performance.md records the limits found (database CPU, no caching, one replica, connection arithmetic). |
| 2026-11-15 | DEM-4: `deploy.ps1 -ResetAllModels` resets all four example databases at once; `-ResetModel` still takes one or more. |
| 2026-11-16 | New group INT (Planned): change events raised in the change's transaction and delivered to hooks after commit (INT-1, INT-2), a read-only HTTP API (INT-3), and pages, API and dispatcher runnable as separate processes (INT-4). §1.2, §2.1 and §5 updated. |
| 2026-11-16 | INT-1 and INT-2 reworded to match [change-hooks-plan](history/change-hooks-plan.md): events name types and changed field keys but no values, an import names its batch, ids are stable, and one hook can't hold up another. Still Planned. |
| 2026-11-15 | IMP-9: language-model providers sit behind one `ILlmToolClient` contract and a `LlmProviders` registry, so the OpenAI path no longer borrows Anthropic classes and a new provider is one client class. No behaviour change. |
| 2026-11-16 | INT-1 now Partial: every write path raises a `change_event` in its own transaction, with history on or off (new table `change_event`; the climbing ascent rename is its own derived event). Nothing reads the events yet; INT-2 stays Planned. Events carry ids, not separate types. |
| 2026-11-16 | New group TST (§4.7, Testing): the CI gate, real Postgres, no model calls, page versus browser tests, made-up data, a test with each fix, in-memory coverage, order and time-zone independence, performance and recovery runs, kept results. Demonstration is now §4.8. |
| 2026-11-16 | IMP-11 added: Read text can update records already here by exact name, opt-in, with the changes shown in review and undoable; IMP-5 reworded. |
| 2026-11-16 | IMP-11: Read text may now update a type a domain module watches (climbing's routes, crags, areas and ascents); the module sets its own fields. |
| 2026-11-16 | Read text no longer stages a link between two records that are already linked that way; the review shows only links that would be new. |
| 2026-11-16 | Climbing Area and Route gain a *notes* field; Read text appends to a record's notes on update instead of replacing them (IMP-11). |
| 2026-11-17 | INT-2 now Partial: a dispatcher hands change events to the hooks named under `Hooks` in configuration, each with its own position (new table `hook_position`; run `model migrate`), and the first kind, `console`, writes them to standard output. No HTTP hook, back-off or operator view yet. |
| 2026-11-16 | Read text no longer drops a *notes* summary for not being in the text (IMP-11). |
| 2026-11-16 | *Update records that are already here* on Read text is now ticked to begin with (IMP-11). New setting `Extraction:KeepWording` (default off, set for the whole installation) lets values be up to 2,000 characters and copy the text's wording. |
| 2026-11-16 | What a domain module adds is stated generically: MOD-9 to MOD-12 (record hooks), MOD-13 (pages), MOD-14 (no tables or views), MOD-15 (importers), MOD-16 (commands), MOD-17 (presentation); MOD-3 points to them and CLM-1 to CLM-5 now say which they use. No behaviour changed. |
| 2026-11-16 | INT-3 now Met: read-only `GET /api/v1/{model}/search` and `/records/{type}/{key}`, authenticated by API keys (new table `api_key`, `api-key` commands) or another scheme named by `Api:Scheme`, reading as the key's user so row and field security apply. Settings `Api:Enabled` and `Api:Scheme`. §1.2, §2.1 and §5 updated. |
| 2026-11-16 | Documentation only: architecture, models and README now cover the read API, the change-event outbox and the record hook's extraction methods. No behaviour changed. |
| 2026-11-16 | HIS-4: reverting a record's creation now takes the links it was created with, and is refused only if a link was added since (it used to fail with "Remove them first"). Found by new revert tests. |
| 2026-11-16 | Documentation only: the in-app guide, climbing guide and README now describe Read text updating existing records (IMP-11) and no longer name a particular model; the two change-log rows that had lost their table are repaired. No behaviour changed. |
| 2026-11-16 | New group DEP (§4.9, Delivery and deployment): the CI pipeline with image scan and SBOM (DEP-1), the GitLab pipeline (DEP-2), Kustomize overlays, the Helm chart, OpenShift's restricted context, init-container migrations, probes, Argo CD and the GitOps job (DEP-3 to DEP-8), deploy secrets (DEP-9) and manifest validation in CI (DEP-10, Planned). Mostly Partial: the manifests have never been applied to a real cluster. Documentation only; no behaviour changed. |
| 2026-12-02 | TIM-2 added (it was missing): Explore's as-of day; the table, cards and exports now follow it, as the graph does, leaving out what did not exist yet and showing that day's names and values. |
| 2026-12-02 | DAT-10 added: an `image` field type, drawn as a picture on the record page and in Explore; DAT-4 lists it. |
| 2026-12-02 | INT-5 added (Met): watch a record and be told in the app when it or a link to it changes. New page `/notifications`, a Watch button on every record page (`w`), an unread count in the rail (`g n`), per-user and per-model tables `watch` and `watch_notification` (run `model migrate`), a built-in `watch` change hook (`Watch:Enabled`) and a `watch-console` example hook. §5 and §5.1 updated. |
| 2026-12-02 | INT-6 added (Met): attach a file to a record from its page, with an optional security label, kept in a registered destination, in the database (`Upload:Store:Database`), both or neither (off), with a log (`upload_log`, `upload_content`; run `model migrate`). `Upload:*` settings. The record page lists a record's attachments, each served on demand through `GET /uploads/{id}`. Also DAT-4 and DAT-10 cover an `image` field type (see their rows). |
| 2026-12-02 | OPS-9 added (Met): one app time zone, `Time:Zone`, through a single `TimeProvider` (`Core/Time/AppTime.cs`). Displayed times, "today", the growth chart's months, the as-of slider, nearby-changes dates and export file names use it instead of the server machine's zone. |
| 2026-12-02 | HIS-9 added (Met): each change records who made it (`justification.actor`) and each import batch who ran it (`import_batch.created_by`), shown as "by …" in a record's History; blank when nobody was identified and for older rows (run `model migrate`). ASM-1 and SEC-8 reworded. |
| 2026-12-02 | Saved views are per user: `saved_view.user_id` is now the signed-in user's id (text), so each person has their own list and pins, and views from before go to the shared list used when nobody is identified (run `model migrate`). FUN-12 and SEC-8 reworded; the out-of-scope bullet dropped. |
| 2026-12-02 | Sign-in built for real: SEC-1 now Met, SEC-4 and SEC-8 reworded, SEC-14 to SEC-18 added (OpenID Connect sign-in from a URL and client id, an administrator claim, bearer tokens for the API, the `/account` page, and the revocation window). `/account` added to §5.1; §1.5 and the identity provider interface reworded. Per-user saved views were not built and stay under ASM-1. |
| 2026-12-03 | INT-6 fix: `GET /uploads/{id}` failed for anyone signed in through `principal`, `oidc` or `demo` identity; it now serves the file to those who may see it. |
| 2026-12-03 | DEM-6 added (Met): the demo keeps attached files in its database. |
| 2026-12-04 | Fix: the model editor linked to a history page that doesn't exist; it now points to Home's recent changes. |

Update this table whenever a requirement's status or wording changes; don't silently edit history above this line without a
note here.
| 2026-12-04 | Docs brought into line with the app: §1.2, §2.1, §2.2, ASM-1, CON-3, §3.11, INT-1, INT-6, SEC-2, SEC-13, UI-6 and Appendix A reworded. The `?` dialog now lists the Model page's `s` key. |
| 2026-12-04 | The in-app guide now covers the model editor and sign-in; the climbing guide's Area colour matches the model's. |
| 2026-12-07 | INT-7 added (Partial): fields that refresh from an outside source on a schedule with a daily window, per-record spreading, a background service, a Refresh page (`/refresh`) and `refresh` commands, refreshed fields read-only on record pages. `Refresh:*` settings; `model migrate` adds the tables. §5 and §5.1 updated. |
| 2026-12-07 | INT-7 fixes: replay mode finds its file beside the app, so it works in the published image (every check failed there before), and a record page says a replayed value came from a replay file instead of naming no source. |
| 2026-12-07 | DEP-11 added (Partial): the demo on OpenShift with its monitoring server. DEP-9's status names the made-up values in the throwaway overlays. The dev overlay's Postgres moved to `deploy/kustomize/throwaway-postgres`, shared with it. |
| 2026-12-07 | DAT-11 added (Met): a relationship may name its inverse, such as EMPLOYS for WORKS_FOR, shown wherever a link is read from the other end (record page, Explore's menu, pattern builder and trace, link dialog, the API's `name`). One name per relationship name; set in the model file (`inverse`) or the model editor; new column `link_definition.inverse` (run `model migrate`). |
| 2026-12-07 | INT-7 and SEC-15 changed: the Refresh page and Refresh now are for administrators, and a masked field shows no refresh note. Refresh now asks every record in the background (it stopped at `PerSecond` x 30, and never above 500). Calls to a source overlap up to the new `Concurrency` setting (4 by default); the claim's lease grows with the batch. |
| 2026-12-07 | MOD-18 added (Met): a model load no longer needs a column for every field. Optional fields with none are left empty, with a warning; before, the load failed. |
| 2026-12-07 | INT-8 added (Met): source kinds written in code, with a vulnerability scanner as the example. INT-7 changed: a field's `refresh` now names a source, a request and its parameters, while paths and answer reading moved to the source's configuration (model files in the old form are refused), and the Refresh page's counts cover only what the person can see. DEP-11 and §5 updated. |
| 2026-12-07 | SEC-19 added (Partial): default labels are set in configuration (`Security:DefaultLabels`), not the model file, and apply to every way a record or link is added. MOD-6 and SEC-7 changed: a model file with a default `label` on a type or relationship is now refused. |
| 2026-12-07 | SEC-2 fixed: staging an import, committing it and the CSV check for links already there opened their own database connection, so they ran as the owner with row security off. An administrator importing could change records they couldn't see, add labels they didn't hold, and learn of hidden links. They now run as the viewer. |
| 2026-12-07 | SEC-20 added (Partial): one label for everything a CSV or staged import adds. SEC-7 reworded to match. |
| 2026-12-07 | SEC-2 changed: the viewers' database role gets only listed tables (not API keys or cookie keys, and nothing added later until listed), and refresh state and attachments have row policies. `model migrate` and `model setup` re-apply them. |
| 2026-12-07 | SEC-21 added (Met). SEC-9 changed from Met to Partial after an audit; fixed: link counts on the Model page, Home's changes and imports, "as of" and refresh notes showing masked fields, watch notices about hidden links, and the climbing logbook ignoring masked fields. |
| 2026-12-07 | HIS-4, SEC-9 and SEC-19 changed: undoing a deletion of something labelled and reverting a masked value are refused; imports neither show nor change a masked value; history masks label names the viewer doesn't hold. |
| 2026-12-08 | SEC-22 added (Met), MOD-4 and SEC-9 changed: with row security on, a model edit that depends on records or links the editor can't all see is now refused. Before, it changed or checked only the visible ones, leaving hidden records with an old name, an orphaned value or breaking a new rule. |
| 2026-12-08 | SEC-23 added (Met): a model edit of a field partly masked from the editor is refused, a rename keeps the locks records have on the field, and a renamed or deleted field's old values stay masked. Before, a rename unmasked locked values, history showed a masked field's old values once it was renamed or deleted, and a refused type change quoted them. |
| 2026-12-08 | SEC-24 added (Met): the model editor no longer accepts a name template using a labelled or locked field, and a field in a name template can't be locked on a record. Model files already refused a labelled one. Before, the hidden value showed in record names. |
| 2026-12-08 | SEC-25 added (Met): a hierarchy can't be by a field that is labelled or locked, and its level field can't be locked on a record. Before, a refused link named both records' levels to someone who couldn't see them. |
| 2026-12-08 | The migrations are replaced by one, `InitialCreate`, with no upgrade path: a database or backup made before it is set up again. |
| 2026-12-08 | DAT-11: the example consultancy and ArchiMate models name the inverse of every relationship. |
| 2026-12-08 | Added guides to migrations and to learning the stack, and a test that the generated migration script runs. No change to behaviour. |
| 2026-12-08 | Documents checked against the code and corrected, with no change to behaviour apart from the Account page now naming the Refresh page among what an administrator may do. INT-7 and INT-5 no longer say that `model migrate` adds their tables. |
| 2026-12-08 | SEC-2 and HIS-4 changed: with row security on, the database keeps back history entries (`change`) about records and links the viewer can't see, or that were since deleted, instead of relying on code alone, and a viewer can no longer change or remove an entry. A change set keeps its count of changes (`change_set.change_count`; run `model migrate`), so Home still leaves out the reason of a change partly hidden from the viewer, and reverting such a change is refused. |
| 2026-12-08 | INT-6 fix: a file's download address now names its model (`GET /uploads/{model}/{id}`). Before, `GET /uploads/{id}` always read the first model, so an attachment in any other model was a 404, or the first model's file with the same number. `GET /uploads/{id}` is gone. |
| 2026-12-08 | MOD-15: a module names its own import sources, so the generic code no longer knows UKC or Mountain Project, and climbing's vocabularies (grade systems, styles and the rest) moved into the climbing module. Home's recent imports show a source's name ("CSV", "UKC") rather than its code. The Import page still lists only staged imports, now found by their summary rather than by a list of sources. |
| 2026-12-08 | ASM-1 reworded: the `app_user` table and the `user_id` column on records, import batches and justifications are gone (run `model migrate`). Every row carried the same owner, so nothing a person sees changes; what belongs to a person was already kept under their signed-in id. |
| 2026-12-08 | SEC-15, SEC-13, MOD-4 and IMP-6 changed: changing the model and making a model are now for administrators (`Auth:Admin`). Before, anyone could delete a type, delete a field and discard its values, rename a relationship, or make up to 50 databases. The model editor refuses anyone else and shows them the model without its buttons; New model is hidden from them. A blank `Auth:Admin:Claim` now counts as unset, so everyone is an administrator. |
| 2026-12-09 | REC-2 and SEC-7 fixes on the record list: clearing a sort, or moving it to another column, no longer re-sorts for ever and leaves the page stuck, and "Label all n…" now shows how many records the list matches instead of staying at 0 and greyed out. |
| 2026-12-09 | REC-1 reworded: the generated list pages are linked from a collapsible *Records* group at the end of the rail (shut by default), not one rail link each, so models with many types (the Enterprise Architect one) no longer push the other links off screen. The g numbers of Timeline, Cleanup, Model and Guide are now lower in such models. |
| 2026-12-09 | INT-7 fix: the Refresh page now reloads its counts every 1.5 seconds while a field is being asked, so Refresh now shows its progress and "Asking now." and the disabled button clear when it ends. Before, the counts were read once as the run began and stayed frozen until `r` was pressed. |
| 2026-12-10 | FUN-1: a database that times out or can’t be reached no longer ends the person’s Explore session. The page says the database is busy and keeps what was on screen, and a failed suggestion lookup is ignored. |
| 2026-12-10 | FUN-1: the search box waits 250 ms after the last key before asking the database for matching values and properties, so a typed word costs one lookup, not one per key. On the ArchiMate example the 14-CPU ceiling in the circuit load test went from about 200 people to about 550 (PERF-5). |
| 2026-12-09 | PERF-5 added: a circuit-level load test opens hundreds of real Blazor Server circuits against a running app, each searching Explore once every 10 s on the ArchiMate example (`CircuitLoadTests`, `scripts/circuit-load-test.ps1`, `scripts/circuit-load-rig.sh`). On a 14-CPU database about 200 people were comfortable and 300 were not; the database was the limit, not the app. PERF-4 and TST-9 reworded to point at it. |
| 2026-12-10 | FUN-14: the nodes and links CSV exports write a record's key in the id columns, not the graph's `type:key`, so an edited export can be imported again. |
