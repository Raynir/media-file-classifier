# Tag management (E07-S05)

The backend of the Tags page: an overview of a library's tags, renaming, merging and deleting a tag on every item, and rules that keep old names from coming back. The decisions are D1175 to D1182.

## What a page uses

All of these are MediatR requests in `UseCases/Tags`. Those that start an operation return a `TagOperationResult` with an outcome: `Queued`, `InvalidName`, `NothingToDo`, `ImportRunning` or `Unavailable`.

| Need | Request |
|---|---|
| All tags with counts by source | `GetTagOverviewQuery` |
| Items and saved searches a dialog names | `GetTagUsageQuery(tags)`; ask for the target alone to tell a rename from a merge |
| Rename or merge | `MergeTagsCommand(sources, target)`; the command decides which of the two it is |
| Delete, with or without a block | `DeleteTagsCommand(tags, block)` |
| Stop, Continue or Try again, Undo | `StopTagOperationCommand`, `ContinueTagOperationCommand`, `UndoTagOperationCommand` |
| The Changes tab | `GetTagOperationsQuery`, `PreviewTagUndoQuery`; `TagOperation.IsActive`, `CanContinue` and `CanUndo` say which buttons to show |
| The Rules tab and the hint in tag boxes | `GetTagRulesQuery`, `AddTagRuleCommand`, `RemoveTagRulesCommand`, `RevertTagRulesCommand` |
| Live progress | `TagOperationQueue.Progress` and `Changed`, raised on background threads |

The edit history lists tag operations too. Undo them there with `UndoTagOperationCommand`, not `UndoMetadataOperationCommand`: only the first one takes the rules back.

## Counts

`ITagRepository` counts items that are shown with the tag, once per source: excluded items, hidden halves of RAW and JPEG pairs, rejected tags and earlier analysis runs don't count. An operation reports the same number (`TotalItems`, `ChangedItems`), although it also changes the items that don't count. An undo reports every item it puts back, so its number can be higher.

## Operations

- **One at a time.** `TagOperationQueue` queues one job, and the next one when it ends. A package import and an operation never run together: a new operation is refused while an import runs or waits, and an import waits for a running operation.
- **Every layer.** `ItemMetadata.ReplaceTags` and `DeleteTags` change the user's, the AI's (also the previous run's) and the file's tags, and each keeps its source. An item that rejected the old tag is left as it is.
- **One history entry.** All batches, also those after Stop and Continue or a restart, are one operation in the edit history, so one undo takes it all back. It skips an item whose tag was changed since.
- **Resuming.** Nothing stores how far a job came: it asks for the items that still have the tag.
- **Rules follow the state.** They are added when an operation starts, and taken back when it's stopped, fails or is undone, in the same write as the state. A rule that was changed since stays. Continuing adds them again.
- **Cancelling the job** in the processing panel is the same as Stop.

## Rules

A rule renames a tag or blocks it (`tag_rule`, `TagRuleSet`). Chains are followed to their last name when the rules are stored. Rules apply to AI tags and file keywords only, never to what the user types and not to imported metadata packages.

They are applied twice for AI tags: by `TagNormalizer`, and again in the write that stores a run, so an analysis that began before a merge can't bring the old name back. `ItemMetadata.SetTechnicalTags` needs the rules as an argument, so a reader of file keywords can't forget them.
