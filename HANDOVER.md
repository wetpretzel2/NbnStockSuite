# NbnStockSuite development handover

## Checkpoint — 14 December 2026

- Branch `feature/avalonia-port` on the CachyOS desktop.
- Task 03 — Shared job-card mailbox abstraction is complete and approved, including review corrections. Its parent is Task 02 commit `6815808`.
- Read AGENTS.md and ROADMAP.md alongside this file. Check Git status before continuing. Leave the unrelated untracked `.idea/` and `skills/` directories alone.

## Completed development tasks

1. Task 01 established the baseline and audited the architecture.
2. Task 02 added durable Work Order ID replay protection and 12 regression cases.
3. Task 03 extracted shared mailbox coordination and added offline regression coverage. No package, database schema or WPF changes.

## Implementation status

WPF still supplies a fresh Microsoft token through EmailConfig and calls JobCardProcessor(EmailConfig).RunSyncAsync(). MailKitJobCardMailbox handles Microsoft 365 IMAP OAuth and custom IMAP passwords. It searches the inbox for unread messages whose subject contains "Completed Jobs". GoogleWorkspace was already an enum option. Google sign-in and token acquisition are still pending.

EmailHookService opens one IJobCardMailbox per sync and disposes it on exit. JobCardAttachment carries content and metadata. A .pdf extension qualifies regardless of case. An unnamed attachment qualifies when its MIME type is application/pdf. Sender filenames never determine a local path. Each PDF uses a fresh temporary directory removed in a finally block. The adapter buffers the PDFs for one message in memory.

A message is marked read only after every PDF succeeds. Missing PDFs and processing failures count as message errors and leave the message unread. Processed counts PDFs in acknowledged messages, including successful replays. Synchronous parsing and SQLite transactions finish once started.

### Task 03 review corrections

- Cancellation before acknowledgement skips it. Provider cancellation propagates. Successful final acknowledgement can complete the sync even if cancellation was requested concurrently. If the server outcome is uncertain, rely on Work Order replay protection on redelivery.
- Secondary cleanup and disposal failures are reported separately while preserving the primary exception, stack and cancellation. A standalone directory cleanup failure is a message error and prevents acknowledgement. Standalone mailbox disposal failure propagates.
- Processing diagnostics use the message ID and one-based PDF ordinal. If logging fails, trace and standard error receive both failures where available. A broken logger does not stop the next message.
- Reusing one processor and coordinator across syncs creates a fresh session each time. The fake rejects operations after disposal and counts disposal calls.

## Confirmed business rules

- Keep manual stock operations offline. SQLite is authoritative. Count on-hand serial records for serialised stock and StockItems.Quantity for nonserialised stock.
- Work Order ID alone identifies a job across providers, resends and renamed files. Message IDs are opaque mailbox references.
- Each card commits its ledger entry and stock effects in the same transaction. A later attachment failure does not undo an earlier card. Retry skips identical effects and holds changed effects for manual reconciliation.
- An NSI assessment with no stock effects takes the no-op error path without recording a job. The subsequent installation can consume stock once under that same ID.

## Desktop verification

.NET SDK 10.0.114, cached packages, temporary build directories and NuGet auditing disabled. Build warning counts below are for Debug.

| Check | Result |
|---|---|
| Core | 0 errors, 25 warnings |
| Desktop | 0 errors, 1 warning |
| RegressionTests | 0 errors, 0 warnings |
| Complete harness (Debug and Release) | 34/34 passed in Debug and 34/34 passed in Release |
| git diff --check | Passed |

All 23 pre-review cases remain. Eleven new cases cover the historical fingerprint, combined and standalone failures, attachment diagnostics, logging isolation, acknowledgement cancellation and repeated sync. The fixed fingerprint came from reading the persisted ledger for the first hardware case (`001-EX`, `S12345`) in a temporary archive of commit `6815808`. The committed Core code ran unchanged.

The retrieval test checks the captured token outside the coordinator. Substituting `CancellationToken.None` in an isolated copy failed case 22 with “Attachment retrieval received the wrong cancellation token.” The correct call was restored in that copy before final verification. The working tree always forwarded the supplied token.

Tests use disposable SQLite databases, fake mailboxes and synthetic text in place of PdfPig extraction. The isolated harness directory was empty after the runs. No live mailbox or production stock data was used.

## Outstanding production verification

- Resolve M3 before production deployment. Enforce and test individual attachment size, attachment count and total memory limits across message retrieval and decoding.
- Validate PdfPig extraction and Work Order ID boundaries against anonymised real NBN PDFs.
- Build and run WPF on Windows. Verify Microsoft 365 token refresh, custom IMAP and read flags with controlled test mailboxes.
- Agree on a historical cutover before syncing old mail. Existing stock cannot reliably backfill the ledger. All clients sharing a database must use the replay guard.
- Avalonia workflow parity and manual batch atomicity remain separate work. See ROADMAP.md.

## Next task

**Task 04 — Google Workspace authentication and retrieval design**

Agree with Scott on the Google Workspace retrieval method, OAuth flow, scopes and credential storage before implementing authentication. Preserve Microsoft 365 and offline manual operations.
