# Watching records plan

> **Design record.** Written to decide how to build this, and not kept up to date. For how it works now, read [the reference](../reference.md#10a-watching-records) and
> [operations](../operations.md#change-hooks).

Status: built. Built on [change hooks](change-hooks-plan.md). A person can **watch** a record and is told, inside the app, when it or one of its
links changes. This is requirement INT-5 in [requirements](../requirements.md#311-integration-int).

## Decisions

- **In the app only.** Notifications are a page and an unread count in the rail. Mail, chat and the like are not built, but the
  way to add them is the point of the example hook below.
- **Per user, always.** A watch belongs to the person who made it, keyed by `CurrentUser.Id` (the same string an API key stores),
  so it works with every identity: `configured`, `principal` and `demo` (where `sam.partner`, `ava.lindqvist` and the rest each have
  their own list). `SavedViewRepository` is *not* the pattern: it uses one shared user. Nobody can read or change another's watches,
  because every repository method takes the user from `ICurrentUserAccessor` and nothing else.
- **Per model.** Each model's database holds its own `watch` and `watch_notification` tables. They arrive with the next migration
  (`model migrate`; ask before running it on the real model). The same user watching in two models has two lists.
- **Matching is a change hook.** A built-in hook kind, `watch`, rides the dispatcher from INT-2, so it gets what any hook gets: at
  least once, in commit order, never able to slow or undo a save. The app runs it without being configured (`Watch:Enabled`,
  default true, turns it off). It writes notifications; it sends nothing anywhere.
- **Thin notifications.** A notification holds the record's id, what happened (create, update or delete, a record or a link),
  the changed field keys and the other end of a link. No values, so a notification never copies a hidden field.
- **Security on read, not on write.** The dispatcher runs as the database owner, so the matcher can see records the watcher
  can't. It therefore writes a notification for every match, and the *reading* side filters. The notification list reads on the
  user's own connection, joined to the node table, so row-level security hides a notification for a record the viewer can't
  see. Field keys are not sensitive (the events already say so), and hidden fields' keys are dropped from what the page shows.
  A deleted record can't be checked (it's gone), so its notification shows only its id, to the person who could see it when
  they started watching; starting a watch reads the record on their connection, so you can't watch what you can't see.
- **A delete keeps the watch.** The delete paths don't know who watches, and there are many, so a deleted record's watches stay and
  the hook reports the deletion like any other change. (`external_ref` is cleaned in the delete's own transaction because
  nothing else would; here removing the watch early would also stop a second hook, such as `watch-console`, hearing of the
  delete.) A watch whose record is gone is invisible, because lists join to the record, and costs a row. If the same id comes back
  the person is watching it again.
- **No self-alerts: not attempted.** Events carry no actor, so the person who made a change is told too. Adding the actor to the
  event is a separate change.

## Tables

| Table | Columns |
| --- | --- |
| `watch` | `id`, `user_id`, `node_id` (no foreign key, like `external_ref`), `created_at`. Unique on (`user_id`, `node_id`). |
| `watch_notification` | `id`, `user_id`, `node_id`, `change_event_id`, `ordinal` (the entity's place in the event), `kind` (`node` or `link`), `op`, `fields`, `rel`, `other_id`, `created_at`, `read_at`. Unique on (`user_id`, `node_id`, `change_event_id`, `ordinal`), so a repeated delivery adds nothing. Index on (`user_id`, `read_at`). |

## Matching

For each event the hook lists the entities of kind `node` (the id) and `link` (the source and the target). It finds the watches on
those ids and inserts one notification per watcher and entity, `ON CONFLICT DO NOTHING`. An event with more entities than it
lists (`entity_count` over the cap) can only be matched on the entities it does list; imports list updates and deletes, not
creates, so watching a record covers its edits, its links and its removal, which is what a watcher wants.

## The example for other channels

`watch-console` is a second built-in kind that does only the *delivery* half: for each match it writes one line, `notify <user> about <record>`,
to standard output. It is the skeleton for mail, chat or a webhook: copy the class, replace the line with a send, and add one line
to `ChangeHookKinds.All`. Configure it like any hook:

```json
"Hooks": { "tell-people": { "Kind": "watch-console", "Models": ["consultancy"] } }
```

## Pages

- **Watch / Unwatch** on a record's page (key `w`).
- **`/notifications`**: the signed-in user's notifications, newest first, with unread marked, mark read, mark all read, and the
  list of what they watch with an Unwatch button. Key `g n`; the rail link shows the unread count.
- The unread count is computed on the user's connection, so it never counts a record they can't see.

## Tests

- Matcher (database): a watcher gets a notification for an edit, a link at either end, and a delete; another user gets none;
  repeated delivery adds nothing.
- Security (database, consultancy model with row security on): `sam.partner` and `guest` both watch a record only `sam.partner` can
  see — `guest` can't start the watch, and a notification written for them anyway is not listed or counted.
- Per user in demo identity: two demo users' lists are separate.
- Pages (bUnit): toggle on a record, the notifications page, mark read.
- The `watch-console` hook writes a line per match.

## Steps

1. This note.
2. Tables, migration and `WatchRepository`.
3. The `watch` and `watch-console` hook kinds.
4. The record toggle, the page, the rail badge, hotkeys.
5. Tests, requirements (INT-5, §5.1, Appendix B), schema, hooks docs and the in-app guide.

## Open questions

- Watching a type or a saved search, not just a record. Not planned.
- Digest or quiet hours. Not planned: a channel hook can do it.
