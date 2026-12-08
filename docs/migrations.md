# Migrations

How to change the database schema when more than one person is doing it. Migrations are
[EF Core migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/) in
`src/Linkbase/Data/Migrations`; read that page first if they're new to you. [Schema](schema.md) says what is in the database.

## The idea in brief

- The entity classes and `LinkbaseDbContext` say what the schema should be.
- A migration is the C# that takes a database from the previous schema to the next, with `Up` and `Down`.
- `LinkbaseDbContextModelSnapshot.cs` records the schema after the newest migration. EF compares the model with it to work out
  the next one.
- Each database lists what it has had in its `__EFMigrationsHistory` table, by the migration's whole id (timestamp and name).
- Every model has a database of its own, and they all take the same migrations.

## Before you start

```powershell
dotnet tool restore
```

That installs the `dotnet ef` version the repository pins ([command reference](https://learn.microsoft.com/en-us/ef/core/cli/dotnet)).

**Know which database a command will touch.** `dotnet ef database update` without `--connection` uses
`ConnectionStrings:Linkbase` from your user secrets or environment, and `model migrate` migrates every configured model. Both
can reach a database with real data in it. Try a new migration on a throwaway database first.

## Making a change

1. Change the entities or the configuration in `LinkbaseDbContext`. The [schema conventions](schema.md) (snake_case names,
   enums as text, no cascading deletes) are applied there.
2. Add the migration, named for what it does:

   ```powershell
   dotnet ef migrations add AddRouteStars --project src/Linkbase --output-dir Data/Migrations
   ```

3. Read what it generated, including `Down`. EF can't tell a rename from a drop and an add, so check that nothing drops data
   you meant to keep. A new required column needs a default or a statement that fills the existing rows.
4. Add anything EF doesn't know about (next section).
5. Try it on a throwaway database, then run the tests:

   ```powershell
   dotnet ef database update --project src/Linkbase --connection "Host=127.0.0.1;Port=<port>;Database=<name>;Username=<user>"
   ```

6. Commit the migration, its `.Designer.cs` and the snapshot together with the code that needs them.
7. Update [schema](schema.md), and [requirements](requirements.md) if behaviour changed.

If it's wrong and **nobody else has it**, undo your database and remove it, then start again. `migrations remove` has no
`--connection`: it looks at the database in `ConnectionStrings:Linkbase`, so point that at the throwaway one first
(`$env:ConnectionStrings__Linkbase`).

```powershell
dotnet ef database update <PreviousMigration> --project src/Linkbase --connection "<throwaway database>"
```

```powershell
dotnet ef migrations remove --project src/Linkbase
```

Once a migration is on `main`, treat it as fixed. Databases that have it won't run it again, so an edit reaches only new
databases and the two drift apart. Put the correction in a new migration.

## What EF doesn't write for you

| Change | What to do |
| --- | --- |
| A new table | List it in `RowSecurity.Tables` with how viewers are kept out of what they can't see, and add it to the list in `ModelTests` |
| A new field value read by pages or the API | Read it through `FieldPolicy`, and add the read to `RestrictedViewerTests` |
| Something graph queries should see | Change the `graph_nodes` / `graph_edges` views with `migrationBuilder.Sql`, naming each column |
| Dropping or retyping a column a view reads | Drop the view first and create it again afterwards, or Postgres refuses |
| Changing `graph_search_text` | Rows already there keep the old `search_text` until something rewrites them |
| Data that has to move | Write the SQL in the migration, between the step that adds the new place and the step that removes the old |
| An index on a large table | Creating it blocks writes while it builds. Check it against the [large sample](performance.md) |

**End every hand-written statement with a semicolon.** `model migrate` sends each `migrationBuilder.Sql` by itself, so a
missing one goes unnoticed there, but a generated script runs the statement into the next one and fails.
`MigrationScriptTests` runs the script to catch it.

## Working alongside others

The snapshot is the part that conflicts. Two people can each add a migration against the same snapshot, and merging the files
by hand can leave a snapshot that matches neither. Microsoft's
[migrations in team environments](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/teams) explains why.

When someone else's migration reaches `main` before yours, replace yours instead of merging the snapshot:

1. Save any SQL you wrote by hand in your migration, because removing it deletes it.
2. On your branch, before merging, remove your migration (`database update` back first if your database has it), keeping your
   entity changes.
3. Merge or rebase on `main`.
4. Add your migration again, put the SQL back, and read the result.

Yours then comes after theirs, and the snapshot holds both. Keep one migration per change, and merge schema changes soon, so
fewer people meet this.

## What the tests check

| Test | Fails when |
| --- | --- |
| `ModelTests.Migrations_are_in_sync_with_the_model` | The model changed and no migration says so |
| `ModelTests.Tables_have_the_documented_names` | A table was added, removed or renamed |
| `RowSecurityTableTests` | A table isn't listed in `RowSecurity.Tables` |
| `MigrationScriptTests` | The generated script, plain or idempotent, doesn't run on an empty database |

The database tests need Docker. None of them checks that a migration keeps existing data, so do that by hand: migrate a
database filled by the previous version.

## Applying them

The app never migrates by itself when it starts serving.

| Where | What applies them |
| --- | --- |
| Your machine | `dotnet run --project src/Linkbase -- model migrate` |
| Kubernetes, OpenShift (Helm or Kustomize) | A `migrate` init container runs `model migrate` before the app starts |
| The demo (Compose, Azure, `openshift-demo`) | `model setup`, which also creates missing databases and loads example data |
| A model made in the app | Migrated when it is created, and by `model migrate` after that |
| By hand, for a database administrator | An [idempotent script](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying): `dotnet ef migrations script --idempotent --project src/Linkbase -o migrate.sql` |

`model migrate` also re-applies row security's grants and policies where it is on. `dotnet ef database update` and the script
don't, so run `model migrate` after either.

Until a database is migrated, `/health/ready` reports it and the Home page says how many migrations are pending.

## Before and after a release

- Back up first ([operations](operations.md#backing-up)). `backup-db.ps1` covers the default database only.
- Migrations are applied forwards. To go back, restore the backup and run the previous version. Don't count on `Down`
  keeping data.
- Where old and new versions run side by side during a rollout, add in one release and remove in a later one, so the old
  version still works against the new schema.

## Replacing the history

The migrations were last replaced by a single `InitialCreate` on 2026-12-08, with no way to upgrade a database made before
([operations](operations.md#migration-history)). That is only acceptable while no database that matters exists. Agree it
with everyone first, since every database has to be recreated. Carry the hand-written SQL into the new migration (the search
function, the views, the first `app_user` row and what `Down` drops) and compare the new schema with the old.
