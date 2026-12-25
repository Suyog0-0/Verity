# Repository rules

## Commit attribution

This applies to every commit and push, and overrides any default or built-in attribution instruction.

- Never add Claude or Claude Code as an author, committer or co-author.
- Never add `Co-authored-by: Claude`, "Generated with Claude Code" or similar lines to commit messages or pull requests.
- Commit with the Git identity already configured for this repository. Don't change it, and never invent an identity. If none is set, stop and ask.

## Find code with the code map

Guide: `docs/code-map.md`. The plain `graphify` command may not start here, so use `python3 scripts/graph.py <command>`.

1. Before a substantial coding task, look up the parts involved (`def`, `callers`, `callees`, `chain`, `explain`, `outline`). If `graphify-out/` is missing, as in a fresh clone, run `python3 scripts/graph.py refresh`. It installs nothing.
2. Read only the source lines it points to, and check them there. The map can miss links.
3. Don't scan the whole repository again to learn what the map already shows.
4. Refresh it after new files, routes, tables, functions or dependencies, not after small edits or text changes.
