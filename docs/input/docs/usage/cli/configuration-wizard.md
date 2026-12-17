---
Order: 22
Title: Create and edit configuration
Description: Choose a workflow, preview an unsaved GitVersion v7 configuration and automate changes to YAML.
---

## Start with a workflow

Run `gitversion config init` in a terminal. Choose **Quick** for a workflow
with its defaults, **Guided** for seven common settings or **Advanced** for
all published calculation and output settings. Choose `GitFlow/v1`,
`GitHubFlow/v1` or `TrunkBased/preview1` (preview).

To change a file, run `gitversion config edit`. GitVersion checks the selected
directory and its Git worktree root, just as `config validate` does. Use
`--config` to resolve an ambiguous selection or open a custom file. Both
commands accept `--target-path`. Relative input and output paths use that
directory. A file can be edited outside Git, but branch discovery and version
calculation need a local repository.

```shell
gitversion config init
gitversion config edit --config candidate.yml
gitversion config edit --target-path ../linked-worktree
```

Editing requires a valid v7 file. Use `gitversion config migrate` for v6
files. Interactive menus need a terminal and are disabled in CI and when
any standard stream is redirected. For automation, see [Scripted changes][scripts].

## Find settings and change the workflow

In Guided or Advanced, select **Search** and type part of a setting path or
description. For example, search for `tag-prefix` and select
`calculation.tag-prefix`. Search ignores case. An empty query lists all
settings available in the mode, including fields for known named entries.
Use **Add entry** to create a name that does not appear yet.

Each field shows its inherited value and current override. **Use inherited
value** removes the explicit setting. **Set null** stores a null where the
setting allows it. An explicit default, an empty string and an empty list
are retained when other fields change.

Use **Switch workflow** to keep your explicit choices and load the new
defaults. For example, switch from GitFlow to GitHub Flow after setting a
tag prefix. Review branch rules that refer to branches from the old workflow.
GitVersion validates the whole candidate on **Continue**. Resolve incompatible
rules before saving. Changing a workflow does not migrate or delete custom rules.

When editing, Guided and Advanced share one draft. During initialization,
returning to the initial selection menus keeps separate drafts by mode and
starting workflow. **Back** revisits a menu. **Cancel** discards the session.
At text prompts use `:back` or `:cancel`.

## Edit lists and named entries

In Advanced, choose **calculation → ignore → paths → Edit list**. Select
**Add item** and enter `^docs/`. Select an item to edit, remove or move it.
**Clear** empties the list. **Apply** makes the list an explicit override.
**Back** discards unapplied list edits. You can also use **Enter value** and
supply a single-line YAML list such as `['^docs/', '^tests/']`.

Under **calculation → branches** or **calculation → merge-message-formats**:

- **Add entry** opens a new key. Set the required fields before continuing.
- **Rename entry** moves explicit settings to an unused name. For branches
  this includes both calculation and output fields. Check references such
  as `source-branches` separately.
- **Remove entry** removes the named overrides from both sections after
  confirmation. A built-in rule can still be inherited from the workflow.

Choose **calculation → branches → Discover local branches** to select a
branch in the current repository. Selecting an existing configuration name
opens its settings. A new name starts with an escaped, exact-match regular
expression and an empty `source-branches` list. For example, `team/v1.2`
starts with `^team/v1\.2$`. Adjust its source branches and check for overlap
with existing patterns before saving. Discovery does not fetch remote branches,
create branches or change the checkout.

## Review a candidate

Choose **Continue** and, when initializing, choose the output destination.
The preview shows the YAML that would be written. These actions return to
the review menu without changing the source file.

| Action | Result |
| --- | --- |
| **View changes** | Compare the candidate with the original file. Added lines start with `+`, removed lines with `-`. A new file starts from an empty document. |
| **View effective configuration** | Resolve the candidate with workflow defaults and inferred branch relationships. These expanded settings stay out of the saved overrides. |
| **Calculate version** | Calculate `FullSemVer` at the current local HEAD using the unsaved candidate. |

Calculation uses the local Git history, with fetching, normalization and
the disk cache disabled. It does not update build numbers, assemblies or
project files. Results can differ from a build with additional history,
tags or CI branch information. If calculation fails, you can still inspect
the YAML, revise it or cancel.

For example, open an existing file, change **Next version** to `2.0.0`,
choose **Continue**, then **View changes** and **Calculate version**.
Choose **Back** to revise it, **Print to stdout** to inspect the document,
**Save as** to create a separate file, or **Save** to replace the original.

## Save behavior

The editor keeps existing comments, key order, indentation, quote styles and
line endings around unchanged YAML. In-place editing also retains the input
encoding and byte-order mark. New entries use generated YAML. Replacing or
removing entries can change their local formatting or remove their comments.
The editor parses the result again and checks it against the intended settings.
If it cannot safely represent a change, it stops without writing.

Saving to the original file checks for concurrent content changes and stages
a complete replacement in the same directory. The editor must be able to
preserve ownership and permissions. A symlink continues to point to the edited
target. Other hard links retain the old file. A no-op edit leaves the original
bytes untouched.

**Save as** and scripted `edit --output` refuse to overwrite a file. If the
worktree root already has a configuration, use a custom filename such as
`candidate.yml` in subdirectories to avoid conflicts with automatic discovery.

## Scripted changes

Use `--workflow` with `init`. Use `--set`, `--unset` or `--workflow` with
`edit` to skip prompts. Scripted commands print YAML by default. Choose
`--output` to create a new file, or `edit --in-place` to replace the selected
input. These destinations are mutually exclusive. Avoid redirecting stdout
to the source file because the shell can truncate it before GitVersion runs.

The following examples use a POSIX shell in a directory where the two example
files do not exist. Start a candidate with two explicit settings.

```shell
gitversion config init --workflow GitFlow/v1 \
  --set calculation.tag-prefix=release- \
  --set output.update-build-number=false \
  --output candidate.yml
```

Preview a workflow change on stdout, then save an alternative and validate it.

```shell
gitversion config edit --config candidate.yml --workflow GitHubFlow/v1
gitversion config edit --config candidate.yml --workflow GitHubFlow/v1 \
  --set 'calculation.ignore.paths=[docs, tests]' --output alternate.yml
gitversion config validate --config alternate.yml
```

Remove the explicit tag prefix, change a branch rule and update the alternative
in place.

```shell
gitversion config edit --config alternate.yml \
  --unset calculation.tag-prefix \
  --set calculation.branches.main.increment=Patch --in-place
gitversion config validate --config alternate.yml
```

Repeat `--set path=value` for additional values. Use a public v7 leaf path
under `calculation` or `output`. Escape a dot within a branch or merge format
name with a backslash. Only the first equals sign separates the path and value.
An unquoted `null` sets an explicit null where supported. Pass `'"null"'` as
part of the argument to keep the literal string. Use `[]` for an empty list.

```shell
gitversion config edit --config candidate.yml \
  --set 'calculation.merge-message-formats.team\.merge=^Merge team=(?<BranchName>.+)$' \
  --set 'calculation.branches.feature.label="null"'
```

Removals run before assignments. An unknown path or a missing explicit override
for `--unset` fails without writing. Repeated assignments to a path use the
last value. A script that needs to change an existing file should use
`edit --in-place`. The separate `init --force --workflow ... --output ...`
command replaces the entire file with a new configuration.

[scripts]: #scripted-changes
