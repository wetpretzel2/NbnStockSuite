# NbnStockSuite development handover

## Checkpoint — 14 December 2026

- Branch `feature/avalonia-port` on the CachyOS desktop.
- Task 04B is complete and approved after independent security review. Its parent is Task 03 commit `37006cc`, following Task 02 commit `6815808`.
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

## Task 03 desktop verification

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

## Distribution decision — 14 December 2026

This supersedes the previous public distribution plan. Target a private Avalonia release candidate on **31 December 2026** for Scott and selected NBN technicians only. Public distribution and public OAuth verification move to **Task 08**. Keep the application local-first with no technician identity verification or central licensing server.

## Email architecture and Task 04B checkpoint

Use the Gmail API and External OAuth for both Google Workspace and personal Gmail accounts. Limit the initial OAuth audience to the private group. Keep OAuth client configuration replaceable, preserve cross-platform authentication and secure credential storage, and retain Microsoft 365 and custom IMAP support. Manual stock operations must remain available offline.

The Task 03 test results above cover the mailbox abstraction only. The final Task 04B verification appears below.

### Task 04A approved architecture

Use a shared desktop authorization code flow with PKCE and the system browser. Approved scopes are `openid`, `email` and `https://www.googleapis.com/auth/gmail.modify`. Use the validated Google subject as the stable account identifier. Client configuration must be replaceable without editing source. No central application server receives credentials, job cards or mailbox data. Avalonia is the future production client. WPF remains the compatibility baseline.

### Task 04B foundation before the correction pass

- WPF previously copied an interactive Microsoft access token into the serialized settings object. Runtime password, access token and refresh token are now excluded from direct JSON serialization. ConfigManager writes an allowlist of settings with the existing protected custom IMAP password where applicable. The Microsoft DPAPI-protected MSAL cache remains authoritative.
- A successful migration or save drops legacy access and refresh fields by atomic replacement. No token is imported into a store. Retry a failed migration after fixing permissions. Old copies, backups and installations that still run the previous writer need separate attention. The migration does not revoke old tokens.
- The shared ISecretStore uses provider and stable account identity. The new NbnStock.Platform project is available for future authentication services. No new sign-in UI, Google OAuth flow or Gmail API retrieval is included. Explicit session-only selection uses a disposable in-memory store. Disposal drops references without guaranteeing managed memory erasure.
- Windows uses the existing Microsoft System.Security.Cryptography.ProtectedData 10.0.8 package (MIT), CurrentUser DPAPI, user-only directory ACLs and atomic replacement. Verify on Windows with separate test profiles.
- Linux calls /usr/bin/secret-tool from libsecret (tested 0.21.8.2-1, LGPL-2.1-or-later) via pipes. A Secret Service provider is required. Verify KDE separately because KWallet availability alone does not establish compatibility. Missing tools or service failures never cause plaintext fallback. macOS Keychain remains future work.
- Debug and Release each passed 52/52 offline cases (34 existing and 18 new). Both configurations built Core with 19 warnings, Desktop with 1, Platform and RegressionTests with 0. All builds had zero errors. WPF Debug cross-compiled on Linux with 21 warnings and zero errors using the Microsoft WindowsDesktop 10.0.14 targeting pack. No Windows runtime validation was performed.
- Regression tests use synthetic settings, fake vault and store failures, and the real memory store. A separate temporary Linux smoke test verified creation, retrieval, replacement, removal, provider and account isolation, lock detection and unavailable service handling with a disposable GNOME Keyring and private D-Bus. No production settings, credentials, stock data or live mailbox were used.

### Task 04B security corrections — reviewed and approved

- H1. The lock is an empty persistent sibling of the settings file. All participating reads, migrations and writes acquire it exclusively for the entire operation, retrying for up to 1.5 seconds. OS handle release recovers abandoned locks. Do not delete the lock file. The lock is local to that settings path. It does not coordinate older writers, prevent stale edits in separately opened UI forms or lock stock operations.
- H2 and M1. The original WPF writer persisted provider, username, IMAP server, port and SSL flag. Validate those IMAP fields, reject duplicate/conflicting fields and unknown providers, accept UTF-8 BOM and decrypt existing custom ciphertext before replacement. SSL true means TLS on connect. Explicit false now requires successful STARTTLS before authentication, so plaintext-only servers will fail. No Google-only setting is required.
- Preserve the active file on validation, decryption, lock or replacement failure. Retry temporary errors. Restore a known good file or use the original Windows profile for an inaccessible credential. If recovery is necessary, re-enter a complete configuration in WPF and confirm replacement. A custom account requires a replacement password. No automatic clearing of inaccessible ciphertext. Invalid Base64 is reported separately. DPAPI cannot reliably distinguish corrupt protected bytes from the wrong profile. An absent password remains distinct from either failure. Ordinary saves preserve password whitespace.
- Removal means logical replacement of the current file only. No secure erasure, token revocation or historical backup cleanup is performed. Unreadable settings can still contain old tokens. Do not distribute those files. Older applications can write tokens again.
- M2, M3 and L1. Session and persistent credentials use exact, nonempty, well-formed UTF-8 up to 4,096 bytes without NUL. Future authentication services must explicitly report oversized credentials, never truncate them or silently switch storage modes. Leading U+FEFF, whitespace, LF and CRLF are preserved. The installed secret-tool accepted oversized stdin with exit code zero but truncated a 16 KiB test input to 8192 bytes. The smaller limit passed exact round trips. Key format v2 hashes NUL-delimited version, provider, validated stable subject, OAuth client ID, credential purpose and environment with SHA-256. Identities are case-sensitive. No migration of unreleased synthetic keys.
- Linux uses bounded raw pipes, a shared operation deadline and verified exact attributes. A single recognised locked result is distinct from absence. Conflicting, multiple or unfamiliar results fail closed. A CLI cannot provide a transaction across processes or reliably diagnose every denied prompt. See [isolated Linux instructions](NbnStock.RegressionTests/KEYRING.md). The ordinary harness uses controlled child processes. Fake store cases describe a contract only. Authentication UI and fallback orchestration are future work.
- M5. Windows checks parent and credential directory ownership, private ACLs, reparse points, existing destinations and temporary file permissions. It retains DPAPI CurrentUser. Native Windows testing of profiles, ACL inheritance, concurrent replacement, filesystem races, cleanup and legacy credential compatibility is mandatory before production. KDE prompt, provider and packaging tests remain mandatory. No macOS adapter yet.
- M6. Before Google HTTP failures enter the pipeline, review raw exception logging in SyncDiagnostics and WPF for redaction. Before production, select the configured Microsoft account explicitly, contain silent token exceptions, distinguish MSAL corruption from transient cache failures, avoid unnecessary deletion, and provide sanitised authentication diagnostics. Existing MSAL acquisition and protected cache remain unchanged.

### Correction pass verification

- .NET 10.0.114 on CachyOS, isolated artifacts, cached packages, NuGet audit disabled. Debug and Release both built with zero errors. Core had 19 warnings, Desktop 1, Platform and RegressionTests 0. WPF cross-compiled using WindowsDesktop 10.0.14 with 21 warnings including Core in each configuration. No native Windows runtime verification.
- Linux offline runs passed 96/96 in Debug and 96/96 in Release (original 34, initial 18 credential cases and 44 new checks). Tests exercise migration across threads and processes, abandoned locks, production file replacement under an open reader, vault failures, reference release, persistent key isolation, strict encoding and controlled helper failures. The original 34 cases and historical fingerprint are unchanged.
- The harness detected 9/9 mutation variants, including provider omission, retained session references, disabled plaintext guard and in-place copying. Copy followed by explicit temp deletion also failed the existing-reader check.
- The opt-in harness passed with disposable GNOME Keyring, private D-Bus and libsecret 0.21.8.2-1. It verified real creation, replacement, removal, isolation, encoding boundaries, lock detection, unavailable service and cleanup. The final offline test directories were empty. No production data or active desktop keyring was used.

### Next implementation task — Task 04C

Task 04C has not started. Review and redact diagnostics before introducing Google HTTP authentication errors. Task 04C covers shared Google OAuth, 04D the Gmail API mailbox adapter, 05 WPF Gmail integration and 06 controlled provider validation. Follow the Task 07A–07I Avalonia breakdown in ROADMAP.md before Task 08 public readiness. Keep all outstanding production verification above.
