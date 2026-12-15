## Session handover

Read HANDOVER.md and ROADMAP.md at the start of every session. Verify the branch, HEAD and working tree before relying on the recorded checkpoint. Update HANDOVER.md at each completed development checkpoint with changes, decisions, verification results, remaining risks and the next task. Distinguish uncommitted work from committed checkpoints.

## Mission

Continue the Avalonia migration of NbnStockSuite without compromising the existing Windows production application or offline-first field workflows. Work incrementally, verify existing behaviour before changing it, and document decisions.

Repository: [https://github.com/wetpretzel2/NbnStockSuite.git](https://github.com/wetpretzel2/NbnStockSuite.git)

## Environment and architecture

- Development machine: CachyOS Linux desktop, JetBrains Rider, .NET 10.
- `NbnStock.Core`: shared business logic, SQLite repositories, PDF parsing and email processing.
- `NbnStock.Windows`: existing WPF production application; preserve compatibility.
- `NbnStock.Desktop`: Avalonia cross-platform replacement, currently on `feature/avalonia-port`.
- Other known branches: `master` (default), `V2-debug-`.
- Offline operation is mandatory. SQLite is the local source of truth; internet access must not be required for manual stock operations.
- Retain raw SQL and existing repository conventions unless a justified change is approved.

## First session: establish the baseline

1. Inspect the working tree, current branch, local changes and remote branch history. Do not reset, overwrite or discard user changes.
2. Locate the solution and project files; inspect project references and dependencies.
3. Compare the Avalonia branch against the production branches, identifying missing fixes rather than blindly merging.
4. Restore and build Core and Desktop independently on Linux. Record actual errors and warnings. Do not treat WPF platform build failures on Linux as Avalonia defects.
5. Inspect the database schema, migrations, repository transaction boundaries and existing tests. Use a disposable database for tests, never production stock data.
6. Report findings and propose the smallest next implementation step before substantial changes.

## Known implementation snapshot

Remote inspection identified .NET 10, Avalonia 12.1.0, Fluent theme, DataGrid and compiled bindings. The original Core snapshot used MailKit 4.16.0, Microsoft.Data.Sqlite 10.0.4 and PdfPig 0.1.14. See the dependency checkpoint below for the approved security update.

MainWindow currently has Inventory, Receive, Consume and Refresh commands. Bulk Receive, Bulk Consume, User Items, Reports and Settings were visible but unbound. App.axaml maps Inventory, Receive and Consume view models to views. MainWindowViewModel creates page view models on navigation; refresh currently targets inventory. InventoryViewModel uses InventoryService.GetCurrentInventory and sorts serialised stock first, with technician-supplied items last. ReceiveViewModel stages batches, validates quantity and serials, strips leading S and checks duplicates. Individual repository writes warrant an atomicity audit. Consume implementation requires further inspection.

## Non-negotiable stock behaviour

- Serialised stock quantities must reflect actual on-hand serial records, not stale aggregate quantities.
- Nonserialised stock uses StockItems.Quantity.
- Receive and consume must prevent duplicates, invalid quantities and quantity drift.
- Audit batch atomicity: failed operations must not silently leave partially applied stock changes.
- Preserve inventory sorting, exports, user items, e-waste and monthly reporting semantics.
- Preserve strict inventory matching and PDF parsing behaviour, including same-line/next-line serial extraction and leading S normalisation.
- Wall plate detection must account for technician comments, including Additional Information and Complaint Resolved. Preserve Cat5e default and explicit Cat6 override where applicable.
- Verify ODU bracket consumption, Flexi Tin handling and IDU serial handling against production code. Ground-mount Flexi Tin exclusion is a pending requirement, not a confirmed implemented feature.

## Email integration

The 14 December 2026 decision supersedes earlier public release plans. Target a private Avalonia release candidate for Scott and selected NBN technicians on 31 December 2026. Defer public distribution and public OAuth verification to Task 08. Do not add technician identity verification or a central licensing server.

Use the Gmail API with External OAuth for Google Workspace and personal Gmail accounts. Limit the initial OAuth audience to the private group and keep the OAuth client configuration replaceable. Preserve cross-platform authentication and secure credential storage. Retain Microsoft 365 through MailKit IMAP with OAuth 2.0 and custom IMAP password support.

Keep authentication and message retrieval separate from PDF parsing and stock processing. Preserve duplicate-job prevention, retry safety and offline manual operation. Never commit credentials or tokens. Do not send credentials, job cards or mailbox data to a central application server.

Task 04A approved a shared desktop authorization code flow with PKCE and the system browser. The approved scopes are `openid`, `email` and `https://www.googleapis.com/auth/gmail.modify`. Keep the Google client configuration replaceable without source edits. Use the stable Google subject as the account key.

Keep platform adapters outside Core. Windows and Linux are primary targets. macOS Keychain support is future work. Keep runtime credentials out of settings and logs. Preserve the existing DPAPI-protected MSAL cache and custom IMAP vault compatibility. Never import legacy plaintext tokens. Require explicit session-only selection when persistent storage fails. Use disposable fixtures for migration and isolated keyrings for integration tests.

Coordinate settings reads, migrations and writes with the per-file lock. Keep its empty .lock file in place. Validate before replacing settings and require explicit recovery for an unreadable IMAP password. Require TLS on connect or mandatory STARTTLS. Do not run older settings writers alongside the new ones.

Keep credential keys isolated by provider, validated stable subject, OAuth client, purpose and environment. Use nonempty strict UTF-8 up to 4096 bytes without NUL. Run native Linux credential tests only through [the isolated keyring harness](NbnStock.RegressionTests/KEYRING.md). Never target an active desktop keyring. Keep email diagnostics allowlisted. Pass only controlled operations and categories, locally generated per-sync correlation IDs and ordinals, and numeric HTTP status codes from 100 through 599 to diagnostic sinks. Keep raw provider exceptions in exception propagation paths. Use fixed application-authored email error messages and test future HTTP diagnostics with synthetic secrets and disposable log roots.

## Implementation sequence

1. Baseline audit and documentation in Obsidian-compatible Markdown.
2. Bring across missing production fixes and add regression coverage.
3. Implement or complete Gmail provider alongside Microsoft 365 IMAP OAuth, consistent with the existing roadmap.
4. Continue Avalonia inventory, receive and consume parity.
5. Complete bulk operations, user items, reports, e-waste and settings.
6. Validate end-to-end email/job-card processing, database compatibility, backup/restore and error recovery.
7. Package and test Linux and Windows releases; retain WPF until replacement is proven.

## Working rules

- Make small, reviewable changes. Explain files touched and why.
- Do not rewrite the architecture, introduce an ORM, change database formats or add dependencies without justification and approval.
- Prefer shared Core logic over duplicating business rules in UI view models.
- Keep UI responsive; report actionable errors and avoid silently swallowing exceptions.
- Run relevant builds/tests after each change and report exact outcomes.
- Do not push, merge, delete branches or modify live data without explicit approval.
- Maintain a running Markdown record of completed work, outstanding tasks and decisions.

## Expected first response

Return current branch and working-tree status, project structure, build results, production/Avalonia divergence, workflow parity matrix, risks, and a proposed next small task. Clearly distinguish verified findings from assumptions.

## Task 04C.3 dependency checkpoint

Google.Apis.Auth 1.79.0 is approved subject to Phase A verification. The approved Task 04C.0B Core remediation uses Microsoft.Data.Sqlite 10.0.16 and a direct System.Security.Cryptography.Pkcs 10.0.16 reference. Independent High review passed and the publishing documentation finding was corrected. Task 04C.3 is next and remains unstarted. See HANDOVER.md for verification and deployment requirements. The private pilot uses External Testing, whose refresh grants are expected to require reauthorization after seven days. Concurrent WPF and Avalonia use of the same stored Google credential is unsupported during the pilot.
