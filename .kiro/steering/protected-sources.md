---
inclusion: always
---
# Protected sources (read-only)

Keep the original keyboard.wtf checkout, its upgrade worktree and the original Luma pet
package read-only. Never build, format, restore packages or write generated files in those
locations. Any inspection must avoid Git index writes. Use the recorded import allowlist
and checksums in `docs/provenance/imported-files.json`. Keep delegated task workspaces,
including junctions and symlinks, outside the source trees.
