# Supabase

The database side of Verity.

| File | What it is |
|---|---|
| `migrations/` | Every table, rule, login and function, in the order they are applied. A file that has been applied is never edited |
| `config.jsonc` | Settings for the Supabase command line |
| `prod-ca-2021.crt` | Supabase's public certificate, so the API and workers can check that they reach the real server |

- [Database guide](../docs/learn/technical/database.md): the tables, how they relate and what each one is for
- [Setting up your own database](../docs/development.md#3-prepare-your-database)
- `scripts/test_db.sh` applies all migrations to a temporary database and runs the tests

Keep local state such as `.temp/` and any file with passwords out of Git.
