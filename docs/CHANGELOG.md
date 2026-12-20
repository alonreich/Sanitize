# Changelog

## Unreleased
### What's new for you
- The test window is much wider. Move it by the dotted grip in either top corner; resize it from any edge or corner (they light up under the mouse, and the bottom corners are marked). Each project remembers where, how big and on which screen you left its window, in a small file saved with the project in git, so a new PC or a lost folder keeps it.
- The test window has a mute button and a volume slider (50% at first) for the sound the tests make. Only their sound changes, not the rest of your PC, and each project remembers your choice.
- Pause and Stop now affect only the project whose window you pressed; other projects keep testing.
- The comment cleaner now also tidies spacing in the same step: extra empty lines, spaces at line ends and the last line break.
- New preview of the comment cleaner: a web page shows every line it would remove before anything changes (`preview`), and AI agents get the same list as text (`preview --ai`).
- New test overlay (`test-gate.exe`, `Run_Tests.cmd`): tests run in a small window on your second screen that never takes focus from a game. Pause freezes them, Play continues, Stop ends them and the AI agent works on without tests.
- Tests now run at low priority, so games keep the processor.
- Fixed: a test that hangs no longer leaves the overlay stuck forever. After 10 minutes without any output the tests stop and the overlay names the last test it saw.
- Releases now keep the newest 10 versions; older releases are deleted together with their tags.
- Every project on GitHub now gets the same two checks: the leak check looks at what each push adds, and the project's tests run.
- The leak check can now read the private values of your other apps (for example saved account names) from the private folder, without ever writing them anywhere.
- Fewer false alarms in bundled scripts and source maps (library code no longer looks like servers, customer IDs or
  name lists); they are offered for deletion instead of the vault. Saved logs in a `logs` folder and stale programs in
  `artifacts` / `publish` / `dist` / `out` folders can now be deleted with one fix. Installers you build (`.msi`) are
  unpacked and checked for your user name and build folders.
- Every commit and push in your projects now gets the quick leak check first. A leak stops it, with the reason on screen.
- New quick check before you commit: `ai-sanitize check` takes about a second and tells you only what your next push would
  newly make public, including the name and e-mail your next commit would carry.
- New small program `remove-comments.exe`: lists the comments in your code, asks once, and removes them. It knows every common
  programming language and never touches a file whose code would change.
- Scans start up to 30 seconds sooner on PCs where many values were already replaced.
- Fewer false alarms: decimal numbers are no longer phone numbers; icon drawings and times are no longer IP addresses.
- Finds fixed folder paths of this PC (like `C:\Work\...`, the folder that holds your project) and suggests a
  relative path (`..\`) instead. Shared files: Medium; old commits and never-committed local files: Low.
- Programs you build (e.g. `.\compiled\App.exe`, even git-ignored) are checked for the build folder hidden in their
  debug record, with the exact build setting that removes it.
- Old git data that only git's reflog still keeps (for example the history from before a clean-up) is now scanned.
  If it still holds your name, user name or e-mail you get one row; its fix makes git forget it for good (needs history consent).
- Logs and test reports (TRX, `.log`) that name your PC, user or folders are one row per project instead of three
  rows per file, and the fix deletes them (they are rebuilt next run) instead of moving them to the vault.
### Technical
- test-gate: Pause and Stop are per project (`paused` and `stopped.json` in that project's run folder; `allow` and `status` act on the current project).
- RepoBuild: test-gate exit 5 now says "PAUSED OR STILL RUNNING" (it said the user paused even when the tests were only slow, e.g. FVS takes about 8.5 minutes).
- test-gate: `OverlaySettings` (per project `developer_tools/test-window.json`, tracked in git; every clean-tree check excludes it and `Release.Undo` keeps it; the old shared `%LOCALAPPDATA%\TestGate\overlay.json` seeds a project's first run: place, size, volume, mute; default width 1035; `Layout` 2 drops a size saved by the 690 px window once); resize handles call `BeginResizeDrag`, width is capped to the screen; `TestAudio` sets volume and mute on the Windows audio sessions of the processes in the test job object (Core Audio through vtable calls, NativeAOT-safe), re-applied every second so new sounds follow.
- RepoBuild: release versions never clash: `CalVer.Next` gives the next free number for the date (calver YYYY.MM.DD.N, short YY.M.DDNN.0, day YY.M.D then YY.M.D.N); `patch` is gone. `devRun.run` starts a plain command (Python, Node, scripts) for `dev.cmd`; `--checks` uses a dev version (no network).
- Five more projects use the shared build buttons (AI-Agent-Prompt, both Chrome extensions, Old_Fortnite, Power_Plan); 12 projects have `docs/index.md` as the start page.
- `Sanitization.Comments`: `Cleaner` merges comment removal and tidy (`Tidy` Full/BlankOnly/None per language, `Language.Literals` protects multi-line strings, here-docs, YAML block scalars, markup text; literal and code equality verified; signed scripts and `xml:space="preserve"` untouched); `Edit` list feeds `PreviewPage` (HTML) and the `preview [--ai] [--all]` text listing.
- New `src/Sanitization.TestGate` (NativeAOT Avalonia): detached host per project runs `build/app.json` checks in a below-normal-priority kill-on-close job, NtSuspend/NtResume for Pause, `%LOCALAPPDATA%\TestGate` state files (`paused`, `stopped.json` 12 h); exit 4 = stopped, 5 = paused/still running. Tests: `TestGateTests`.
- Shared CI: `docs/ci/leak-check.yml` (`ai-sanitize check . --since <base>`, downloaded from the owner's public Sanitization release) and `docs/ci/ci.yml` (every `build/app.json` check whose `when` is absent, `always` or `ci`), synced to `.github/workflows` by `Sync-Projects.ps1`; actions pinned by SHA. New check scope `--since COMMIT` (`CheckScope.Since`).
- `VaultTerms`: `<vault>/private-terms.txt` and `<vault>/private-sources.txt` (`json <folder> <file> <fields>`, `folders <folder> <regex>`) add private terms to the scan.
- RepoBuild: `--checks` runs only the checks (CI); `when: "ci"` / `"local"` steps; `script` publishing also prunes to `keep`.
- test-gate: a check with no output for 10 minutes is stopped as HUNG (`TESTGATE_HANG_MINUTES`); MSBuild variables of the calling `dotnet` are not passed to checks (a project pinned to another SDK failed with MSB4216).
- RepoBuild: checks go through `test-gate` when installed (`TestGate.cs`, off with `TESTGATE=off` or in CI); retention keeps 10 releases and deletes older releases (`--cleanup-tag`) and older `v*` tags.
- `developer_tools/Run_Tests.cmd` added to the synced launchers; shared agent rules: preview before cleaning, tests only through `Run_Tests.cmd`, plain-language changelog lines.
- `Heuristics.IsGeneratedBundle` / `IsDeletableGenerated`, `Patterns.LogFolder` / `BuildOutputFolder` / `BundleFile`;
  `Scanner.GeneratedBundleCategory` fold; `ShippedPdbCategory` gets DeleteFiles in build output folders; new
  `MsiPackage` (msi.dll LibraryImport, `AllowUnsafeBlocks`) and `Scanner.ShippedInstallerCategory`; Fixer DeleteFiles guard
  widened to those paths. Tests: `GeneratedOutputTests`.
- `ai-sanitize check --staged` (index and commit identity) and `check --push <commits>` (commits no remote has), used by
  `developer_tools/git-hooks/{leak-check,pre-commit,pre-push}`; `pre-push` also runs `git lfs pre-push` where LFS is used.
- `developer_tools/Sync-Projects.ps1` (was `Sync-AgentRules.ps1`) also installs these hooks and copies `build/RepoBuild`, whose
  differing versions are merged here (release asset checks, `PublishScript`, `TechChangelogFormat`).
- Dependabot: monthly grouped updates for NuGet and GitHub Actions.
- `Scanner.Check.cs` (`Scanner.CheckAsync`, `CheckResult`, `AllowList`), CLI command `check`; `Scanner.CreateAsync`, `ScanCommitsAsync(unpushedOnly)`
  and `ScanObjectsAsync` split out of the full scan.
- `PlaceholderMap`: per-kind capacity and next-free index; repairing 7,000 stored duplicates took 27 s.
- `ValidateIp` drops octets with a leading zero and values inside SVG path data (`Patterns.SvgPathBefore`); `LocalPhone` ignores decimals.
- New `src/Sanitization.Comments` (`remove-comments.exe`, NativeAOT); the old `developer_tools/CommentRemover` is gone.
- New `AGENTS.md`, `docs/agents/AGENTS.shared.md` and `developer_tools/Sync-Projects.ps1`: one order of work for all repositories.
- `MachineIdentity.ProjectParent` / `ParentWorthReporting` + `RuleSet.LocalFolderCategory` rule (Binary, replacement `..`,
  demoted to Low when history-only or in ignored / untracked files; not used for bin / obj).
- `Scanner.Deep.cs`: `ScanShippedProgramsAsync` (PE RSDS `.pdb` path of untracked .exe / .dll outside bin / obj / dot folders;
  Medium when under the project or its parent, High with identity) and `ScanOldObjectsAsync` (`git fsck --unreachable --no-reflogs`
  blobs / commits / tags, values not already reported elsewhere).
- `Scanner.FoldGeneratedLogs`; new `FixActions.DeleteFiles` (`Finding.Files`) and `FixActions.PruneOldObjects`
  (`reflog expire --all` + `gc --prune=now`, needs `--history`, works with uncommitted changes); `FixPlanner.RewritesHistory`.

## v2026.12.03.0836 (2026-12-03)
### What's new for you
- Never says "clean" when GitHub has commits this PC never downloaded: it asks GitHub (read-only) and says
  "not checked — run git fetch, then scan again".
- Private files you really need now get **Move to vault**: they go to `..\Projects_Sensitive_Data\<project>\` next to
  the project (copied, checked, then removed; Undo brings them back) instead of having their real values replaced.
- Your `Projects_Sensitive_Data` folder, if it is inside the folder you scan, is shown once as "Private vault", not as problems.
- A git-ignored file with a long list of names (teams, people, customers) is flagged so you can move it to the vault.
### Technical
- `ProjectInfo.RemoteCheck` (none / ok / unseen / unreachable) from `git ls-remote --heads --tags origin` (20 s, no prompts);
  CLI `remote_check=` field, `NOT-CHECKED` and `VAULT` records, scan exit 1 when unseen; JSON `remoteCheck`,
  `remoteUnseenRefs`, `isVault`.
- `FixActions.MoveToVault`, `FixPlanner.CanMoveToVault`, `Fixer.MoveToVaultAsync`; new `NameList` detector.

## v2026.11.28.0106 (2026-11-28)
### What's new for you
- Knows who you are: your real name (from git and Windows), your GitHub user name (from GitHub's private noreply
  address and your repo links), your other e-mails (OneDrive accounts) and your employer (Windows / Office / OneDrive
  for Business). Finds them in files, history, commit authors, tags and build output.
- GitHub "noreply" commit e-mails are no longer trusted when they contain your user name; commit authors are
  rewritten to "Dev User <dev@example.com>".
- Reads text in screenshots and pictures (Windows' built-in OCR), also in old commits and Git LFS.
- Scans every saved git snapshot (stash, tool checkpoints), not just branches and tags, and can clean them.
- Finds logs and test results committed to git, build folders (bin / obj / TestResults) that hold your user path,
  git backup bundles, leftovers in .git (lost-found, stale worktree links, the repo's own name / e-mail settings),
  and files that look like a dump of company servers / internal IPs.
- Fewer false alarms: our own safe stand-ins (contoso.local, fabrikam-*, user2, dev@example.com, …) are never
  reported, code like `imported.local` is no longer a server name, and packed DLLs (.dll.gz) are unpacked and checked.
- Every different value always gets its own stand-in (old duplicate stand-ins are repaired); other people's user
  names become C:\Users\user2, user3, ….
- When a value is found once, every other copy of it in the project is listed too, including tests and docs, so one fix
  cleans all of them.
- Each different value gets its own safe stand-in (203.0.113.10, .11, …; user@, user2@example.com, …), and the same
  value always gets the same one, even in later scans, so tests and configs keep making sense.
- Finds your organisation's name, cloud tenant names (ServiceNow, Okta, SharePoint, …), tenant / customer IDs and
  record IDs in company URLs, and learns the organisation from the e-mail addresses it finds.
- Reads inside Word, Excel and PowerPoint files, including the hidden author / company fields.
- Flags a real full name used as the git commit author and can change it to "Dev User" in all commits.
- Fewer false alarms: digits inside IDs / hashes are no longer phone numbers, and package versions are no longer IPs.

### Technical
- `MachineIdentity`: FullNames / Handles / ExtraEmails / Organisations (git global + per-repo config, RegisteredOwner /
  RegisteredOrganization, Office UserInfo, OneDrive Accounts); `WithProject()` adds repo user.name/email + GitHub owner.
  New High rules: your name, name in author / company fields, name-based e-mail, GitHub user name, GitHub noreply
  e-mail; Medium: your organisation.
- History scan uses `--exclude=refs/remotes/* --all` (stash, notes, tool refs, tree refs); commit identities via
  `Scanner.AddIdentity` (noreply handles, known single-word names); annotated tag taggers + messages.
  `HistoryRewriter.RewriteTreeRefsAsync` rebuilds refs that point at trees in a private index.
- `TextCodec`: BOM-less UTF-16 LE (`Utf16LeNoBom`, byte-exact round trip).
- `ImageText`: Windows.Media.Ocr (TFM now net10.0-windows10.0.19041.0; NativeAOT OK) for working tree, history
  blobs and LFS objects -> WholeFile "Picture shows personal data".
- New findings: log / test result committed (drop from history), build output contains your PC info
  (`FixActions.DeleteFolders`), captured network / customer data, git backup bundle, recovered old files
  (.git/lost-found), git worktree link, repo git settings (`FindingKind.GitConfig`, `FixActions.SetGitConfig`, undoable).
- `Heuristics.IsSafeHost / IsSafeEmail / IsGenericUserName / InsideStringLiteral / IsCodeFile`; `.gz` programs unpacked.
- `PlaceholderMap.RepairDuplicates`; new `user` kind (user2, user3, …); own profile path -> `C:\Users\user`.
- Release privacy gate also checks name, git e-mail, GitHub user, registered owner / organisation, OneDrive e-mail /
  organisation (whole words, never printed).
- New `DeeperDetectionTests` (23 tests).
- New `ScanContext` (PlaceholderMap + OrgTerms) shared across projects in one scan; map stored in the encrypted
  settings as sha256(kind|value) -> placeholder (`AppSettings.Placeholders`, `AppSettings.OrgTerms`).
- `Scanner.PostPassAsync`: org learning from Medium e-mails, Low -> source severity promotion, and a working-tree
  sweep for every Medium+ value and learned org term (`Finding.Propagated`).
- New rules: Company cloud tenant, Cloud tenant / customer ID, Record ID in a company URL, learned organisation name.
- `OfficeText`: docx/xlsx/pptx text + docProps authors, working tree and history; findings are `InsideDocument` and
  not auto-fixable.
- Commit author full names -> `Real name as commit author`; `HistoryRewriter.Plan.NameMap` rewrites them.
- `RuleSet.ScanText` drops generic hits inside GUIDs / hex runs; `ValidateIp` drops IPs after a dotted package id;
  UK drama-range phones (+44 20 7946 0xxx) are dropped as placeholders.

## v2026.11.27.1135 (2026-11-27)
### What's new for you
- First version of Sanitization: point it at your projects folder and it lists every secret and piece of personal
  info in your files and in your git history, sorted by how serious it is, project by project.
- Fix one item, a selection, a whole project or everything at once. File fixes can be undone.
- Cleans git history too, and walks you through deleting and recreating a GitHub repo when that's the only way to
  remove old commits completely.
- Your private values are stored encrypted for your Windows account, never inside a project.
- Full report opens in your browser and is never saved to disk.
- Tighter, calmer layout: far less empty space, smaller buttons, one compact line per detail.
- New `ai-sanitize.exe`: the same scan and fixes from the command line, in a plain-text format AI agents can read.

### Technical
- C# 14 / .NET 10, Avalonia 12, NativeAOT. Native history rewrite via git fast-export / fast-import (no git-filter-repo).
- Headless CLI (src/Sanitization.Cli, Core/Cli.cs): text format v1 + JSON, stable 8-hex finding ids, exit codes.
- Low findings condensed per file/category (>= 15) to keep the list usable.
- Settings encrypted with DPAPI in %AppData%\Sanitization. One-shot loopback server for the report (Cache-Control: no-store).
