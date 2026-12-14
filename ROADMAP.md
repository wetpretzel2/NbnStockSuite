

**Planning baseline:** 12 December 2026

Sections 1–4 describe the original planning snapshot. See Section 9 and [HANDOVER.md](HANDOVER.md) for current local verification.

## 1. Purpose and origin

NbnStockSuite exists to manage NBN Fixed Wireless field inventory and reduce manual administration for a technician working in regional Queensland. It must remain useful without internet connectivity. Its scope includes serialised equipment, bulk consumables, job-card processing, stock movements, e-waste and monthly reporting.

The Windows WPF application became the production V2 implementation. The move to CachyOS on the work laptop motivated a cross-platform Avalonia replacement rather than maintaining a Windows-only workflow. Shared Core logic is intended to preserve production behaviour across both front ends.

## 2. Architecture

|Project|Role|Status|
|---|---|---|
|NbnStock.Core|Shared business rules, SQLite, PDF and email processing|Existing; audit required|
|NbnStock.Windows|WPF production UI|Retain until replacement validated|
|NbnStock.Desktop|Avalonia cross-platform UI|Partial migration|

Repository: [https://github.com/wetpretzel2/NbnStockSuite.git](https://github.com/wetpretzel2/NbnStockSuite.git)

Known branches: `master`, `V2-debug-`, `feature/avalonia-port`. The exact local branch state and divergence must be verified in Rider. Technology: .NET 10, SQLite/raw SQL, PdfPig, MailKit, Avalonia Fluent theme and DataGrid. Windows includes MSAL and ProtectedData dependencies.

## 3. Historical milestones

The following commit summaries were observed in remote repository history. They describe recorded changes, not independently tested behaviour.

|Date (2026)|Commit|Recorded change|
|---|---|---|
|May 27|—|PDF content-order extraction, serial normalisation, same/next-line parsing|
|May 29|ef9e741|Strict inventory matching and Flexi Tin handling|
|May 29|618141c|Automatic ODU mounting bracket consumption; IDU serial handling change requiring verification|
|June 5|3c06cd0|No-op job-card handling|
|June 5|d73107e|EmailHookService and JobCardProcessor changes|
|June 5|4d5726b|SQLite job-card processor refactor|
|June 5|91060a6|Live on-hand serial counts in inventory/export|
|June 6|32bba1e|Prevent aggregate quantity updates for serialised bulk receive|
|June 13|ca2f4ad|Wall plate detection from technician comments|
|June 21|39e3632|Ground-mount TODO|
|June 21|30c3e3c|Serialised consumption quantity drift fix|

The production work established important distinctions between serialised equipment and quantity-based consumables. The Avalonia port must carry these fixes forward rather than reintroducing earlier stock-count errors.

## 4. Avalonia position at the planning baseline

|Workflow|Observed state|Remaining work|
|---|---|---|
|Application shell|Navigation and status binding present|Navigation lifecycle and error handling audit|
|Inventory|View and service-backed list present|Verify counts, sorting, refresh and exports|
|Receive|Staged batch UI and validation present|Transaction and regression testing|
|Consume|Navigation and view mapping present|Inspect implementation and verify parity|
|Bulk receive/consume|Buttons visible, unbound|Implement and test|
|User items|Button visible, unbound|Implement and test|
|Reports|Button visible, unbound|Implement monthly CSV and parity|
|E-waste|Production scope|Verify and port|
|Settings|Button visible, unbound|Implement configuration and provider settings|
|Email|Existing processing infrastructure|Gmail provider, retain Microsoft 365 IMAP OAuth; verify end-to-end|

Observed remote dependencies: Avalonia 12.1.0; MailKit 4.16.0; Microsoft.Data.Sqlite 10.0.4; PdfPig 0.1.14. Verify locally before updating anything.

## 5. Roadmap

### Phase 0 — Documentation and baseline

- [ ] Document current architecture, workflows, schema and development setup in Obsidian.
- [ ] Inspect local and remote branch divergence and uncommitted work.
- [x] Build Core and Desktop on CachyOS and establish the regression baseline.
- [x] Isolate regression cases in disposable SQLite databases.
- [ ] Verify PdfPig extraction with representative anonymised NBN job-card PDFs before deployment.

**Exit:** reproducible baseline and agreed migration checklist.

### Phase 1 — Production correctness

- [ ] Reconcile production fixes with the Avalonia branch.
- [ ] Verify serialised on-hand counts and nonserialised quantity updates.
- [ ] Test duplicate receive, missing serial consume, batch failure and repeat job processing.
- [ ] Verify wall plate, ODU bracket, IDU and Flexi Tin parsing rules.
- [ ] Implement ground-mount Flexi Tin exclusion after confirming exact business rule.

**Exit:** shared Core regression tests protect production behaviour.

#### Confirmed job-card replay rules

- Scott confirmed that one Work Order ID cannot have multiple separate stock-consuming appointments. Work Order ID is the sole job identity across mailbox providers, resends and renamed attachments.
- An initial Non-Standard Installation (NSI) assessment can close without allocating stock, and the completed installation can use the same Work Order ID. No-effect assessments follow the existing no-op error path and create no processed-job record, including on repeat delivery.
- Record the Work Order ID only within the successful transaction that applies stock effects. The completed NSI installation consumes stock once. A replay with identical stock effects succeeds without another stock write. A card with changed stock effects is held for manual reconciliation.
- Validate Work Order ID formatting and field boundaries against anonymised real NBN job-card PDFs before deployment. The parser preserves ID characters and uses structural checks for missing, malformed and ambiguous values. The synthetic fixtures do not establish an NBN identifier format.
- Existing inventory records cannot reliably backfill job identities. Agree on a historical mailbox cutover before enabling sync over older cards. Every client running email sync against the same database needs the replay guard.

### Phase 2 — Gmail/Google Workspace integration

Scott moved business email from Microsoft 365 to Google Workspace. Add Gmail support while retaining Microsoft 365 through MailKit IMAP with OAuth 2.0.

- [x] Audit existing email and job-card pipeline.
- [x] Define the shared mailbox interface and extract the MailKit adapter (Task 03, see HANDOVER.md).
- [x] Verify cancellation, failure diagnostics, session ownership and Task 02 fingerprint compatibility offline.
- [ ] Before production deployment, enforce and test per-attachment size, attachment count and total memory limits, including MIME retrieval and decoding (M3).
- [ ] Validate live Microsoft 365 OAuth and custom IMAP authentication, retrieval and read flags in controlled mailboxes.
- [ ] Next up is **Task 04 — Google Workspace authentication and retrieval design**. Confirm the retrieval method, OAuth flow, scopes and credential storage with Scott.
- [ ] Implement Gmail retrieval, attachment handling, retries and duplicate protection.
- [ ] Keep manual processing available offline and store credentials securely.

Cancellation before acknowledgement leaves the message unacknowledged. Provider cancellation propagates. A successful final acknowledgement may complete the sync even when cancellation races it. If the server outcome is uncertain, the Work Order ledger protects a subsequent replay.

**Exit:** both providers can feed the same verified processing pipeline without duplicate stock movements.

### Phase 3 — Avalonia core workflows

- [ ] Complete inventory presentation, refresh and accurate counts.
- [ ] Complete receive and consume workflows with validation and clear errors.
- [ ] Verify atomic batch writes and navigation state handling.
- [ ] Compare results against WPF using identical disposable data.

**Exit:** daily stock operations reach production parity.

### Phase 4 — Full workflow parity

- [ ] Bulk receive and consume.
- [ ] User-defined items.
- [ ] E-waste handling.
- [ ] Monthly reports and CSV exports.
- [ ] Settings and email configuration.
- [ ] End-to-end job-card processing and recovery.

**Exit:** all required WPF workflows are available in Avalonia.

### Phase 5 — Release and migration

- [ ] Validate database compatibility and migration procedures.
- [ ] Test backup, restore, interrupted writes and offline operation.
- [ ] Package Linux and Windows builds and test on target machines.
- [ ] Trial with copied production data, then controlled live usage.
- [ ] Maintain WPF rollback option until Avalonia proves reliable.
- [ ] Document installation, updates and troubleshooting.

**Exit:** Avalonia becomes the daily production application only after acceptance testing.

## 6. Acceptance criteria

- Offline manual stock operations work without authentication or network connectivity.
- Serialised counts match actual on-hand units; bulk quantities remain accurate.
- Repeated job cards do not cause duplicate consumption.
- Failed batches do not silently corrupt inventory.
- Reports and exports reconcile with inventory records.
- Gmail and Microsoft 365 IMAP OAuth integrations preserve the same business rules.
- Linux and Windows builds are reproducible; existing data can be backed up and restored.

## 7. Decisions and risks

- Preserve offline-first SQLite and shared Core architecture. Avoid unnecessary rewrites.
- Manual batch transaction boundaries still need inspection. Job-card stock effects and the ledger commit together per card.
- Navigation currently appears to recreate page view models; verify whether pending input can be lost.
- Confirm IDU handling and ground-mount rules against actual field requirements.
- Gmail authentication design, dependency injection changes, packaging format and any macOS support remain decisions for Scott, not committed requirements.
- No reliable release date can be set before the baseline audit.

## 8. Long-term destination

A dependable cross-platform stock management application running natively on the work laptop, with shared business logic, accurate inventory, automated job-card processing through supported email providers, reliable reporting and documented recovery procedures. Windows support remains useful, but the daily workflow should no longer depend on Windows.

## 9. Verification history

The 12 December planning baseline came from prior discussion and remote inspection. Local builds and database tests had yet to run then.

On 14 December 2026, Task 03 — Shared job-card mailbox abstraction and its review corrections were completed and approved on `feature/avalonia-port`, based on Task 02 commit `6815808`. Independent Debug builds produced zero errors, with 25 Core warnings, one Desktop warning and no RegressionTests warnings. The offline harness passed 34/34 cases in Debug and 34/34 in Release. `git diff --check` passed. A deliberate missing retrieval token failed the corrected regression in an isolated copy.

Production verification still requires attachment limits, anonymised real PDFs, Windows WPF compilation and runtime testing, live Microsoft 365 and custom IMAP checks, and an agreed historical mailbox cutover. See [HANDOVER.md](HANDOVER.md) for the latest checkpoint.
