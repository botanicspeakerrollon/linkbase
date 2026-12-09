# Changes since the live version

A review aid, not part of the app's documentation. It compares this version with what was live at `c9459f36`: 338 files changed, 23982 insertions(+), 15253 deletions(-). This file isn't counted. The remote was already at `29df538`, some way past the live version, and everything since then is 54 commits and five merges, not counting updates to this file.

Part 1 says what changed in terms of what people can do. Part 2 lists every changed file. Requirement ids refer to [requirements.md](requirements.md).

## Part 1: Features

### Before upgrading

- Default labels moved out of model files into `Security:DefaultLabels`. A model file that still has one is refused, and an installation without the setting gives new records no default.
- A model with security switched on needs `model migrate` or `model setup` once, to get the new database grants and row policies.
- The history rules changed: `CountChangesInChangeSet` adds `change_set.change_count`, so a database already set up on `InitialCreate` needs `model migrate`, which also adds the new row policy where security is on.
- All earlier migrations are replaced by one, `InitialCreate`, with no upgrade path. Drop every existing database and set it up again; backups from before can't be used either ([operations](operations.md#migration-history)). Compared with the live version, the new tables are `refresh_state` and `refresh_definition_state`, with the columns `field_definition.refresh` and `link_definition.inverse`.
- `DropAppUser` removes the `app_user` table and the `user_id` column on records, import batches and justifications. Run `model migrate`, which also grants the remade `graph_nodes` view again where security is on.
- With `Auth:Admin` set, only administrators can now change a model or make a new one. Unset, as in the demo, nothing changes.
- One new page, `/refresh`. No new NuGet packages.

### New

**One label for a whole import (SEC-20, Partial).** A CSV or staged import can put one security label on everything it adds. Records already there keep theirs. `model load` and the ascent import don't offer it.

**Default labels set per installation.** `Security:DefaultLabels` gives new records and links their labels, per model, type or relationship, however they are added.

**A refresh source written in code.** A vulnerability scanner with a token, paging and a worked-out value, with a stand-in server and [a guide](refresh-sources.md). A field now names a source and request; how it is asked is configured with the source. Refresh is for administrators, and its calls run side by side.

**A field can be refreshed from an outside source on a schedule (INT-7, Partial).** A field in a model file can say where its value comes from and how often to ask.
- Sources answer JSON over HTTP and are named under `Refresh:Sources`, each with its own rate limit and sign-in. Only public addresses are asked, unless a source sets `AllowInsecure`.
- Each field sets how often it is checked, optionally a daily time window, and which records it applies to.
- A background service does the work. A Refresh page and `refresh` commands show and run it.
- A refreshed field is read-only, and the record page says when it was last checked and where the value came from.
- A replay mode plays a source's answers from a file, so a demo needs no server.

**A monitored ArchiMate demo.** 60 application components have an `is_running` field refreshed from a stand-in monitoring system. By default the app replays a script; the optional `apm` service in `docker-compose.demo.yml` answers over HTTP instead.

**Relationships can be named from both ends (DAT-11, Met).** A relationship can have an inverse name, set with `inverse` in a model file or "Inverse name" in the model editor.
- Links are still stored once.
- The record page, Explore's menu, pattern builder and trace, and the link dialog read the name that fits the direction. A relationship that reads the same both ways shows as `X ↔`.
- API link groups carry the name in `name`.
- The consultancy and ArchiMate demo models name every inverse, such as a team HAS_MEMBER a person. A demo that is already set up needs resetting to show them.

**The demo on OpenShift (DEP-11, Partial).** An `openshift-demo` overlay runs the demo and its monitoring server on a cluster. It has never been applied to a real cluster.

**A collapsible Records group in the rail (REC-1).** The generated list pages are linked from one *Records* group at the end of the rail, shut unless the current page is one of them, so a model with many types no longer pushes the other links off screen. The `g` numbers of Timeline, Cleanup, Model and Guide are lower in such models.

**The demo writes an audit log.** `appsettings.Demo.json` turns on the `audit-log` hook with the `console` kind.

**A C4 container diagram,** `docs/diagrams/c4-containers.svg`.

### Fixed

- **Only administrators change or make models (SEC-13, SEC-15).** Before, anyone could delete a type, delete a field with its values, rename a relationship or make up to 50 databases. Others now see the Model page without its buttons, and no New model. What an administrator may do is listed in [operations](operations.md#administrators). A blank `Auth:Admin:Claim` counts as unset.
- **Refresh now showed no progress (INT-7).** The Refresh page read its counts once as a run began, so the numbers and "Asking now." stayed frozen until `r` was pressed. It now looks again every 1.5 seconds while a field is being asked, and stops when none is.
- **Sorting a record list could freeze it (REC-2).** Clearing a sort, or moving it to another column, set off an endless re-sort.
- **"Label all n…" stayed at 0 (SEC-7)** and greyed out, however many records the list held.
- **Attachment downloads (INT-6).** A download address now names its model, `/uploads/{model}/{id}`. Before, an attachment in any model but the first was missing, or another model's file came back. The old `/uploads/{id}` address is gone.
- **History is kept back by the database (SEC-2).** With security on, a history entry about a record or link the viewer can't see, or one since deleted, can't be read even by a query that forgets to filter, and a viewer can't change or remove entries. Reverting a change that is partly hidden is refused (HIS-4).
- **What a viewer can see.** An [audit of read paths](history/read-path-audit.md) found 14 places showing, or letting someone change, what their grants don't cover, importing among them. All are closed. With security on, an import is now visible only to whoever made it.
- **Model edits from a partial view (SEC-22).** With security on, an edit that rewrites or checks records or links is refused unless the editor can see all of them. Before, hidden ones kept the old name or value.
- **Masked fields and model edits (SEC-23).** Renaming or deleting a field no longer unmasks its values or history, and a field partly hidden from the editor can't be changed.
- **Hidden values in names (SEC-24).** A name template can't use a labelled or locked field, and a field in a name can't be locked.
- **Hidden levels in hierarchies (SEC-25).** A hierarchy can't be by a labelled or locked field, and its level field can't be locked.
- **Model files** load without a column for every field; only required and structural columns are needed.
- **Model editor.** It linked to a history page that doesn't exist. It now points at the recent changes on Home.
- **Keyboard help.** The `?` dialog lists the Model page's `s` key.
- **Guides.** The in-app guide covers the model editor and sign-in, and the climbing guide's colour for Area matches the model.
- **Replay in the published image** works, and the record page names the replay file as the source.
- **Restore script.** Its closing message now says to run `model migrate`. The recovery rehearsal compares the current table names.

### Tidied

- **Climbing is out of the generic core (MOD-15).** Its vocabularies moved into the climbing module, and each module names its own import sources. Home's recent imports now show "CSV" or "UKC" rather than the stored code.
- **No more single owner column (ASM-1).** `user_id` was always 1, so it and its filters are gone. Nothing a person sees changes.
- **The language model features are registered on their own** (`AddLinkbaseLlm`), apart from the core services. With `Extraction:Enabled` false, Explore no longer creates the Ask box at all; before, it was created and showed nothing.

### Documentation, data and tests only

- More tests, mainly of refresh sources, page fetching, sign-in handlers, attachments, notifications, cleanup and the timeline. A trace tree test that could fail on a redraw is fixed. A second round covers the model editor's refusals, history wording, security settings, outside server answers, record lists, the trace tree, CSV links and labels, and records the figures in [test coverage](test-coverage.md). A third covers the record page and its history, the Explore canvas and keys, the model page and the New model page. A fourth covers file uploads, the model page, the staged import review, and the add-link and trace dialogs. A fifth went after branch coverage: the question checker, the search phrase's ranking, the revert refusals and the Explore keys, with stored JSON objects and CSV cells now read in one place each.
- Whitespace fixed so that CI's formatting check passes. It was failing before these changes too.
- A circuit-level load test (PERF-5): `scripts/circuit-load-test.ps1` opens hundreds of real Blazor Server circuits against a running app, and `scripts/circuit-load-rig.sh` builds a copy of the demo stack to run it against. [performance.md](performance.md) has the results and what resources buy against what needs a different design.
- The Explore search box waits 250 ms after the last key before asking the database for matching values, which took the load test's ceiling from about 200 to about 550 people (FUN-1, PERF-5).
- The Explore CSV exports write a record's key in the `id`, `source_id` and `target_id` columns, not the graph's `type:key`, so an edited export can be imported again (FUN-14).
- New guides to [migrations](migrations.md) and to [learning the stack](learning.md), and a test that the generated migration script runs.
- Requirements corrected in several places, and DEP-9's status reworded.
- Architecture, reference, operations, schema, models, Postgres, performance and README docs brought up to date. The performance figures are marked as measured on an earlier schema.
- The code model's data files are regenerated.
- Plans for field refresh and inverse names are in `docs/history/`. Everything there is now marked as a record of why, not a description of the app.
- The docs were checked against the code and corrected, among them the `types` example and the `PerSecond` limit in the models and operations docs. The Account page now says an administrator also covers the Refresh page.
- A browser test that failed because it clicked before the page was interactive is fixed, and browser assertions now wait up to 30 s.
- Test databases now pool their connections, so a run on Windows no longer leaves thousands of sockets waiting to close. Test connections also wait up to 60 s, not 15 s, because connections through Docker Desktop now and then stall that long. An Explore page test that sometimes failed, because its helper returned while a search was still finishing, now waits for the page to be idle.
- A [security audit against NIST publications](security-audit-nist.md). It lists open findings and changes no code.

## Part 2: Changed files

Status is against `c9459f36`. Feature links a file back to Part 1; blank means it supports several features or none.

| Area | Files | Added | Modified | Renamed | Removed |
| --- | ---: | ---: | ---: | ---: | ---: |
| Core and UI | 142 | 27 | 97 | 4 | 14 |
| Docs | 26 | 9 | 17 | 0 | 0 |
| Models | 20 | 6 | 14 | 0 | 0 |
| Other | 56 | 45 | 10 | 1 | 0 |
| Tests | 94 | 48 | 46 | 0 | 0 |
| **Total** | **338** | **135** | **184** | **5** | **14** |

### Core and UI

| Status | File | Feature |
| --- | --- | --- |
| Modified | `src/Linkbase/Components/Layout/HotkeysDialog.razor` | Fixes |
| Modified | `src/Linkbase/Components/Layout/MainLayout.razor` | Field refresh (INT-7), Records group |
| Modified | `src/Linkbase/Components/Pages/Home.razor` | Core cleanup |
| Modified | `src/Linkbase/Components/Pages/UserGuide.razor` | Fixes |
| Modified | `src/Linkbase/Core/Api/ApiEndpoints.cs` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/Cleanup/CleanupRepository.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportPanel.razor` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportPanel.razor.cs` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportService.Reading.cs` | Branch clean-up |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportService.Staging.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportService.Values.cs` | Branch clean-up |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportService.cs` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/DomainRegistry.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/Explore/AskBox.razor` | Core cleanup |
| Modified | `src/Linkbase/Core/Explore/ExplorePage.razor` | Inverse names (DAT-11) |
| Added | `src/Linkbase/Core/Explore/DatabaseTrouble.cs` | Tells a database that did not answer from a bug (FUN-1) |
| Modified | `src/Linkbase/Core/Explore/ExplorePage.razor.cs` | Inverse names (DAT-11), database trouble caught (FUN-1) |
| Modified | `src/Linkbase/Core/Explore/PathDialog.razor` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/Explore/PatternBuilder.cs` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/Explore/PatternSearchBar.razor` | Search box waits for a pause, database trouble caught (FUN-1) |
| Modified | `src/Linkbase/Core/Explore/TraceDialog.razor` | Inverse names (DAT-11) |
| Added | `src/Linkbase/Core/Extraction/ExtractionSettings.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/Extraction/ModelExtractionService.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Graph/GraphPattern.cs` |  |
| Modified | `src/Linkbase/Core/Graph/GraphRepository.cs` |  |
| Added | `src/Linkbase/Core/Graph/RelationshipNames.cs` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/History/ChangeRecorder.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/History/ChangeReverter.cs` | Field refresh (INT-7) |
| Modified | `src/Linkbase/Core/History/HistoryRepository.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Home/HomeRepository.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/IDomainModule.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/Import/ImportHubPage.razor` | Core cleanup |
| Added | `src/Linkbase/Core/JsonObjects.cs` | Branch clean-up |
| Modified | `src/Linkbase/Core/Models/CurrentModel.cs` | Default labels |
| Modified | `src/Linkbase/Core/Models/ModelCommands.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Models/ModelCreator.cs` | Download fix (INT-6) |
| Modified | `src/Linkbase/Core/Models/ModelEditor.Fields.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Models/ModelEditor.Relationships.cs` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/Models/ModelEditor.Types.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Models/ModelEditor.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Models/ModelEditorModels.cs` |  |
| Modified | `src/Linkbase/Core/Models/ModelEditorPage.razor` |  |
| Modified | `src/Linkbase/Core/Models/ModelEditorPage.razor.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Models/ModelFile.cs` | Default labels |
| Modified | `src/Linkbase/Core/Models/ModelLoader.cs` | Model loading |
| Modified | `src/Linkbase/Core/Models/ModelRelationshipDialog.razor` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/Models/ModelSetup.cs` | Fixes |
| Modified | `src/Linkbase/Core/Models/NewModelPage.razor` | Administrators (SEC-15) |
| Modified | `src/Linkbase/Core/Paths/PathRepository.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/Paths/TraceRepository.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/Records/DerivedRecordWriter.cs` | Default labels |
| Modified | `src/Linkbase/Core/Records/ExternalRefRepository.cs` |  |
| Modified | `src/Linkbase/Core/Records/LinkDialog.razor` | Inverse names (DAT-11) |
| Modified | `src/Linkbase/Core/Records/RecordHistory.razor` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Records/RecordListPage.razor` | Fixes |
| Modified | `src/Linkbase/Core/Records/RecordMerger.cs` | Core cleanup |
| Modified | `src/Linkbase/Core/Records/RecordModels.cs` |  |
| Modified | `src/Linkbase/Core/Records/RecordPage.razor` | Field refresh (INT-7) |
| Modified | `src/Linkbase/Core/Records/RecordReader.cs` |  |
| Modified | `src/Linkbase/Core/Records/RecordRepository.Values.cs` | Branch clean-up |
| Modified | `src/Linkbase/Core/Records/RecordRepository.Writes.cs` | Viewer lockdown (SEC-9) |
| Added | `src/Linkbase/Core/Refresh/Examples/VulnerabilityScannerSourceKind.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/HttpJsonSourceKind.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/JsonPath.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/ModelRefresh.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/PropertyRefreshRunner.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/PropertyRefreshService.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshCommands.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshCoordinator.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshPage.razor` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshRepository.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshSlots.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshSources.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/RefreshTransports.cs` | Field refresh (INT-7) |
| Added | `src/Linkbase/Core/Refresh/_Imports.razor` | Field refresh (INT-7) |
| Modified | `src/Linkbase/Core/RepoPaths.cs` | Fixes |
| Modified | `src/Linkbase/Core/Security/AccountPage.razor` |  |
| Modified | `src/Linkbase/Core/Security/AdminAccess.cs` | Administrators (SEC-15) |
| Added | `src/Linkbase/Core/Security/DefaultLabels.cs` | Default labels |
| Modified | `src/Linkbase/Core/Security/FieldPolicy.cs` | Viewer lockdown (SEC-9) |
| Added | `src/Linkbase/Core/Security/LabelFields.razor` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/Security/LabelRepository.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Security/LoaderLabels.cs` | Default labels |
| Modified | `src/Linkbase/Core/Security/Oidc/AuthSettings.cs` |  |
| Modified | `src/Linkbase/Core/Security/RowSecurity.cs` | Viewer lockdown (SEC-9) |
| Added | `src/Linkbase/Core/Staging/ImportAccess.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Staging/ImportStagingModels.cs` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.Commit.cs` | Default labels |
| Added | `src/Linkbase/Core/Staging/ImportStagingService.Label.cs` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.Review.cs` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.Undo.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Staging/StagedImportPage.razor` | Import label (SEC-20) |
| Modified | `src/Linkbase/Core/Timeline/TimelineRepository.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Core/Upload/FileDestinations.cs` | Download fix (INT-6) |
| Modified | `src/Linkbase/Core/Upload/IFileDestination.cs` |  |
| Modified | `src/Linkbase/Core/Upload/RecordAttachments.razor` | Download fix (INT-6) |
| Modified | `src/Linkbase/Core/Upload/UploadService.cs` |  |
| Modified | `src/Linkbase/Core/Watching/WatchRepository.cs` | Viewer lockdown (SEC-9) |
| Added | `src/Linkbase/Data/DataSources.cs` | Core cleanup |
| Modified | `src/Linkbase/Data/Entities.cs` | Core cleanup |
| Modified | `src/Linkbase/Data/Enums.cs` | Core cleanup |
| Modified | `src/Linkbase/Data/HistoryEntities.cs` |  |
| Modified | `src/Linkbase/Data/LinkbaseDbContext.cs` | Default labels |
| Modified | `src/Linkbase/Data/LinkbaseValidationException.cs` | Viewer lockdown (SEC-9) |
| Removed | `src/Linkbase/Data/Migrations/20261115053007_InitialCreate.Designer.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261115234803_AddChangeEvent.Designer.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261115234803_AddChangeEvent.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261116000422_AddApiKey.Designer.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261116000422_AddApiKey.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261116005233_AddHookPosition.Designer.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261116005233_AddHookPosition.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202082619_AddWatches.Designer.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202082619_AddWatches.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202090944_AddUploadLog.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202091943_SavedViewsPerUser.Designer.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202091943_SavedViewsPerUser.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202092408_AuditActor.cs` | Migration squash |
| Removed | `src/Linkbase/Data/Migrations/20261202130315_AttachedFilesInDatabase.cs` | Migration squash |
| Renamed | `src/Linkbase/Data/Migrations/20261208000000_InitialCreate.Designer.cs` (was `src/Linkbase/Data/Migrations/20261202130315_AttachedFilesInDatabase.Designer.cs`) | Migration squash |
| Renamed | `src/Linkbase/Data/Migrations/20261208000000_InitialCreate.cs` (was `src/Linkbase/Data/Migrations/20261115053007_InitialCreate.cs`) | Migration squash |
| Renamed | `src/Linkbase/Data/Migrations/20261208101430_CountChangesInChangeSet.Designer.cs` (was `src/Linkbase/Data/Migrations/20261202092408_AuditActor.Designer.cs`) | History row policy |
| Added | `src/Linkbase/Data/Migrations/20261208101430_CountChangesInChangeSet.cs` | History row policy |
| Renamed | `src/Linkbase/Data/Migrations/20261208200907_DropAppUser.Designer.cs` (was `src/Linkbase/Data/Migrations/20261202090944_AddUploadLog.Designer.cs`) | Core cleanup |
| Added | `src/Linkbase/Data/Migrations/20261208200907_DropAppUser.cs` | Core cleanup |
| Modified | `src/Linkbase/Data/Migrations/LinkbaseDbContextModelSnapshot.cs` |  |
| Modified | `src/Linkbase/Data/ModelEntities.cs` |  |
| Added | `src/Linkbase/Data/RefreshEntities.cs` | Field refresh (INT-7) |
| Modified | `src/Linkbase/Domains/Climbing/ClimbingDomain.cs` | Core cleanup |
| Added | `src/Linkbase/Domains/Climbing/ClimbingEnums.cs` | Core cleanup |
| Modified | `src/Linkbase/Domains/Climbing/Data/GenericTripService.cs` | Branch clean-up |
| Modified | `src/Linkbase/Domains/Climbing/Data/LogbookRepository.cs` | Viewer lockdown (SEC-9) |
| Modified | `src/Linkbase/Domains/Climbing/Features/Guide/ClimbingGuidePage.razor` | Fixes |
| Added | `src/Linkbase/Domains/Climbing/Import/ClimbingSources.cs` | Core cleanup |
| Modified | `src/Linkbase/Domains/Climbing/Import/Corrections.cs` | Core cleanup |
| Modified | `src/Linkbase/Domains/Climbing/Import/GenericAscentImportService.cs` | Default labels |
| Modified | `src/Linkbase/Domains/Climbing/Import/GenericImportCommands.cs` | Core cleanup |
| Modified | `src/Linkbase/Domains/Climbing/Import/MountainProjectParser.cs` | Core cleanup |
| Modified | `src/Linkbase/Domains/Climbing/Import/ParsedAscent.cs` | Core cleanup |
| Modified | `src/Linkbase/Domains/Climbing/Import/UkcParser.cs` | Core cleanup |
| Modified | `src/Linkbase/Program.cs` |  |
| Modified | `src/Linkbase/Startup.cs` | Field refresh (INT-7) |
| Modified | `src/Linkbase/appsettings.Demo.json` | Field refresh (INT-7) |
| Modified | `src/Linkbase/appsettings.Development.json` | Default labels |

### Docs

| Status | File | Feature |
| --- | --- | --- |
| Modified | `docs/README.md` |  |
| Modified | `docs/architecture.md` | Field refresh (INT-7) |
| Added | `docs/diagrams/c4-containers.svg` | C4 diagram |
| Modified | `docs/history/api-plan.md` |  |
| Modified | `docs/history/audit-history-plan.md` |  |
| Modified | `docs/history/change-hooks-plan.md` |  |
| Modified | `docs/history/deployment-plan.md` |  |
| Modified | `docs/history/extensibility-plan.md` |  |
| Added | `docs/history/inverse-relationships-plan.md` | Inverse names (DAT-11) |
| Added | `docs/history/property-refresh-plan.md` | Field refresh (INT-7) |
| Added | `docs/history/read-path-audit.md` | Viewer lockdown (SEC-9) |
| Modified | `docs/history/relationship-attributes.md` |  |
| Modified | `docs/history/security-design.md` |  |
| Modified | `docs/history/watch-notifications-plan.md` |  |
| Added | `docs/learning.md` |  |
| Added | `docs/migrations.md` |  |
| Modified | `docs/models.md` | Field refresh (INT-7) |
| Modified | `docs/operations.md` | Field refresh (INT-7) |
| Modified | `docs/performance.md` | Field refresh (INT-7), circuit load test (PERF-5) |
| Modified | `docs/postgres.md` |  |
| Modified | `docs/reference.md` | Field refresh (INT-7), search box pause (FUN-1) |
| Added | `docs/refresh-sources.md` | Field refresh (INT-7) |
| Modified | `docs/requirements.md` | Field refresh (INT-7), circuit load test (PERF-5) |
| Modified | `docs/schema.md` | Migration squash |
| Added | `docs/security-audit-nist.md` | NIST audit |
| Added | `docs/test-coverage.md` | More tests |

### Models

| Status | File | Feature |
| --- | --- | --- |
| Added | `models/archimate/apm/kustomization.yaml` | Field refresh (INT-7) |
| Added | `models/archimate/apm/replay.csv` | Field refresh (INT-7) |
| Added | `models/archimate/apm/server.py` | Field refresh (INT-7) |
| Modified | `models/archimate/app_components.csv` | Field refresh (INT-7) |
| Modified | `models/archimate/generate.py` | Field refresh (INT-7) |
| Modified | `models/archimate/model.json` | Field refresh (INT-7) |
| Added | `models/archimate/scanner/kustomization.yaml` | Field refresh (INT-7) |
| Added | `models/archimate/scanner/replay.csv` | Field refresh (INT-7) |
| Added | `models/archimate/scanner/server.py` | Field refresh (INT-7) |
| Modified | `models/consultancy/import-demo/README.md` |  |
| Modified | `models/consultancy/model.json` | Default labels |
| Modified | `models/financial-demo/README.md` |  |
| Modified | `models/linkbase-code/doc_covers.csv` | Code model data |
| Modified | `models/linkbase-code/doc_links.csv` | Code model data |
| Modified | `models/linkbase-code/doc_mentions.csv` | Code model data |
| Modified | `models/linkbase-code/docs.csv` | Code model data |
| Modified | `models/linkbase-code/files.csv` | Code model data |
| Modified | `models/linkbase-code/folders.csv` | Code model data |
| Modified | `models/linkbase-code/types.csv` | Code model data |
| Modified | `models/swiss-rail/import-demo/README.md` |  |

### Other

| Status | File | Feature |
| --- | --- | --- |
| Modified | `.gitignore` |  |
| Modified | `CLAUDE.md` | Viewer lockdown (SEC-9) |
| Modified | `README.md` | Field refresh (INT-7), circuit load test (PERF-5) |
| Modified | `deploy/README.md` | OpenShift demo (DEP-11) |
| Modified | `deploy/azure/README.md` | Migration squash |
| Modified | `deploy/azure/deploy.ps1` | Migration squash |
| Added | `deploy/kustomize/apm-demo/apm.yaml` | OpenShift demo (DEP-11) |
| Added | `deploy/kustomize/apm-demo/kustomization.yaml` | OpenShift demo (DEP-11) |
| Added | `deploy/kustomize/apm-demo/scanner.yaml` | Field refresh (INT-7) |
| Modified | `deploy/kustomize/overlays/dev/kustomization.yaml` | OpenShift demo (DEP-11) |
| Added | `deploy/kustomize/overlays/openshift-demo/config.yaml` | OpenShift demo (DEP-11) |
| Added | `deploy/kustomize/overlays/openshift-demo/kustomization.yaml` | OpenShift demo (DEP-11) |
| Added | `deploy/kustomize/overlays/openshift-demo/networkpolicy.yaml` | OpenShift demo (DEP-11) |
| Added | `deploy/kustomize/throwaway-postgres/kustomization.yaml` | OpenShift demo (DEP-11) |
| Renamed | `deploy/kustomize/throwaway-postgres/postgres.yaml` (was `deploy/kustomize/overlays/dev/postgres.yaml`) | OpenShift demo (DEP-11) |
| Modified | `docker-compose.demo.yml` | Field refresh (INT-7) |
| Added | `nuget-packages/anglesharp.1.5.2.nupkg` |  |
| Added | `nuget-packages/anglesharp.1.8.6.nupkg` |  |
| Added | `nuget-packages/anglesharp.css.1.2.0.nupkg` |  |
| Added | `nuget-packages/anglesharp.diffing.1.1.1.nupkg` |  |
| Added | `nuget-packages/bunit.2.13.3.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.authorization.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.analyzers.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.authorization.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.forms.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.web.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.webassembly.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.components.webassembly.authentication.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.aspnetcore.metadata.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.caching.abstractions.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.caching.memory.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.configuration.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.configuration.abstractions.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.configuration.binder.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.configuration.fileextensions.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.configuration.json.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.dependencyinjection.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.dependencyinjection.abstractions.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.diagnostics.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.diagnostics.abstractions.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.fileproviders.abstractions.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.fileproviders.physical.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.filesystemglobbing.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.localization.abstractions.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.logging.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.logging.abstractions.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.options.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.options.configurationextensions.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.primitives.10.0.14.nupkg` |  |
| Added | `nuget-packages/microsoft.extensions.validation.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.jsinterop.10.0.13.nupkg` |  |
| Added | `nuget-packages/microsoft.jsinterop.webassembly.10.0.13.nupkg` |  |
| Added | `nuget-packages/smartreader.0.11.1.nupkg` |  |
| Added | `scripts/circuit-load-rig.sh` | Circuit load test (PERF-5) |
| Added | `scripts/circuit-load-test.ps1` | Circuit load test (PERF-5) |
| Modified | `scripts/rehearse-recovery.ps1` |  |
| Modified | `scripts/restore-db.ps1` |  |

### Tests

| Status | File | Feature |
| --- | --- | --- |
| Added | `tests/Linkbase.Tests/AddLinkAndTraceDialogTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/AdminAccessTests.cs` | Administrators (SEC-15) |
| Modified | `tests/Linkbase.Tests/AskTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/BrowserTests.cs` | Browser test fix |
| Modified | `tests/Linkbase.Tests/ChangeRecorderCoverageTests.cs` | Default labels |
| Added | `tests/Linkbase.Tests/CircuitLoad/HeadlessCircuit.cs` | Circuit load test (PERF-5) |
| Added | `tests/Linkbase.Tests/CircuitLoad/MessagePackLite.cs` | Circuit load test (PERF-5) |
| Added | `tests/Linkbase.Tests/CircuitLoad/RenderBatchReader.cs` | Circuit load test (PERF-5) |
| Added | `tests/Linkbase.Tests/CircuitLoadTests.cs` | Circuit load test (PERF-5) |
| Added | `tests/Linkbase.Tests/SearchBarLookupTests.cs` | Search box waits for a pause, database trouble (FUN-1) |
| Added | `tests/Linkbase.Tests/ChangeReverterRefusalTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/ChromiumLauncher.cs` | Browser test fix |
| Added | `tests/Linkbase.Tests/CleanupAndTimelinePageTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/ClimbingHookTests.cs` | Default labels |
| Modified | `tests/Linkbase.Tests/ClimbingStore.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/CsvImportTests.cs` | Import label (SEC-20) |
| Added | `tests/Linkbase.Tests/DefaultLabelsTests.cs` | Default labels |
| Added | `tests/Linkbase.Tests/DropAppUserMigrationTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/EdgeCaseTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/EverydayUseTests.cs` | Viewer lockdown (SEC-9) |
| Added | `tests/Linkbase.Tests/ExploreCanvasAndKeyTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/ExploreKeyGuardTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/ExtractionMatchingTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/FieldLabelModelTests.cs` | Viewer lockdown (SEC-9) |
| Modified | `tests/Linkbase.Tests/GenericImportTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/GradeRankingEdgeCaseTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/GradeRankingTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/HierarchyTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/HistoryTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/HistoryWordingTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/HttpJsonSourceKindTests.cs` | Field refresh (INT-7) |
| Modified | `tests/Linkbase.Tests/ImportAndExplorePageTests.cs` | Core cleanup, a search that times out (FUN-1) |
| Added | `tests/Linkbase.Tests/ImportLabelTests.cs` | Import label (SEC-20) |
| Modified | `tests/Linkbase.Tests/ImportStagingTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/InverseRelationshipTests.cs` | Inverse names (DAT-11) |
| Added | `tests/Linkbase.Tests/JsonObjectsTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/JsonPathTests.cs` | Field refresh (INT-7) |
| Modified | `tests/Linkbase.Tests/LabelsTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/LinkHistoryAndLabelFieldTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/LogbookRepositoryTests.cs` | Viewer lockdown (SEC-9) |
| Modified | `tests/Linkbase.Tests/MadeUpLogbook.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/MigrationScriptTests.cs` |  |
| Modified | `tests/Linkbase.Tests/ModelCreatorTests.cs` | Administrators (SEC-15) |
| Added | `tests/Linkbase.Tests/ModelEditorPageSecondThoughtTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/ModelEditorPageTests.cs` | Administrators (SEC-15) |
| Added | `tests/Linkbase.Tests/ModelEditorRefusalTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/ModelExtractionTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/ModelLoaderTests.cs` | Model loading |
| Added | `tests/Linkbase.Tests/ModelPagesCornerTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/ModelRefreshTests.cs` | Field refresh (INT-7) |
| Modified | `tests/Linkbase.Tests/ModelTests.cs` |  |
| Modified | `tests/Linkbase.Tests/ModuleOwnedTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/NearbyChangesDialogTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/NewModelPageTests.cs` | Administrators (SEC-15) |
| Added | `tests/Linkbase.Tests/NotificationsPageTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/OidcSettingsTests.cs` | Administrators (SEC-15) |
| Modified | `tests/Linkbase.Tests/PageTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/PageTextFetcherTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/PatternBuilderRankEdgeTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/PatternCheckerEdgeTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/PostgresFixture.cs` | Test socket fix |
| Modified | `tests/Linkbase.Tests/ParserEdgeCaseTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/ParserTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/PropertyRefreshRunnerTests.cs` | Field refresh (INT-7) |
| Added | `tests/Linkbase.Tests/RecordAttachmentsTests.cs` | Download fix (INT-6) |
| Added | `tests/Linkbase.Tests/RecordListAndReviewPageTests.cs` | Fixes |
| Added | `tests/Linkbase.Tests/RecordListBrowserTests.cs` | Fixes |
| Added | `tests/Linkbase.Tests/RecordPageAndHistoryTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/RecordTests.cs` | Default labels |
| Added | `tests/Linkbase.Tests/RefreshAnswerTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/RefreshCommandsTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/RefreshConfigurationTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/RefreshDemoTests.cs` | Field refresh (INT-7) |
| Added | `tests/Linkbase.Tests/RefreshNowPageTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/RefreshPageTests.cs` | Field refresh (INT-7) |
| Added | `tests/Linkbase.Tests/RefreshSlotsTests.cs` | Field refresh (INT-7) |
| Added | `tests/Linkbase.Tests/RefreshTransportTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/RepoPathsTests.cs` | Fixes |
| Added | `tests/Linkbase.Tests/RestrictedViewerTests.cs` | Viewer lockdown (SEC-9) |
| Added | `tests/Linkbase.Tests/RowSecurityConnectionTests.cs` | Viewer lockdown (SEC-9) |
| Added | `tests/Linkbase.Tests/RowSecurityTableTests.cs` | Viewer lockdown (SEC-9) |
| Modified | `tests/Linkbase.Tests/RowSecurityTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/SavedViewTests.cs` |  |
| Modified | `tests/Linkbase.Tests/SchemaTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/SecurityLabelsTests.cs` | Default labels |
| Added | `tests/Linkbase.Tests/SecuritySectionProblemTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/SignInHandlerTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/SnakeCaseEnumConverterTests.cs` | Core cleanup |
| Added | `tests/Linkbase.Tests/StagedReviewDetailTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/TestLabels.cs` | Default labels |
| Modified | `tests/Linkbase.Tests/TestModels.cs` | Default labels |
| Added | `tests/Linkbase.Tests/TraceAndLinkImportPageTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/TripBuilderTests.cs` | Core cleanup |
| Modified | `tests/Linkbase.Tests/UiTestBase.cs` |  |
| Modified | `tests/Linkbase.Tests/UpdateAndRevertTests.cs` | Viewer lockdown (SEC-9) |
| Added | `tests/Linkbase.Tests/UploadAnswerAndModelServerTests.cs` | More tests |
| Modified | `tests/Linkbase.Tests/UploadDownloadTests.cs` | Download fix (INT-6) |
| Added | `tests/Linkbase.Tests/UploadFailureAndLabelTests.cs` | More tests |
| Added | `tests/Linkbase.Tests/VulnerabilityScannerSourceKindTests.cs` | Field refresh (INT-7) |
