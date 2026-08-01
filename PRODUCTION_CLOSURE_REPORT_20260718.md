# DOLA Manager Production Closure Report - 2026-07-18

## Release

- Version: `2.3.11`
- Release exe: `D:\璞嗗寘DOLA澶氬紑绠＄悊鍣╘release\DOLA_Manager_v2.3.11_final_20260716\璞嗗寘澶氬紑绠＄悊鍣?exe`
- File size: `72,566,414` bytes
- SHA256: `5A14646884E5CDB55F4E0429BEF9D14239DDC9251A3DC3962B23673F17671873`
- Pointer: `D:\璞嗗寘DOLA澶氬紑绠＄悊鍣╘release\current.json`
- Pointer status: `current.json.sha256` matches the release exe.

## Tests

- Command: `dotnet test tests\DaFangYue.Tests\DaFangYue.Tests.csproj -c Release`
- Result: `610 passed / 0 failed / 0 skipped`
- TRX artifact: `D:\璞嗗寘DOLA澶氬紑绠＄悊鍣╘source\artifacts\test-results\v2.3.11-production-closure-20260718.trx`

## Runtime Evidence

- API status: `running`
- Accounts: `70 total`
- Fresh login: `37`
- Quota schedulable: `51`
- Quota blocked by ledger: `19`
- Tasks: `Pending=0 / Running=0 / AwaitingReconciliation=0 / Completed=8 / Failed=6`
- Media library: `8` items, `0` unscoped historical items, `8` marked `WatermarkRemoved`
- Visible preview cache: `0` files
- Historical media archive: `%LOCALAPPDATA%\DaFangYue\archive\media-ui-cleanup-20260718-1940`

## Factory Clip Evidence

Current landed EP001 clips:

- `001`, `002`, `003`, `004`, `006`, `007`, `009`, `011`
- All eight files are present under `D:\AI鐭墽鑷姩宸ュ巶\projects\The_Cursed_Brew\episodes\EP001\clips`
- `ffprobe` result for every landed clip: `1280x720`, duration about `10.10s`, ratio `1.7778`
- Media API and local media index mark all eight current clips as `WatermarkRemoved`

Missing or rejected shots:

- `005` and `008`: DOLA returned `content_refused`; these need prompt-side retry.
- `010` and `012`: previous ambiguous submissions were cancelled after no recoverable media evidence; they should be resubmitted as fresh attempts.

## Current Fixes In This Closure

- Rejected DOLA/Doubao `get_play_info` API endpoints as direct video candidates, preventing 404 downloads from being saved as `mediaUrl`.
- Added tests so `samantha/video/get_play_info` and `samantha/media/get_play_info` are not treated as downloadable videos.
- Added a guard so page history media without a current `attemptIdentity` is not persisted into the current media library.
- Added a DOM passive-capture guard so unscoped video candidates are skipped before they can enter the media index.
- Normalized successful material-library MP4 entries so stale `Failed` status or `lastError` cannot leak into successful current clips.
- Changed duplicate submit resume to retry by `attemptIdentity`, not only by task group id, preventing multi-attempt retry cross-talk.
- Documented the manager/factory API contract for auth, submit/status/list/media/materials/video, state transitions, proof fields, and error semantics.
- Archived historical preview cache and rebuilt the visible media index from current factory download receipts only.
- Preserved historical media in archive instead of irreversibly deleting evidence.

## Production Decision

Manager side is clear for continued factory testing and small-batch production. The remaining work is not a manager P0 blocker:

- Resubmit `005`, `008`, `010`, and `012` from the factory with fresh task attempts.
- Continue monitoring quota schedulable count because not all 70 accounts have confirmed available quota today.
- Keep using taskId/attemptIdentity based reconciliation; do not infer completion from shot number alone.

