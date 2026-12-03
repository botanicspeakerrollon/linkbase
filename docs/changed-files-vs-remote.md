# Changes since the remote

A review aid, not part of the app's documentation. It compares local `main` with `origin/main` (`726e04e`): 9 commits, squashed into one, covering 26 files changed, 4008 insertions(+), 1022 deletions(-).

Part 1 says what changed in terms of what people can do. Part 2 lists every changed file. Requirement ids refer to [requirements.md](requirements.md).

## Part 1: Features

### New

**The demo can take attachments (DEM-6, Met).** A visitor to the demo can attach a file to any record and download it again, with nothing to set up.
- The files are kept in the demo's database, so `docker compose -f docker-compose.demo.yml down -v` deletes them too.
- The demo allows up to 100 MB a file. The app's default elsewhere stays 10 MB.
- A hosted demo takes uploads from anyone who can reach it. `Upload__Store__Database=false` switches that off.

**Lines of code in the code model.** In the `linkbase-code` example model, folders, source files and types now have a `lines` field.
- It counts code only: blank and comment-only lines are left out. A doc's `lines` is still its whole length.
- The generator prints the total by language.

### Fixed

- **Downloading an attachment (INT-6).** It failed for anyone signed in through `principal`, `oidc` or `demo` identity. People who may see a file can now download it.
- **Row security set-up.** Setting up two databases at the same time could fail while creating the shared database role.
- **A missing space** in the text of the attach panel.

### Documentation, data and tests only

- The code model's data files are regenerated from the current source.
- The operations doc no longer lists `Upload__Record__Type` and `Upload__Record__DetailField`, which do not exist.
- The Azure demo doc says who can upload, and how much.
- Two model editor tests that failed or hung the run are fixed. The page itself was behaving.
- New tests cover attachment downloads by signed-in people and the row security fix.

No new migrations, packages or pages.

## Part 2: Changed files

Status is against `origin/main` (726e04e). A = added, M = modified. Feature links a file back to Part 1; blank means it supports several features or none.

| Area | Files | Added | Modified |
| --- | ---: | ---: | ---: |
| Core and UI | 4 | 0 | 4 |
| Docs | 4 | 0 | 4 |
| Models | 12 | 0 | 12 |
| Other | 3 | 0 | 3 |
| Tests | 3 | 1 | 2 |
| **Total** | **26** | **1** | **25** |

### Core and UI

| Status | File | Feature |
| --- | --- | --- |
| Modified | `src/Linkbase/appsettings.Demo.json` | Demo attachments |
| Modified | `src/Linkbase/Core/Security/RowSecurity.cs` | Row security |
| Modified | `src/Linkbase/Core/Upload/FileDestinations.cs` | Attachment fixes |
| Modified | `src/Linkbase/Core/Upload/RecordAttachments.razor` | Attachment fixes |

### Docs

| Status | File | Feature |
| --- | --- | --- |
| Modified | `docs/changed-files-vs-remote.md` |  |
| Modified | `docs/models.md` | Code model |
| Modified | `docs/operations.md` |  |
| Modified | `docs/requirements.md` |  |

### Models

| Status | File | Feature |
| --- | --- | --- |
| Modified | `models/linkbase-code/doc_covers.csv` | Code model |
| Modified | `models/linkbase-code/doc_links.csv` | Code model |
| Modified | `models/linkbase-code/doc_mentions.csv` | Code model |
| Modified | `models/linkbase-code/docs.csv` | Code model |
| Modified | `models/linkbase-code/files.csv` | Code model |
| Modified | `models/linkbase-code/folders.csv` | Code model |
| Modified | `models/linkbase-code/generate.py` | Code model |
| Modified | `models/linkbase-code/implements.csv` | Code model |
| Modified | `models/linkbase-code/model.json` | Code model |
| Modified | `models/linkbase-code/tests.csv` | Code model |
| Modified | `models/linkbase-code/types.csv` | Code model |
| Modified | `models/linkbase-code/uses.csv` | Code model |

### Other

| Status | File | Feature |
| --- | --- | --- |
| Modified | `deploy/azure/README.md` | Demo attachments |
| Modified | `docker-compose.demo.yml` | Demo attachments |
| Modified | `README.md` | Demo attachments |

### Tests

| Status | File | Feature |
| --- | --- | --- |
| Modified | `tests/Linkbase.Tests/ModelEditorPageTests.cs` | Test fixes |
| Modified | `tests/Linkbase.Tests/RowSecurityTests.cs` | Row security |
| Added | `tests/Linkbase.Tests/UploadDownloadTests.cs` | Attachment fixes |
