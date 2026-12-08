# Database schema

The tables, views and indexes in every model's database, as left by the migrations in
`src/Linkbase/Data/Migrations` ([listed below](#migration-history)). Names are snake_case. Enums are stored as snake_case text. No foreign key cascades:
deleting something that is still referenced fails. All ids are `bigint` identity columns except `node.id`, which is text.

Extension: `pg_trgm` (for the trigram search indexes).

## Tables

### `app_user`
The one owner of the stored data. The migration inserts one row, `Me`, and `node`, `import_batch` and `justification`
point at it. It is not a list of people: someone signed in is known by a text id from their identity provider, which
`saved_view`, `watch`, `api_key`, `justification.actor` and `import_batch.created_by` hold.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `display_name` | text | |

### `node_type`
A kind of thing in the model (Crag, Route, Ascent...).

| Column | Type | Notes |
| --- | --- | --- |
| `name` | text | PK |
| `color` | text | nullable |
| `icon` | text | nullable |
| `sort_order` | integer | |
| `owner` | text | nullable; the domain module that owns it |
| `hierarchy_field` | text | nullable; set when the type's records form a tree: the choice field saying which level a record is on |
| `hierarchy_rel` | text | nullable; the relationship from a record to its parent |
| `name_template` | text | nullable; makes a record's name from its fields, such as `{name_first} {name_last}` |

### `hierarchy_level`
One level of a type's hierarchy, such as `region`. See [hierarchies](models.md#hierarchies).

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity; the order the model file gave |
| `node_type_name` | text | FK to `node_type.name` |
| `kind` | text | one of the options of the type's `hierarchy_field` |
| `is_root` | boolean | default false; records at this level have no parent |
| `under` | text[] | the kinds a record at this level may be in; empty for a root |

Unique: (`node_type_name`, `kind`).

### `field_definition`
A property a node type has. Values live in `node.props`.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `node_type_name` | text | FK to `node_type.name` |
| `key` | text | |
| `type` | text | field type, an enum |
| `options` | text[] | nullable; the allowed values for a choice field |
| `required` | boolean | default false |
| `owner` | text | nullable |
| `description` | text | nullable; shown to people beside the field |
| `group_name` | text | nullable; fields with the same group are shown together under it |
| `multiple` | boolean | default false; the field holds several values of its type, as a JSON array |
| `label_level` | smallint | default 0; the field's own label, which can only restrict |
| `label_any` | text[] | default `{*}` |
| `label_all` | text[] | default empty |
| `refresh` | jsonb | nullable; the field's refresh definition from the model file (INT-7), which makes it read-only and fetched from a source |

Unique: (`node_type_name`, `key`).

### `link_definition`
A relationship the model allows: source type, relationship, target type.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `source_type` | text | FK to `node_type.name` |
| `rel_type` | text | |
| `target_type` | text | FK to `node_type.name` |
| `required` | boolean | default false |
| `max_links` | integer | nullable; the most links of this kind one source record may have |
| `inverse` | text | nullable; the relationship's name read from the target end, such as `EMPLOYS`. Shared by every definition with the same `rel_type`; equal to `rel_type` means it reads alike both ways |
| `links` | bigint | default 0; count of `node_link` rows for this relationship, kept by the code that adds or removes links |

Unique: (`source_type`, `rel_type`, `target_type`).

### `link_attribute`
A value the links of one relationship carry. Values live in `node_link.props`.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `link_definition_id` | bigint | FK to `link_definition.id` |
| `key` | text | |
| `type` | text | field type, an enum |
| `options` | text[] | nullable; the allowed values for a choice |
| `required` | boolean | default false |
| `multiple` | boolean | default false |
| `description` | text | nullable |

Unique: (`link_definition_id`, `key`).

### `node`
Every record in the model.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | text | PK |
| `user_id` | bigint | FK to `app_user.id` |
| `type` | text | FK to `node_type.name` |
| `key` | text | natural key, unique within a type |
| `name` | text | |
| `props` | jsonb | the record's field values |
| `search_text` | text | generated, stored: `graph_search_text(name, props)` |
| `import_batch_id` | bigint | nullable; FK to `import_batch.id` |
| `created_at` | timestamptz | default `now()` |
| `updated_at` | timestamptz | default `now()`; equals `created_at` until edited |
| `label_level` | smallint | default 0; position in the model's level list, 0 lowest |
| `label_any` | text[] | default `{*}`; the any-of set, `*` meaning unrestricted |
| `label_all` | text[] | default empty; the all-of set |

### `node_link`
A directed relationship between two nodes.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `source_id` | text | FK to `node.id` |
| `rel_type` | text | |
| `target_id` | text | FK to `node.id` |
| `props` | jsonb | default `{}` |
| `import_batch_id` | bigint | nullable; FK to `import_batch.id` |
| `label_level` | smallint | default 0; position in the model's level list, 0 lowest |
| `label_any` | text[] | default `{*}`; the any-of set, `*` meaning unrestricted |
| `label_all` | text[] | default empty; the all-of set |

### `node_property_label`
A label on one record's one property, on top of the record's and the field's. A value shows only if all three pass.

| Column | Type | Notes |
| --- | --- | --- |
| `node_id` | text | PK with `key`. No foreign key, so code that deletes a node removes these too |
| `key` | text | the property |
| `label_level` | smallint | default 0 |
| `label_any` | text[] | default `{*}` |
| `label_all` | text[] | default empty |

### `external_ref`
Where a node came from in another system. It points at a node by `node_id` but has no foreign key, so code that
deletes a node must delete its refs in the same transaction.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `node_id` | text | default empty; no FK |
| `node_type` | text | default empty |
| `source` | text | where the id is from: `csv` or `ai`, or a domain's own, such as climbing's `ukc` and `mountain_project` |
| `external_id` | text | |
| `url` | text | nullable |
| `created_at` | timestamptz | default `now()` |
| `updated_at` | timestamptz | default `now()` |
| `import_batch_id` | bigint | nullable; FK to `import_batch.id` |

Unique: (`source`, `node_type`, `external_id`).

### `import_batch`
One import run. Undo removes the rows that carry its id.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `user_id` | bigint | FK to `app_user.id` |
| `source` | text | what it came from: `csv` or `ai`, or a domain's own, such as climbing's `ukc` and `mountain_project` |
| `source_url` | text | nullable |
| `status` | text | an enum |
| `raw_payload` | jsonb | nullable; never the page's own text. A staged import's is a summary marked `"staged": true`, which is how the Import page tells it from a load a domain committed itself |
| `created_by` | text | nullable; who ran the import, when someone was identified |
| `created_at` | timestamptz | default `now()` |
| `updated_at` | timestamptz | default `now()` |

### `staged_item`
A node or link proposed by an import, waiting for review.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `import_batch_id` | bigint | FK to `import_batch.id` |
| `kind` | text | node or link |
| `type` | text | |
| `key` | text | nullable |
| `name` | text | nullable |
| `props` | jsonb | nullable |
| `rel_type` | text | nullable; links only |
| `source_id` | text | nullable; links only |
| `target_id` | text | nullable; links only |
| `target_type` | text | nullable; links only |
| `included` | boolean | whether the reviewer kept it |

### `saved_view`
A named state of Explore or of one type's record list. `state` is the text the page's address carries in its `v` parameter. An
Explore view saved with its layout pinned has each node's canvas position in `state` too; reopening it places nodes back
exactly where they were instead of laying them out fresh.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `user_id` | text | whose view it is: the signed-in id, or `''` for the shared list when nobody signs in. No foreign key |
| `name` | text | |
| `kind` | text | `explore` or `list` |
| `scope` | text | nullable; the type a list view is of |
| `state` | text | URL-safe base64 of JSON; see `Core/Views/ViewState.cs` |
| `pinned` | boolean | shown on Home |
| `created_at` | timestamptz | |
| `updated_at` | timestamptz | |

Unique: (`user_id`, `name`).

### `data_protection_key`
ASP.NET Core data protection keys.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | integer | PK, identity |
| `friendly_name` | text | nullable |
| `xml` | text | nullable |

### `user_model`
A model made in the app with New model, rather than listed in configuration. The table is in every model's database, but
only the default model's is read.

| Column | Type | Notes |
| --- | --- | --- |
| `key` | text | PK |
| `name` | text | |
| `database` | text | the database the app created for it |
| `created_at` | timestamptz | |

### `model_setting`
The model's history and security settings, from its model file. At most one row (`id = 1`); none means history and reasons are on.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | integer | PK, always 1 |
| `record_history` | boolean | default `true`. Whether changes are logged |
| `require_reason` | boolean | default `true`. Whether a person has to give a reason |
| `source_kinds` | text[] | default empty. The kinds of source a change can name; empty means just `Internet` |
| `security` | jsonb | nullable. The model's `security` section, null when it uses none |

### `justification`
The why of a change set. `note` is a brief paraphrase, never text copied from a source.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `kind` | text | `manual`, `import`, `derived` or `correction` |
| `note` | text | nullable |
| `source_id` | text | nullable. What identifies the source: a web address, a ticket number, a document name |
| `source_kind` | text | nullable. One of the model's `source_kinds` |
| `source_comment` | text | nullable. A brief paraphrased remark about the source |
| `import_batch_id` | bigint | nullable, FK to `import_batch.id` |
| `user_id` | bigint | FK to `app_user.id` |
| `actor` | text | nullable. Who was signed in and made the change |
| `created_at` | timestamptz | default `now()` |

### `change_set`
One intent saved together: one edit, one import commit, one rebuild by a module.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `justification_id` | bigint | FK to `justification.id` |
| `cause_change_set_id` | bigint | nullable, FK to `change_set.id`. The change that made a module rebuild its records |
| `change_count` | int | how many `change` rows it has. With row security on a viewer can't read them all, so this tells code that part is hidden |
| `created_at` | timestamptz | default `now()` |

### `change`
One thing that changed. An update has a row for each field or link attribute that changed (`field_key`, with `old_value`
and `new_value` as text). A create or delete of a record has one row whose value is JSON (`{"name": ..., "values": {...}}`),
and a link's is its values as JSON. `entity_id` and `related_id` have no foreign keys: a model reload replaces the records,
and the history of what was there stays. With row security on, a viewer reads a row only if the record it is about, or the
link (and so both its ends), is visible to them now, or if it is about the model (`definition`) or an import
(`import_batch`); rows about something since deleted can't be read. A viewer can add rows but not change or remove them.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `change_set_id` | bigint | FK to `change_set.id` |
| `entity_kind` | text | `node`, `link`, `external_ref`, `definition`, `import_batch`, `label` or `property_label` |
| `entity_id` | text | the record's id; for a link its source; for an `import_batch` the batch id; for a `definition` such as `type:Supplier` |
| `op` | text | `create`, `update` or `delete` |
| `field_key` | text | nullable. `name` or a field's key; for an `external_ref` its source |
| `rel_type` | text | nullable. A link's relationship |
| `related_id` | text | nullable. A link's target |
| `old_value`, `new_value` | text | nullable |

Indexes: (`entity_kind`, `entity_id`, `id`), (`related_id`, `id`), `change_set_id`.

### `change_event`
The outbox of [change hooks](operations.md#change-hooks): one row per committed change, written in the change's own
transaction whether or not the model records history. It names what changed and never holds values.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity. Its order is commit order: the insert first takes a per-model advisory lock held until commit |
| `change_set_id` | bigint | nullable, FK to `change_set.id`. Null when the model doesn't record history |
| `kind` | text | the justification kind: `manual`, `import`, `derived` or `correction` |
| `import_batch_id` | bigint | nullable, FK to `import_batch.id`. For an import commit or undo |
| `cause_change_set_id` | bigint | nullable, FK to `change_set.id`. For derived work, the change set that caused it |
| `entities` | jsonb | up to 1,000 entries of `{kind, id, source?, rel?, target?, op, fields?}`, one per thing changed. A node's `id` carries its type key (`person:z1`); a link has `source`, `rel` and `target` in place of `id`; `fields` lists the keys of an update |
| `entity_count` | integer | how many things changed in all; more than `entities` holds means too many to list |
| `created_at` | timestamptz | default `now()` |

Each write also runs `pg_notify('linkbase_change_event', id)`, which Postgres delivers on commit.

### `hook_position`
How far each [change hook](operations.md#change-hooks) has got through `change_event`. A hook's row is made the first time it
runs, at the newest event, so a new hook doesn't replay the past.

| Column | Type | Notes |
| --- | --- | --- |
| `hook_key` | text | PK. The hook's name under `Hooks` in configuration |
| `last_event_id` | bigint | the id of the last event the hook took. It moves on only after the hook has handled the batch |
| `updated_at` | timestamptz | default `now()` |

### `watch`
A person's watch on a record ([watching](reference.md#10a-watching-records)). In each model's own database.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `user_id` | text | who watches: the same id an API key stores |
| `node_id` | text | the record watched. No foreign key, like `external_ref`, so a deleted record's watch stays (and is invisible) |
| `created_at` | timestamptz | default `now()` |

Unique on (`user_id`, `node_id`); index on `node_id`.

### `watch_notification`
What happened to something a person watches. Written by the built-in `watch` hook for every watcher; read on the person's own
connection, so a record they can't see drops out. It holds ids and field keys only, never values.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `user_id` | text | who is told |
| `node_id` | text | the record the notification is about (either end of a link gets its own) |
| `change_event_id` | bigint | the `change_event` it came from |
| `ordinal` | int | the entity's place in the event, with `node_id` and `user_id` it makes a repeated delivery add nothing |
| `kind` | text | `node` or `link` |
| `op` | text | `create`, `update` or `delete` |
| `fields` | text | the changed field keys, comma separated |
| `rel` | text | for a link, the relationship type |
| `other_id` | text | for a link, the record at the other end |
| `created_at` | timestamptz | default `now()` |
| `read_at` | timestamptz | null until the person marks it read |

Unique on (`user_id`, `node_id`, `change_event_id`, `ordinal`); index on (`user_id`, `read_at`).

### `upload_log`
Which file was attached to which record, by whom and where (INT-6), written when `Upload:KeepLog` is on, and always for a file kept in the database. It holds names and the label; the bytes of a database-kept file are in `upload_content`.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `file_name`, `size_bytes`, `content_type` | text, bigint, text | what was sent |
| `destination` | text | the `IFileDestination` id; null when the file was only kept in the database |
| `sent_by` | text | the sender, if known |
| `label_level`, `label_any_of`, `label_all_of` | text | the label chosen, if any |
| `succeeded`, `detail` | bool, text | the outcome |
| `node_id` | text | the record it was attached to. No foreign key |
| `stored_in_database` | bool | the bytes are in `upload_content` |
| `reference` | text | what the destination gave back to fetch the file with (an address or id). Opaque, never shown |
| `created_at` | timestamptz | default `now()`; index |

### `upload_content`
The bytes of a file kept in the database (`Upload:Store:Database`), served on download after the record and label are checked.

| Column | Type | Notes |
| --- | --- | --- |
| `upload_id` | bigint | PK, foreign key to `upload_log.id`, no cascade |
| `content` | bytea | the file |

### `refresh_state`
When a refreshed field of a record is next due, and how the last check went (INT-7). One row per record and field, made by the runner the first time it sees the record, not when the model loads. It has no foreign key to `node`, like `external_ref`; code that deletes records removes their rows in the same transaction.

| Column | Type | Notes |
| --- | --- | --- |
| `node_id` | text | PK with `field_key` |
| `field_key` | text | PK with `node_id` |
| `next_due_at` | timestamptz | the next slot; pushed out by a lease of two minutes or more while a check runs; index |
| `last_checked_at` | timestamptz | nullable |
| `last_changed_at` | timestamptz | nullable; when the value last differed |
| `status` | text | `pending`, `ok`, `skipped`, `failed` or `blocked` |
| `detail` | text | nullable; a sentence on why a check failed or was skipped, never a secret or a body |
| `failures` | integer | default 0; failures in a row, which set the back-off |
| `source_url` | text | nullable; the address the last answer came from, without the query string |

### `refresh_definition_state`
The definition a field's rows were slotted for, as a hash. When the model file changes it, the runner moves each row to its next slot under the new definition and starts blocked rows again.

| Column | Type | Notes |
| --- | --- | --- |
| `node_type_name` | text | PK with `field_key` |
| `field_key` | text | PK with `node_type_name` |
| `hash` | text | of the definition |
| `applied_at` | timestamptz | |

### `api_key`
Keys for the [read API](reference.md#16a-http-api), in the default model's database only. A key is shown once when made and only a
SHA-256 of its secret is kept.

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint | PK, identity |
| `key_id` | text | the public half of the key (`lbk_<key_id>_<secret>`). Unique |
| `secret_hash` | bytea | SHA-256 of the secret half |
| `user_id` | text | who the key reads as: the id the model's security grants look up |
| `name` | text | what the key is for |
| `created_at` | timestamptz | default `now()` |
| `expires_at`, `revoked_at` | timestamptz | nullable. Either one makes the key fail |
| `last_used_at` | timestamptz | nullable. Written at most every 5 minutes |

## Relationships

```
app_user ──< node, import_batch, justification
node_type ──< node, field_definition, hierarchy_level, link_definition (as source and as target)
link_definition ──< link_attribute
upload_log ──< upload_content
node ──< node_link (as source and as target)
import_batch ──< node, node_link, external_ref, staged_item, justification
justification ──< change_set ──< change
change_set ──< change_event (as the change and as the cause)
import_batch ──< change_event
```

## Indexes (besides primary keys)

The main tables' indexes. The history, hook, watch, upload and API key tables' are given with each table above, or are
plain indexes on their lookup columns; `LinkbaseDbContextModelSnapshot.cs` lists them all.

| Table | Index | Columns | Notes |
| --- | --- | --- | --- |
| `node` | `ix_node_type_key` | `type`, `key` | unique |
| `node` | `ix_node_type_name_key` | `type`, `name`, `key` | for name-ordered lists |
| `node` | `ix_node_name` | `name` | GIN, `gin_trgm_ops` |
| `node` | `ix_node_search_text` | `search_text` | GIN, `gin_trgm_ops` |
| `node` | `ix_node_user_id` | `user_id` | |
| `node` | `ix_node_import_batch_id` | `import_batch_id` | |
| `node_link` | `ix_node_link_source_id` | `source_id` | |
| `node_link` | `ix_node_link_target_id` | `target_id` | |
| `node_link` | `ix_node_link_import_batch_id` | `import_batch_id` | |
| `external_ref` | `ix_external_ref_source_node_type_external_id` | `source`, `node_type`, `external_id` | unique |
| `external_ref` | `ix_external_ref_node_id` | `node_id` | |
| `external_ref` | `ix_external_ref_import_batch_id` | `import_batch_id` | |
| `field_definition` | `ix_field_definition_node_type_name_key` | `node_type_name`, `key` | unique |
| `link_definition` | `ix_link_definition_source_type_rel_type_target_type` | `source_type`, `rel_type`, `target_type` | unique |
| `link_definition` | `ix_link_definition_target_type` | `target_type` | |
| `link_attribute` | `ix_link_attribute_link_definition_id_key` | `link_definition_id`, `key` | unique |
| `hierarchy_level` | `ix_hierarchy_level_node_type_name_kind` | `node_type_name`, `kind` | unique |
| `saved_view` | `ix_saved_view_user_id_name` | `user_id`, `name` | unique |
| `import_batch` | `ix_import_batch_user_id` | `user_id` | |
| `staged_item` | `ix_staged_item_import_batch_id_kind_id` | `import_batch_id`, `kind`, `id` | |
| `refresh_state` | `ix_refresh_state_next_due_at` | `next_due_at` | the runner's due query |

## Function

`graph_search_text(name text, props jsonb) returns text` is immutable. It joins the name and every top-level value in
`props` with spaces. It feeds the generated `node.search_text` column, so it is created before the `node` table.

## Views

Written as raw SQL in the migration, because the EF model can't describe them.

| View | What it gives |
| --- | --- |
| `graph_nodes` | `node_id`, `user_id`, `label` (the node type), `name`, `props`, `search_text`, from `node` |
| `graph_edges` | `source_id`, `target_id`, `rel_type`, `props`, from `node_link` |

Climbing's Insights shapes (`climbing_ascent_facts`, `climbing_trip` and the others) are not views. They are a `WITH` clause in
`ClimbingInsightsSql`, put in front of each Insights query, so no model's database carries climbing SQL and the queries read
`node` and `node_link` as the viewer, through their row policies.

## Migration history

One migration, `20261208000000_InitialCreate`, creates everything above. A database made before it has to be set up again
([operations](operations.md#migration-history)).
