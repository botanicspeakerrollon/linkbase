# Changes since the remote

A review aid, not part of the app's documentation. It compares local `main` with `origin/main` (`e724c8f`): 42 commits, squashed into one, covering 126 files changed, 13975 insertions(+), 192 deletions(-).

Part 1 says what changed in terms of what people can do. Part 2 lists every changed file. Requirement ids refer to [requirements.md](requirements.md).

## Part 1: Features

### New features

**Watches (INT-5, Met).** A signed-in person can watch a record and is told, inside the app, when it is edited or deleted, or when a link to or from it is added, changed or removed.
- Every record page has a Watch button (key `w`).
- A new `/notifications` page lists what changed in watched records, and what is watched.
- The rail shows an unread count; `g n` opens the page.
- Watches and notifications belong to the person and the model (new tables `watch` and `watch_notification`).
- A built-in `watch` change hook does the work (`Watch:Enabled`), and a `watch-console` example hook is included.

**Attachments on records (INT-6, Met).** A person can attach a file to a record, from the record's own page (button *Attach a file*, key `u`). The file belongs to that record, and nothing for it appears on the Import page.
- The deployment chooses where files are kept, and each works alone or together: **in the app's database** (`Upload:Store:Database`), **at a destination** that code registers or the built-in HTTP one posts to (`Upload:Url`, which can be any address), **both** (the person can pick "only keep it here"), or **neither**, which turns the feature off.
- The record lists its attachments, and each is downloaded on demand through `GET /uploads/{id}`, from the database or fetched from its destination. A file can carry a security label, chosen only from values the person holds; people see only files whose label they could see.
- Each attach is logged (`upload_log`: who, where, label; the bytes of database-kept files are in `upload_content`). A failed send to a destination is reported, and a file also kept in the database is still attached. Settings are under `Upload:*`.

**Image fields (DAT-10, Met).** A field can now be of type `image`.
- It holds one address: `http` or `https`, or a path on the app's own site. Anything else (`javascript:`, `data:`, `file:`, spaces, over 2,000 characters) is refused.
- It is drawn as a picture on the record page and in Explore. Four demo pictures are included. DAT-4 lists the new type.

**OpenID Connect sign-in (SEC-1, SEC-4, SEC-14 to SEC-18).** With `Security:Identity=oidc`, a deployment needs only `Auth:Oidc:Authority` and `Auth:Oidc:ClientId` (and a secret if the provider wants one).
- *Administrator claim (SEC-15):* `Auth:Admin:Claim` and `Auth:Admin:Values` name who may label records and import (read text, CSV, undo). The services refuse everyone else, and the menu hides the actions. If unset, everyone is an administrator, as before.
- *Bearer tokens (SEC-16):* `Auth:Jwt:Audience` lets a provider's tokens call the API beside API keys.
- *Account page (SEC-17):* `/account` shows the claims the sign-in carried and what each model makes of them.
- *Revocation (SEC-18):* a person removed at the provider loses access within `Auth:Oidc:SessionMinutes` for a new request, and within about a minute for an open circuit.
- Sign-in was tested against a real provider (Dex). Sign-out no longer fails when the provider has no end-session endpoint.

**Who made each change (HIS-9, Met).** Each change records who made it, and each import batch who ran it. A record's History shows "by â€¦". It is blank when nobody was identified, and for older rows.

**One app time zone (OPS-9, Met).** `Time:Zone` (an IANA name; default UTC; an unknown name stops startup) sets the zone for displayed times, "today", the growth chart's months, the as-of slider, nearby-changes dates and export file names.

### Changes to existing features

- **Explore's as-of day (TIM-2).** The table, cards and exports now follow it as the graph does. They leave out records and links that did not exist yet and show that day's names and values.
- **Saved views are per user (FUN-12).** Each person has their own list and pins. Views saved before this move to the shared list that is used when nobody is identified.
- **Labelling and import (SEC-8, now Partial).** With `Auth:Admin` set they are refused for non-administrators. Nobody was checked before.
- **Revert (HIS-4).** Reverting a record's creation now takes the links it was created with, and is refused only if a link was added since. It used to fail with "Remove them first".
- **Times shown on pages** now use the app time zone (default UTC) and not the server machine's zone. Check the setting if your times looked right before.
- **Change hooks** now include the watch hooks beside `console`. Development settings turn the console hook on.

### Database and operations

- Five migrations: `AddWatches`, `AddUploadLog`, `AttachedFilesInDatabase`, `SavedViewsPerUser` and `AuditActor`. Run `model migrate` for every model. This also migrates the real model, so do it deliberately.
- New settings: `Time:Zone`, `Upload:*`, `Watch:Enabled`, `Security:Identity`, `Auth:Oidc:*`, `Auth:Admin:*`, `Auth:Jwt:Audience`. Secrets are listed by name in [operations.md](operations.md).
- New pages in Â§5.1 of the requirements: `/notifications` and `/account`.

### Documentation and tests only

- Requirements: two new groups, Testing (TST-1 to TST-10) and Delivery and deployment (DEP-1 to DEP-10, mostly Partial, since the manifests have never been applied to a real cluster). No deployment files changed.
- The in-app guide, README, reference, schema, architecture and models docs are updated for the features above, and the guides no longer name a particular model.
- New tests cover the features above, plus the model editor (hierarchy, retype, relationship, edit and delete dialogs), the new-model page, the trace dialog, record history, reverts and cleanup of records missing a required link.


## Part 2: Changed files

Status is against `origin/main` (e724c8f). A = added, M = modified. Feature links a file back to Part 1; blank means it supports several features or none.

| Area | Files | Added | Modified |
| --- | ---: | ---: | ---: |
| Core and UI | 72 | 24 | 48 |
| Data | 4 | 0 | 4 |
| Docs | 11 | 2 | 9 |
| Domains | 3 | 0 | 3 |
| Migrations | 11 | 10 | 1 |
| Other | 3 | 0 | 3 |
| Tests | 22 | 11 | 11 |
| **Total** | **126** | **47** | **79** |

### Core and UI

| Status | File | Feature |
| --- | --- | --- |
| Modified | `src/Linkbase/appsettings.Development.json` |  |
| Modified | `src/Linkbase/Components/Layout/HotkeysDialog.razor` |  |
| Modified | `src/Linkbase/Components/Layout/MainLayout.razor` |  |
| Modified | `src/Linkbase/Components/Pages/Home.razor` |  |
| Modified | `src/Linkbase/Components/Pages/UserGuide.razor` |  |
| Modified | `src/Linkbase/Core/Api/ApiKeyAuthentication.cs` | Sign-in and who |
| Modified | `src/Linkbase/Core/Cleanup/CleanupPage.razor` |  |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportService.cs` |  |
| Modified | `src/Linkbase/Core/CsvImport/CsvImportService.Values.cs` |  |
| Modified | `src/Linkbase/Core/Explore/ExplorePage.razor` |  |
| Modified | `src/Linkbase/Core/Explore/ExplorePage.razor.cs` |  |
| Modified | `src/Linkbase/Core/Explore/ExplorePage.razor.Export.cs` |  |
| Modified | `src/Linkbase/Core/Explore/ExplorePage.razor.Keyboard.cs` |  |
| Modified | `src/Linkbase/Core/Explore/LinkHistory.razor` |  |
| Modified | `src/Linkbase/Core/Explore/NearbyChangesDialog.razor` |  |
| Modified | `src/Linkbase/Core/Explore/PatternBuilder.cs` |  |
| Modified | `src/Linkbase/Core/Graph/GraphPattern.cs` |  |
| Modified | `src/Linkbase/Core/Graph/GraphRepository.cs` |  |
| Modified | `src/Linkbase/Core/History/ChangeRecorder.cs` |  |
| Modified | `src/Linkbase/Core/History/ChangeReverter.cs` |  |
| Modified | `src/Linkbase/Core/History/HistoryRepository.cs` |  |
| Modified | `src/Linkbase/Core/Home/HomeRepository.cs` |  |
| Modified | `src/Linkbase/Core/Hooks/ChangeHookKinds.cs` |  |
| Added | `src/Linkbase/Core/Hooks/WatchChangeHook.cs` | Watches |
| Modified | `src/Linkbase/Core/Import/RecentImports.razor` |  |
| Modified | `src/Linkbase/Core/Models/FieldValues.cs` |  |
| Modified | `src/Linkbase/Core/Models/ModelEditor.cs` |  |
| Modified | `src/Linkbase/Core/Models/ModelEditor.Fields.cs` |  |
| Modified | `src/Linkbase/Core/Models/ModelEditorPage.razor.cs` |  |
| Modified | `src/Linkbase/Core/Models/ModelFieldDialog.razor` |  |
| Modified | `src/Linkbase/Core/Models/ModelFile.cs` |  |
| Added | `src/Linkbase/Core/Records/ImageValue.razor` | Image fields |
| Modified | `src/Linkbase/Core/Records/RecordHistory.razor` |  |
| Modified | `src/Linkbase/Core/Records/RecordMerger.cs` |  |
| Modified | `src/Linkbase/Core/Records/RecordPage.razor` |  |
| Modified | `src/Linkbase/Core/Records/RecordRepository.cs` |  |
| Modified | `src/Linkbase/Core/Records/RecordRepository.Values.cs` |  |
| Modified | `src/Linkbase/Core/Records/RecordRepository.Writes.cs` |  |
| Added | `src/Linkbase/Core/Security/AccountInspector.cs` | Sign-in and who |
| Added | `src/Linkbase/Core/Security/AccountPage.razor` | Sign-in and who |
| Added | `src/Linkbase/Core/Security/AdminAccess.cs` | Sign-in and who |
| Added | `src/Linkbase/Core/Security/CurrentUserExtensions.cs` | Sign-in and who |
| Modified | `src/Linkbase/Core/Security/LabelRepository.cs` | Sign-in and who |
| Added | `src/Linkbase/Core/Security/Oidc/AuthSettings.cs` | Sign-in and who |
| Added | `src/Linkbase/Core/Security/Oidc/ClaimPaths.cs` | Sign-in and who |
| Added | `src/Linkbase/Core/Security/Oidc/OidcSignIn.cs` | Sign-in and who |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.Commit.cs` |  |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.cs` |  |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.Review.cs` |  |
| Modified | `src/Linkbase/Core/Staging/ImportStagingService.Undo.cs` |  |
| Added | `src/Linkbase/Core/Time/AppTime.cs` | App time zone |
| Modified | `src/Linkbase/Core/Timeline/TimelineRepository.cs` |  |
| Added | `src/Linkbase/Core/Upload/_Imports.razor` | Attachments |
| Added | `src/Linkbase/Core/Upload/FileDestinations.cs` | Attachments |
| Added | `src/Linkbase/Core/Upload/HttpFileDestination.cs` | Attachments |
| Added | `src/Linkbase/Core/Upload/IFileDestination.cs` | Attachments |
| Added | `src/Linkbase/Core/Upload/RecordAttachments.razor` | Attachments |
| Added | `src/Linkbase/Core/Upload/UploadService.cs` | Attachments |
| Modified | `src/Linkbase/Core/Views/SavedViewRepository.cs` |  |
| Added | `src/Linkbase/Core/Watching/_Imports.razor` | Watches |
| Added | `src/Linkbase/Core/Watching/NotificationsPage.razor` | Watches |
| Added | `src/Linkbase/Core/Watching/WatchBadge.cs` | Watches |
| Added | `src/Linkbase/Core/Watching/WatchRepository.cs` | Watches |
| Modified | `src/Linkbase/Linkbase.csproj` |  |
| Modified | `src/Linkbase/Program.cs` |  |
| Modified | `src/Linkbase/Startup.cs` |  |
| Modified | `src/Linkbase/wwwroot/app.css` |  |
| Added | `src/Linkbase/wwwroot/img/demo/copperfield-health.svg` | Image fields |
| Added | `src/Linkbase/wwwroot/img/demo/greenleaf-grocers.svg` | Image fields |
| Added | `src/Linkbase/wwwroot/img/demo/harbourline-ferries.svg` | Image fields |
| Added | `src/Linkbase/wwwroot/img/demo/northgate-housing.svg` | Image fields |
| Modified | `src/Linkbase/wwwroot/js/hotkeys.js` |  |

### Data

| Status | File | Feature |
| --- | --- | --- |
| Modified | `src/Linkbase/Data/Entities.cs` |  |
| Modified | `src/Linkbase/Data/HistoryEntities.cs` |  |
| Modified | `src/Linkbase/Data/LinkbaseDbContext.cs` |  |
| Modified | `src/Linkbase/Data/ModelEntities.cs` |  |

### Docs

| Status | File | Feature |
| --- | --- | --- |
| Modified | `docs/architecture.md` |  |
| Added | `docs/changed-files-vs-remote.md` |  |
| Modified | `docs/history/audit-history-plan.md` |  |
| Modified | `docs/history/change-hooks-plan.md` |  |
| Modified | `docs/history/security-design.md` | Sign-in and who |
| Added | `docs/history/watch-notifications-plan.md` | Watches |
| Modified | `docs/models.md` |  |
| Modified | `docs/operations.md` |  |
| Modified | `docs/reference.md` |  |
| Modified | `docs/requirements.md` |  |
| Modified | `docs/schema.md` |  |

### Domains

| Status | File | Feature |
| --- | --- | --- |
| Modified | `src/Linkbase/Domains/Climbing/Features/Guide/ClimbingGuidePage.razor` |  |
| Modified | `src/Linkbase/Domains/Climbing/Features/Insights/InsightsPage.razor` |  |
| Modified | `src/Linkbase/Domains/Climbing/Import/GenericAscentImportService.cs` |  |

### Migrations

| Status | File | Feature |
| --- | --- | --- |
| Added | `src/Linkbase/Data/Migrations/20261202082619_AddWatches.cs` | Watches |
| Added | `src/Linkbase/Data/Migrations/20261202082619_AddWatches.Designer.cs` | Watches |
| Added | `src/Linkbase/Data/Migrations/20261202090944_AddUploadLog.cs` | Attachments |
| Added | `src/Linkbase/Data/Migrations/20261202090944_AddUploadLog.Designer.cs` | Attachments |
| Added | `src/Linkbase/Data/Migrations/20261202091943_SavedViewsPerUser.cs` | Sign-in and who |
| Added | `src/Linkbase/Data/Migrations/20261202091943_SavedViewsPerUser.Designer.cs` | Sign-in and who |
| Added | `src/Linkbase/Data/Migrations/20261202092408_AuditActor.cs` | Sign-in and who |
| Added | `src/Linkbase/Data/Migrations/20261202092408_AuditActor.Designer.cs` | Sign-in and who |
| Added | `src/Linkbase/Data/Migrations/20261202130315_AttachedFilesInDatabase.cs` |  |
| Added | `src/Linkbase/Data/Migrations/20261202130315_AttachedFilesInDatabase.Designer.cs` |  |
| Modified | `src/Linkbase/Data/Migrations/LinkbaseDbContextModelSnapshot.cs` |  |

### Other

| Status | File | Feature |
| --- | --- | --- |
| Modified | `models/consultancy/clients.csv` |  |
| Modified | `models/consultancy/model.json` |  |
| Modified | `README.md` |  |

### Tests

| Status | File | Feature |
| --- | --- | --- |
| Added | `tests/Linkbase.Tests/AdminAccessTests.cs` | Sign-in and who |
| Added | `tests/Linkbase.Tests/AppTimeTests.cs` | App time zone |
| Modified | `tests/Linkbase.Tests/BrowserTests.cs` |  |
| Modified | `tests/Linkbase.Tests/ChangeDispatcherTests.cs` |  |
| Modified | `tests/Linkbase.Tests/EverydayUseTests.cs` |  |
| Modified | `tests/Linkbase.Tests/FieldMetadataTests.cs` |  |
| Modified | `tests/Linkbase.Tests/HistoryTests.cs` |  |
| Added | `tests/Linkbase.Tests/HttpFileDestinationTests.cs` | Attachments |
| Added | `tests/Linkbase.Tests/ImageFieldTests.cs` | Image fields |
| Modified | `tests/Linkbase.Tests/ImportAndExplorePageTests.cs` |  |
| Modified | `tests/Linkbase.Tests/ModelEditorPageTests.cs` |  |
| Modified | `tests/Linkbase.Tests/ModelTests.cs` |  |
| Added | `tests/Linkbase.Tests/NewModelPageTests.cs` |  |
| Added | `tests/Linkbase.Tests/OidcSettingsTests.cs` | Sign-in and who |
| Added | `tests/Linkbase.Tests/OidcSignInTests.cs` | Sign-in and who |
| Modified | `tests/Linkbase.Tests/SavedViewTests.cs` |  |
| Modified | `tests/Linkbase.Tests/UiTestBase.cs` |  |
| Modified | `tests/Linkbase.Tests/UpdateAndRevertTests.cs` |  |
| Added | `tests/Linkbase.Tests/UploadPageTests.cs` | Attachments |
| Added | `tests/Linkbase.Tests/UploadTests.cs` | Attachments |
| Added | `tests/Linkbase.Tests/WatchPageTests.cs` | Watches |
| Added | `tests/Linkbase.Tests/WatchTests.cs` | Watches |
