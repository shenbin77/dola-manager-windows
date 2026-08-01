# DOLA Manager v2.3.11 Final Acceptance - 2026-07-18

## Release Artifact

- Release directory: `D:\璞嗗寘DOLA澶氬紑绠＄悊鍣╘release\DOLA_Manager_v2.3.11_final_20260716`
- Executable: `璞嗗寘澶氬紑绠＄悊鍣?exe`
- File size: `72566414` bytes
- SHA256: `5A14646884E5CDB55F4E0429BEF9D14239DDC9251A3DC3962B23673F17671873`
- Pointer file: `D:\璞嗗寘DOLA澶氬紑绠＄悊鍣╘release\current.json`

## Verification

- Command: `dotnet test tests\DaFangYue.Tests\DaFangYue.Tests.csproj -c Release`
- Result: `610 passed / 0 failed / 0 skipped`

## Fixed In This Acceptance Pass

- Fixed quota exhaustion detection so a positive balance message such as `浠婃棩鍓╀綑2涓棰戠敓鎴愰搴 is not treated as `quota_exhausted`.
- Added ledger handling for likely false-positive quota events so stale local zeroes can be cleared back to unknown/preflight instead of blocking the account pool.
- Added a retry path for DOLA video generation option setup when the duration or ratio controls are hidden until the video mode is reopened.
- Allowed page-level `video` / `source` `blob:` candidates to enter the blob download path while still rejecting non-video blob candidates.
- Restored `referenceImagePaths` from persisted outbox receipts after restart.
- Extended `/api/v1/tasks/list` with `referenceImagePaths`, `error`, `startedAt`, and `completedAt` so factory polling does not see contradictory task state.
- Hardened `/api/v1/tasks/submit` so success is returned only after the task is registered and its durable outbox receipt is committed.
- Recovered stale non-terminal receipts as visible `Failed` tasks instead of making accepted taskIds disappear from `/status`.

## Production Notes

- A DOLA account can show logged in but still need quota/login preflight. Factory should honor `canSchedule`, `quotaConfidence`, and terminal task `error`.
- `Failed` tasks must carry an error. `Pending`/`Retrying` tasks must not present stale `completedAt` as terminal completion.
- Watermark removal is wired into both direct MP4 and DOLA blob download paths, but final visual verification still requires a newly harvested MP4.

## Runtime Cleanup

- Archived 48 historical terminal outbox receipts to `%LOCALAPPDATA%\DaFangYue\tasks\archive\terminal-outbox-cleanup-20260718-180550`.
- Current outbox file count: `0`.
- Current `/api/v1/tasks/list` task count: `0`.
- Current `/api/v1/tasks/list?activeOnly=true&includeRecovery=false` task count: `0`.
- Current account audit: `70 total / 47 usable / 23 online_no_quota / 0 stale zero candidates`.

