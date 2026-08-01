# Manager and Factory API Contract

This document is the manager-side contract for production submissions from the factory.

## Authentication

All non-health endpoints are local-only and require the manager API key:

- Header: `X-API-Key: <local api key>`
- Unauthenticated health checks are limited to `GET /api/v1/health` and `GET /api/v1/status`.
- Production clients should connect to `http://127.0.0.1:18763` unless the operator explicitly changes the local API port.

## Production Submit Payload

Factory production jobs must submit normalized manager fields:

- `prompt`: final prompt text for the DOLA generation request.
- `referenceImages`: ordered list of reference image file paths.
- `outputPath`: final `.mp4` path the manager should claim when the task completes.
- `duration`: requested duration, normally `10`.
- `ratio`: requested aspect ratio, normally `16:9`.
- Optional identity fields: `taskId`, `novelName`, `episode`, `shotId`, `timelineStartSec`, `timelineEndSec`, `attempt`, `attemptIdentity`, `promptDigest`, `accountId`, `model`.

The factory must not hand a raw internal `task.json` directly to the manager as the formal production contract. Raw factory manifests may remain an import compatibility path, but production ownership and reconciliation must be based on the normalized fields above.

### `POST /api/v1/tasks/submit`

Submit exactly one production task.

Required request fields:

```json
{
  "prompt": "final DOLA prompt",
  "referenceImages": ["D:\\factory\\assets\\character.png"],
  "outputPath": "D:\\factory\\clips\\The_Cursed_Brew_EP001_001.mp4",
  "duration": "10",
  "ratio": "16:9"
}
```

Success means the task is accepted and registered in the manager queue. The response includes:

- `success`: `true` only after the manager can reconcile the accepted task into its scheduler.
- `taskId`: stable task group id.
- `attempt`: attempt number.
- `attemptIdentity`: exact task attempt key. This is the primary id for retries, receipts, and final proof.
- `promptDigest`, `duration`, `ratio`, `status`.
- `duplicate` / `resumed` when the submit is a replay of an existing attempt.

If the manager cannot find the accepted task after submit, it must return:

```json
{
  "success": false,
  "error": "accepted_submit_unreconciled_task_missing"
}
```

The factory must treat that as not accepted and must not count it as produced.

## Status and State Machine

### `GET /api/v1/tasks/status?task_id=<taskId>`

Returns the latest attempt for the task group id. The response includes `attemptIdentity`, `status`, `progress`, `mediaUrl`, `downloadedPath`, `error`, timestamps, and `proof`.

Terminal states:

- `Completed`: valid only when `mediaUrl` and a local `downloadedPath`/`outputPath` exist and the MP4 passes validation.
- `Failed`: final failure for that attempt. `error` must explain the reason, for example `content_refused`, `ratio_control_not_found`, quota exhaustion, or download/validation failure.

Non-terminal states:

- `Pending`: accepted but not yet running. It must not carry `completedAt`.
- `Running`: browser-side generation in progress. It must not carry `completedAt`.
- `Retrying`: waiting for retry/account rotation. It must not carry `completedAt`.
- `AwaitingReconciliation`: DOLA generated something and the manager is trying to bind/download/validate it.
- `ReadOnlyRecoveryRequired`: manual or read-only recovery is required.

Invalid API combinations that clients should report as manager bugs:

- `Pending`/`Running`/`Retrying` with `completedAt`.
- `Completed` with empty `mediaUrl`, empty `downloadedPath`, or failed MP4 validation.
- `success=true` submit response where `/tasks/status` immediately returns `task not found`.

### `GET /api/v1/tasks/list`

Returns scheduler tasks with `id`, `attempt`, `attemptIdentity`, `status`, `mediaUrl`, `downloadedPath`, `error`, and timestamps.

Recommended query parameters:

- `activeOnly=true`: only active/non-terminal work.
- `includeRecovery=false`: hide recovery-required tasks when the factory only wants normal production state.

The factory should reconcile submit success by checking either `/tasks/status` or `/tasks/list` for the returned `attemptIdentity`.

## Media and Materials

### `GET /api/v1/media/list`

Returns media items captured by the manager. Production media must be task-scoped:

- `TaskId` / `taskId` must be non-empty for current production video.
- Historical/unscoped page media is not part of the current factory deliverable.
- DOLA `get_play_info` JSON endpoints are metadata, not downloadable MP4 evidence.

### `GET /api/v1/materials/list`

Returns the desktop material library view. This is operator-facing inventory, not the source of task truth. A successful MP4 material must not preserve stale failure state from an older receipt: if a valid MP4 exists and the item is successful, `status` must be `Completed` or `WatermarkRemoved`, and `lastError` must be empty.

### `GET /api/v1/tasks/{id}/video`

Streams the local MP4 for a completed task and supports HTTP `Range` requests. The manager should return video bytes only after the file exists locally and passes MP4 validation. The factory should prefer this endpoint when it needs a stable download stream instead of reading a `blob:` URL from the browser page.

## Validation Ownership

The manager keeps two validation levels:

- Loose validation: quick MP4/header checks used while downloading, previewing, or scanning existing media.
- Strict production validation: final production and reconciliation claim checks. It validates the MP4 container, ffprobe-readable video stream, duration, dimensions, aspect ratio, and SHA-bound file identity where applicable.

For a `duration` of `10`, strict validation allows about `+/-1` second. For a `ratio` of `16:9`, strict validation allows at most `5%` relative aspect-ratio error.

## Factory Root Discovery

The manager does not hardcode the factory root path. It resolves the factory root from:

- `AppSettings.FactoryRootDirectory`
- `DOLA_FACTORY_ROOT`
- automatic ancestor/sibling discovery for a directory named by the factory root convention

If no factory root is found, manager-only features continue to run; factory-material convenience scanning simply returns no factory-only assets.
