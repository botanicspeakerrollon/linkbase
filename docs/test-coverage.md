# Test coverage

A record of how much of the app the tests run, so a later measurement has something to compare with. It is a snapshot: nothing updates it by itself. How to measure is in the [README](../README.md).

## Totals

| Measured | Tests | Lines | Branches |
|---|---|---|---|
| 2026-12-08, before the audit follow-up | | 90.26% | 83.55% |
| 2026-12-08, first round of added tests | | 92.05% (15,872 of 17,243) | 85.81% (10,404 of 12,124) |
| 2026-12-09, second round | 1,651 (2 skipped) | 93.67% (16,176 of 17,269) | 87.92% (10,695 of 12,164) |
| 2026-12-09, third round | 1,677 (2 skipped) | 94.62% (16,340 of 17,269) | 89.03% (10,830 of 12,164) |
| 2026-12-09, fourth round | 1,708 (2 skipped) | 95.19% (16,439 of 17,269) | 89.37% (10,871 of 12,164) |
| 2026-12-09, fifth round (branches) | 1,752 (2 skipped) | 95.28% (16,455 of 17,271) | 90.27% (10,926 of 12,104) |

Covers the code in `src/Linkbase`, leaving out migrations and generated code (`coverage.runsettings`). It does not cover `wwwroot/js`. A line counts once it has run, whether or not a test checks what it did.

The fifth round went after branches. Seventeen places that parsed stored text into a JSON object, and five that read a CSV cell, now share one helper each, so the fallback branch they all repeated is written once and tested. Every test passed on the first run this time (the fourth round had 33 database timeouts while other test runs shared the machine).

## Why it is not 100%

The fifth round left about 816 lines unrun: roughly 278 in other logic, 214 in page markup and its handlers, 133 in error handling, 82 braces and blank lines, 79 entity properties that only Entity Framework reads, and 30 in page code-behind and startup. The sorting is by pattern, so treat it as approximate.

Most of this is only untested so far. An estimated 200 to 250 lines are awkward or pointless to reach: entity properties, design-time and production-only startup, live calls to the AI provider (tests never make them), guards against two things happening at once, and a throw that should never happen. About 98% is a realistic ceiling.

## By area

| Area | Lines | Branches | Unrun lines |
|---|---|---|---|
| Components | 88.6% | 85.6% | 64 |
| Core (top-level files) | 95.2% | 95.0% | 2 |
| Core/Api | 99.4% | 88.0% | 1 |
| Core/Ask | 95.0% | 92.3% | 14 |
| Core/Cleanup | 94.5% | 85.5% | 11 |
| Core/CsvImport | 94.5% | 91.8% | 51 |
| Core/Docs | 95.3% | 100.0% | 3 |
| Core/Explore | 95.8% | 91.5% | 75 |
| Core/Extraction | 96.1% | 91.2% | 25 |
| Core/Graph | 95.9% | 92.6% | 23 |
| Core/History | 96.6% | 87.6% | 18 |
| Core/Home | 97.2% | 100.0% | 2 |
| Core/Hooks | 96.9% | 89.4% | 5 |
| Core/Import | 85.0% | 69.6% | 12 |
| Core/Llm | 99.3% | 85.8% | 1 |
| Core/Models | 96.5% | 91.4% | 90 |
| Core/Paths | 93.4% | 91.9% | 8 |
| Core/Records | 96.2% | 90.6% | 69 |
| Core/Refresh | 95.0% | 90.2% | 60 |
| Core/Security | 96.0% | 87.8% | 58 |
| Core/Staging | 97.6% | 87.9% | 20 |
| Core/Time | 100.0% | 83.3% | 0 |
| Core/Timeline | 91.0% | 86.8% | 17 |
| Core/Upload | 99.2% | 94.8% | 3 |
| Core/Views | 93.9% | 89.1% | 7 |
| Core/Watching | 96.7% | 94.2% | 5 |
| Data | 83.7% | 96.9% | 87 |
| Domains | 100.0% | — | 0 |
| Domains/Climbing | 95.6% | 89.6% | 64 |
| Startup (root files) | 90.1% | 79.2% | 21 |

## Files with unrun lines

Of 239 files, 95 had every line run. The rest, most unrun lines first:

| File | Lines | Branches | Unrun lines |
|---|---|---|---|
| `Data/ModelEntities.cs` | 62.8% | — | 35 |
| `Data/HistoryEntities.cs` | 62.5% | — | 30 |
| `Components/Layout/MainLayout.razor` | 74.0% | 87.1% | 19 |
| `Core/Graph/GraphRepository.cs` | 95.2% | 88.5% | 16 |
| `Domains/Climbing/Import/GenericImportCommands.cs` | 65.2% | 46.2% | 16 |
| `Core/Models/NewModelPage.razor` | 88.9% | 86.5% | 15 |
| `Components/Pages/Home.razor` | 82.1% | 78.4% | 14 |
| `Program.cs` | 81.8% | 78.0% | 14 |
| `Core/Explore/ExplorePage.razor.cs` | 94.5% | 83.9% | 13 |
| `Core/History/HistoryRepository.cs` | 94.3% | 78.7% | 13 |
| `Core/Refresh/PropertyRefreshRunner.cs` | 95.2% | 86.3% | 13 |
| `Core/Security/LabelDialog.razor` | 84.5% | 69.8% | 13 |
| `Domains/Climbing/Features/Logbook/LogbookPage.razor` | 83.5% | 86.5% | 13 |
| `Core/CsvImport/CsvImportService.Staging.cs` | 95.8% | 93.9% | 12 |
| `Core/Extraction/ModelExtractionService.cs` | 93.9% | 90.0% | 12 |
| `Domains/Climbing/Features/Insights/InsightsPage.razor` | 86.7% | 100.0% | 12 |
| `Core/Cleanup/CleanupPage.razor` | 88.2% | 82.8% | 11 |
| `Core/CsvImport/CsvImportPanel.razor` | 85.7% | 95.1% | 11 |
| `Core/Explore/AskBox.razor` | 80.4% | 80.0% | 11 |
| `Core/Explore/TraceDialog.razor` | 95.4% | 95.3% | 11 |
| `Core/Records/FieldInputs.razor` | 73.8% | 78.3% | 11 |
| `Core/Staging/ImportStagingService.Commit.cs` | 95.3% | 88.8% | 11 |
| `Core/Timeline/TimelinePage.razor` | 82.0% | 87.5% | 11 |
| `Data/Entities.cs` | 77.6% | — | 11 |
| `Components/Layout/QuickFindDialog.razor` | 85.7% | 92.3% | 10 |
| `Components/Pages/DocPage.razor` | 0.0% | 0.0% | 10 |
| `Core/Refresh/RefreshRepository.cs` | 86.8% | 83.9% | 10 |
| `Core/Security/Oidc/OidcSignIn.cs` | 93.2% | 88.7% | 10 |
| `Core/CsvImport/CsvImportPanel.razor.cs` | 95.0% | 87.3% | 9 |
| `Core/Explore/PathDialog.razor` | 79.1% | 78.1% | 9 |
| `Core/Security/LabelRepository.cs` | 95.2% | 91.5% | 9 |
| `Domains/Climbing/Import/GenericAscentImportService.cs` | 96.1% | 90.6% | 9 |
| `Core/CsvImport/CsvImportService.Reading.cs` | 93.8% | 93.7% | 8 |
| `Core/Explore/ExplorePage.razor` | 92.6% | 94.2% | 8 |
| `Core/Extraction/PublicAddress.cs` | 72.4% | 87.5% | 8 |
| `Core/Import/RecentImports.razor` | 76.5% | 72.2% | 8 |
| `Core/Models/HierarchyDialog.razor` | 87.9% | 98.0% | 8 |
| `Core/Models/ModelFile.cs` | 96.9% | 97.0% | 8 |
| `Core/Models/ModelSetup.cs` | 87.1% | 80.0% | 8 |
| `Core/Records/RecordDialog.razor` | 90.2% | 90.9% | 8 |
| `Core/Records/RecordListPage.razor` | 96.0% | 89.0% | 8 |
| `Core/Records/RecordPage.razor` | 96.6% | 95.3% | 8 |
| `Core/Refresh/RefreshSlots.cs` | 80.5% | 70.0% | 8 |
| `Core/Staging/ImportStagingService.Undo.cs` | 96.7% | 85.5% | 8 |
| `Core/Ask/QuestionCompiler.cs` | 12.5% | — | 7 |
| `Core/Graph/GraphPattern.cs` | 96.8% | 95.8% | 7 |
| `Core/Models/ModelCreator.cs` | 90.3% | 75.0% | 7 |
| `Core/Models/RetypeFieldDialog.razor` | 83.3% | 52.6% | 7 |
| `Startup.cs` | 94.8% | 80.4% | 7 |
| `Components/Layout/DemoSignIn.cs` | 93.5% | 92.9% | 6 |
| `Core/Explore/ExplorePage.razor.Canvas.cs` | 95.4% | 79.0% | 6 |
| `Core/Paths/PathRepository.cs` | 89.3% | 91.2% | 6 |
| `Core/Records/RecordFilterBar.razor` | 81.2% | 79.3% | 6 |
| `Core/Refresh/Examples/VulnerabilityScannerSourceKind.cs` | 93.3% | 89.1% | 6 |
| `Core/Refresh/HttpJsonSourceKind.cs` | 96.3% | 87.9% | 6 |
| `Core/Refresh/ModelRefresh.cs` | 92.4% | 88.6% | 6 |
| `Core/Timeline/TimelineRepository.cs` | 95.3% | 86.2% | 6 |
| `Core/Views/SavedViewsDialog.razor` | 83.8% | 80.8% | 6 |
| `Data/DesignTimeDbContextFactory.cs` | 0.0% | 0.0% | 6 |
| `Core/CsvImport/CsvImportService.Values.cs` | 88.9% | 78.3% | 5 |
| `Core/CsvImport/CsvModelStarter.cs` | 95.6% | 92.9% | 5 |
| `Core/Explore/ExploreTable.razor` | 92.6% | 89.5% | 5 |
| `Core/Models/RenameFieldDialog.razor` | 80.8% | 75.0% | 5 |
| `Core/Models/RenameRelationshipDialog.razor` | 80.8% | 75.0% | 5 |
| `Core/Records/RecordMerger.cs` | 94.8% | 89.2% | 5 |
| `Core/Records/RecordRepository.Writes.cs` | 98.2% | 93.5% | 5 |
| `Core/Security/AccountInspector.cs` | 89.1% | 61.4% | 5 |
| `Core/Security/ModelSecurity.cs` | 96.8% | 97.1% | 5 |
| `Core/Ask/QuestionPrompts.cs` | 97.8% | 83.8% | 4 |
| `Core/Explore/PatternRankText.cs` | 90.2% | 76.9% | 4 |
| `Core/Import/ExtractionPanel.razor` | 89.5% | 72.2% | 4 |
| `Core/Models/ModelEditor.Fields.cs` | 98.9% | 88.2% | 4 |
| `Core/Models/ModelRelationshipDialog.razor` | 91.3% | 92.3% | 4 |
| `Core/Records/LinkValuesDialog.razor` | 86.2% | 87.5% | 4 |
| `Core/Refresh/RefreshPage.razor` | 92.2% | 84.6% | 4 |
| `Core/Security/DefaultLabels.cs` | 97.4% | 91.4% | 4 |
| `Domains/Climbing/ClimbingDomain.cs` | 93.1% | 94.4% | 4 |
| `Domains/Climbing/Data/LogbookRepository.cs` | 97.1% | 97.7% | 4 |
| `Components/Layout/PageHotkeys.razor` | 85.7% | 100.0% | 3 |
| `Core/Ask/LlmQuestionCompiler.cs` | 57.1% | — | 3 |
| `Core/Docs/DocsService.cs` | 95.3% | 100.0% | 3 |
| `Core/Explore/PatternSearchBar.razor` | 98.4% | 91.8% | 3 |
| `Core/History/ChangeRecorder.cs` | 97.9% | 96.8% | 3 |
| `Core/Models/ModelEditorModels.cs` | 87.0% | 27.3% | 3 |
| `Core/Models/ModelFieldDialog.razor` | 94.8% | 87.5% | 3 |
| `Core/Records/RecordHooks.cs` | 92.5% | 100.0% | 3 |
| `Core/Records/RecordReader.cs` | 98.6% | 83.9% | 3 |
| `Core/Refresh/PropertyRefreshService.cs` | 70.0% | — | 3 |
| `Core/Security/ViewerDirectory.cs` | 97.4% | 90.2% | 3 |
| `Core/Watching/WatchBadge.cs` | 72.7% | 75.0% | 3 |
| `Data/RefreshEntities.cs` | 76.9% | — | 3 |
| `Core/Explore/ExploreCards.razor` | 92.6% | 72.5% | 2 |
| `Core/Extraction/ExtractionPrompts.cs` | 98.6% | 92.6% | 2 |
| `Core/Extraction/ModelExtractionValidator.cs` | 97.4% | 88.3% | 2 |
| `Core/History/ChangeReverter.cs` | 98.6% | 89.0% | 2 |
| `Core/Home/HomeRepository.cs` | 97.2% | 100.0% | 2 |
| `Core/Hooks/ChangeDispatcher.cs` | 96.1% | 83.3% | 2 |
| `Core/Hooks/WatchChangeHook.cs` | 96.9% | 90.7% | 2 |
| `Core/Models/FieldValues.cs` | 85.7% | 93.3% | 2 |
| `Core/Models/HierarchyRules.cs` | 98.1% | 84.8% | 2 |
| `Core/Models/ModelCommands.cs` | 94.7% | 90.0% | 2 |
| `Core/Models/ModelEditor.Types.cs` | 98.9% | 96.4% | 2 |
| `Core/Models/ModelEditorPage.razor.cs` | 98.7% | 87.1% | 2 |
| `Core/Models/ModelLoader.cs` | 99.4% | 96.5% | 2 |
| `Core/Paths/TraceRepository.cs` | 97.0% | 92.9% | 2 |
| `Core/Records/ReasonInput.razor` | 75.0% | 66.7% | 2 |
| `Core/Records/RecordHistory.razor` | 97.7% | 88.6% | 2 |
| `Core/Refresh/RefreshSources.cs` | 98.7% | 97.3% | 2 |
| `Core/Security/FieldPolicy.cs` | 96.9% | 83.3% | 2 |
| `Core/Security/RowSecurity.cs` | 99.2% | 92.9% | 2 |
| `Core/Security/Viewer.cs` | 83.3% | 100.0% | 2 |
| `Core/Upload/RecordAttachments.razor` | 97.9% | 91.0% | 2 |
| `Core/Watching/WatchRepository.cs` | 97.6% | 75.0% | 2 |
| `Domains/Climbing/Data/ClimbingRecordHook.cs` | 97.7% | 95.6% | 2 |
| `Domains/Climbing/Data/InsightsRepository.cs` | 99.1% | — | 2 |
| `Components/Guide/GuidePage.razor` | 92.3% | 100.0% | 1 |
| `Components/Layout/HotkeysDialog.razor` | 98.6% | 100.0% | 1 |
| `Core/Api/ApiKeys.cs` | 97.8% | 92.9% | 1 |
| `Core/CsvImport/CsvImportService.cs` | 98.7% | 100.0% | 1 |
| `Core/Explore/ExplorePage.razor.Export.cs` | 90.9% | 100.0% | 1 |
| `Core/Explore/ExplorePage.razor.Views.cs` | 99.1% | 93.8% | 1 |
| `Core/Explore/NearbyChangesDialog.razor` | 95.2% | 75.0% | 1 |
| `Core/Extraction/LlmModelExtractor.cs` | 88.9% | 50.0% | 1 |
| `Core/Hooks/ChangeHookKinds.cs` | 95.7% | 90.0% | 1 |
| `Core/IDomainModule.cs` | 50.0% | — | 1 |
| `Core/Llm/Providers/AnthropicToolClient.cs` | 98.0% | 83.3% | 1 |
| `Core/Models/ModelTypeDialog.razor` | 97.1% | 92.9% | 1 |
| `Core/Records/ExternalRefRepository.cs` | 98.0% | 70.0% | 1 |
| `Core/Records/LinkDialog.razor` | 98.3% | 90.0% | 1 |
| `Core/Records/RecordHierarchy.cs` | 98.8% | 89.1% | 1 |
| `Core/Records/RecordModels.cs` | 98.2% | 100.0% | 1 |
| `Core/Refresh/JsonPath.cs` | 97.4% | 97.9% | 1 |
| `Core/Refresh/RefreshCommands.cs` | 97.7% | 90.6% | 1 |
| `Core/RepoPaths.cs` | 90.0% | 92.9% | 1 |
| `Core/Security/AccountPage.razor` | 95.5% | 65.8% | 1 |
| `Core/Security/LabelFields.razor` | 97.7% | 89.0% | 1 |
| `Core/Security/Oidc/ClaimPaths.cs` | 96.7% | 91.7% | 1 |
| `Core/Staging/ImportStagingService.Review.cs` | 99.2% | 84.0% | 1 |
| `Core/Upload/UploadService.cs` | 99.4% | 95.3% | 1 |
| `Core/Views/ViewState.cs` | 97.2% | 100.0% | 1 |
| `Data/DatabaseStatusService.cs` | 92.3% | — | 1 |
| `Data/LinkbaseDbContext.cs` | 99.6% | 98.9% | 1 |
| `Domains/Climbing/Data/TripBuilder.cs` | 99.0% | 94.6% | 1 |
| `Domains/Climbing/Import/MountainProjectParser.cs` | 98.8% | 89.2% | 1 |
