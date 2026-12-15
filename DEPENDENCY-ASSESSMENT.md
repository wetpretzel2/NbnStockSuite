# Task 04C.0A dependency assessment

Assessment date 15 December 2026. The branch is `feature/avalonia-port` at `005e1c480549aa0db73a1895785b515d69d01449`. The index was empty. The three uncommitted Task 04C.3 Phase A documentation edits were present at entry. Dependency experiments used a disposable archive of HEAD and official NuGet.org with transitive auditing enabled.

## Confirmed advisories

| Package and resolved version | Advisory | Scope and first upstream fix |
|---|---|---|
| SQLitePCLRaw.lib.e_sqlite3 2.1.11 | [GHSA-2m69-gcr7-jv3q / CVE-2025-6965](https://github.com/advisories/GHSA-2m69-gcr7-jv3q), high | Native SQLite memory corruption before 3.50.2. GitHub lists affected package versions through 2.1.11 and no named patched package version. The later 2.1.14 package was independently checked by loading its engine. [SQLite release](https://www.sqlite.org/releaselog/3_50_2.html) |
| System.Security.Cryptography.Pkcs 10.0.0 | [GHSA-846f-f764-76mx / CVE-2026-84008](https://github.com/advisories/GHSA-846f-f764-76mx), high | CMS signature processing denial of service on Windows, Linux and macOS. First patched .NET 10 package is 10.0.13. |
| System.Security.Cryptography.Pkcs 10.0.0 | [GHSA-2fmv-rv2c-59x7 / CVE-2026-70162](https://github.com/advisories/GHSA-2fmv-rv2c-59x7), moderate | Denial of service on Windows. First patched .NET 10 package is 10.0.13. |

All five project graphs contain both affected packages. Desktop RID restores for linux-x64 and win-x64 and WPF win-x64 retained the same package versions and findings. No additional NuGet package advisories or advisory-data retrieval failures appeared. The package findings establish affected versions in the graph. Application-level reachability of the affected code was not tested.

## Complete resolved package inventory

Versions are from restore assets. The lists are additive.

- **Core direct** — MailKit 4.16.0, Microsoft.Data.Sqlite 10.0.4, PdfPig 0.1.14.
- **Core transitive** — MimeKit 4.16.0, BouncyCastle.Cryptography 2.6.2, System.Security.Cryptography.Pkcs 10.0.0, Microsoft.Data.Sqlite.Core 10.0.4, SQLitePCLRaw.bundle_e_sqlite3, SQLitePCLRaw.core, SQLitePCLRaw.lib.e_sqlite3 and SQLitePCLRaw.provider.e_sqlite3 (all 2.1.11).
- **Platform** — Core graph plus direct System.Security.Cryptography.ProtectedData 10.0.8.
- **RegressionTests** — Core and Platform graphs. No direct NuGet references.
- **Windows** — Core graph plus direct Microsoft.Identity.Client 4.84.1 and System.Security.Cryptography.ProtectedData 10.0.8. Microsoft.IdentityModel.Abstractions 8.14.0 is transitive through Microsoft.Identity.Client. Target is net10.0-windows with WPF.
- **Desktop direct** — Core project reference plus Avalonia, Avalonia.Controls.DataGrid, Avalonia.Desktop, Avalonia.Fonts.Inter and Avalonia.Themes.Fluent (all 12.1.0), and AvaloniaUI.DiagnosticsSupport 2.2.1. DiagnosticsSupport assets are disabled outside Debug by the project.
- **Desktop transitive beyond Core** — Avalonia.Angle.Windows.Natives 2.1.27548.20260419, Avalonia.BuildServices 11.3.2, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi, Avalonia.HarfBuzz, Avalonia.Native, Avalonia.Remote.Protocol, Avalonia.Skia, Avalonia.Win32 and Avalonia.X11 (all 12.1.0), HarfBuzzSharp and HarfBuzzSharp.NativeAssets.Linux, .macOS, .WebAssembly and .Win32 (all 8.3.1.3), MicroCom.Runtime 0.11.6, Microsoft.Extensions.DependencyInjection.Abstractions 8.0.0, Microsoft.Extensions.Logging.Abstractions 8.0.0, Microsoft.IO.RecyclableMemoryStream 3.0.1, SkiaSharp and SkiaSharp.NativeAssets.Linux, .macOS, .WebAssembly and .Win32 (all 3.119.4), Tmds.DBus.Protocol 0.94.1.

The vulnerable paths through Core are `MailKit → MimeKit → System.Security.Cryptography.Pkcs` and `Microsoft.Data.Sqlite → SQLitePCLRaw.bundle_e_sqlite3 → SQLitePCLRaw.lib.e_sqlite3`. Platform, Desktop and Windows reach both paths through their Core reference. RegressionTests reaches both directly through Core and again through Platform → Core.

RID selection changes native assets. The x64 Linux SQLite asset is `libe_sqlite3.so` and the Windows asset is `e_sqlite3.dll`. Desktop also selects platform graphics and text libraries. The baseline RID restores resolved 10.0.14 SDK-managed runtime and host downloads for .NETCore.App and ancillary ASP.NET Core packs, with WindowsDesktop runtime assets on win-x64 and reference assets used for cross-targeting. These downloads and the shared runtime have a separate servicing lifecycle from application package advisories.

## Recommended change for approval

| Core package reference | Current | Proposed |
|---|---|---|
| Microsoft.Data.Sqlite | 10.0.4 | 10.0.16 |
| System.Security.Cryptography.Pkcs | Transitive 10.0.0 | Direct 10.0.16 |

Keep MailKit 4.16.0. The newest 4.x candidate checked, MailKit 4.18.1, selects MimeKit 4.18.1, whose applicable dependency still permits PKCS 10.0.0. Moving to MailKit 5 would expand scope. The explicit 10.0.16 package is a supported .NET 10 servicing version and updates the PKCS dependency without changing the MailKit, MimeKit, MSAL or ProtectedData versions. Remove the explicit reference only after upstream selects a supported patched version and the actual resolved graph has been audited. [MailKit 4.18.1](https://www.nuget.org/packages/MailKit/4.18.1) · [MimeKit 4.18.1](https://www.nuget.org/packages/MimeKit/4.18.1) · [PKCS 10.0.16](https://www.nuget.org/packages/System.Security.Cryptography.Pkcs/10.0.16)

Microsoft.Data.Sqlite 10.0.16 upgrades Microsoft.Data.Sqlite.Core to 10.0.16 and all four SQLitePCLRaw packages to 2.1.14. The affected 2.1.11 binary is removed from the graph. The package ID is retained at the newer version. The replacement loaded SQLite **3.54.0** on Linux. Its Windows x64 and macOS x64/arm64 binaries contain the same version string. Those binaries still need native runtime checks. The package preserves the bundled `e_sqlite3` provider and automatic initialization. Repository code opens ordinary Microsoft.Data.Sqlite connections and has no manual SQLitePCLRaw initialization or checked-in publish profile. No source or schema change is proposed. [Microsoft.Data.Sqlite 10.0.16](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.16) · [Microsoft bundling guidance](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions)

Microsoft.Data.Sqlite and PKCS are MIT. SQLitePCLRaw 2.1.14 packages declare Apache-2.0 and the SQLite engine is public domain. Keep applicable licence texts and notices with redistributed builds. Native binaries are packaged for each RID with framework-dependent and self-contained deployment. macOS assets do not establish future notarization, packaging or application support. [SQLite copyright](https://www.sqlite.org/copyright.html)

### Tested alternative

Keeping Microsoft.Data.Sqlite 10.0.4 and explicitly referencing SQLitePCLRaw.bundle_e_sqlite3 3.0.5 also restored clean with PKCS 10.0.16. The bundle resolved SQLitePCLRaw.config.e_sqlite3, provider.e_sqlite3 and core 3.0.5, plus the maintainer's `SQLite` package 3.53.4. It removes the old native package ID entirely and retains automatic initialization. SQLite 3.53.4 loaded on native Linux and passed the same fixture. The native package supplies win-x64, linux-x64, osx-x64 and osx-arm64 assets and carries the SQLite public-domain licence. The wrapper packages use Apache-2.0. Both publish modes would carry the project's selected native asset. This is a maintainer-supported bundle transition but changes more of the dependency graph than the Microsoft servicing path. [Bundle 3.0.5](https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.5) · [Native package](https://www.nuget.org/packages/SQLite/3.53.4)

Microsoft also documents `Microsoft.Data.Sqlite.Core` with a custom provider. Using a system library would require per-OS selection, a guaranteed patched minimum, packaging or provisioning checks and validation of library-loading behavior. The installed OS library does not control the current bundled provider. The maintained bundle options already meet the offline deployment requirement without that dependency on host provisioning.

## Verification and deployment gates

- Before remediation, current NuGet audit found three advisories. All five disposable candidate project restores succeeded with NuGet audit enabled for direct and transitive dependencies and warnings treated as errors.
- The Linux x64 fixture created a fresh database with baseline SQLite 3.49.1. Both candidate engines reopened independent copies and passed parameterized queries, commit, rollback, foreign keys, uniqueness, concurrent reader visibility during a write transaction, duplicate ledger insert with `ON CONFLICT DO NOTHING`, and integrity checking. This tests ordinary SQLite file compatibility on synthetic data.
- The disposable candidate repository passed **106/106 in Debug and 106/106 in Release**, including the historical fingerprint `323342E1A163D8A298F49169BDE91E2DEC53F2C7220A8876B3B876C140C1F099`. The prior 21/21 diagnostic mutation result remains historical.
- Release publishes succeeded for Desktop linux-x64 in both deployment modes, Desktop win-x64 framework-dependent and WPF win-x64 self-contained. All four included the exact 2.1.14 native SQLite binary for their RID. The three Desktop PKCS files matched the 10.0.16 package assets. The WPF self-contained PKCS file matched the 10.0.16 WindowsDesktop runtime pack asset. Both self-contained publishes explicitly selected 10.0.16 runtime packs with `-p:RuntimeFrameworkVersion=10.0.16`. Windows results are Linux cross-publishes and binary inspection. Native Windows execution is pending.
- The installed SDK 10.0.114 and runtime 10.0.14 are behind the 8 December security release. Microsoft lists runtime 10.0.16 and latest SDK 10.0.405. Use a current serviced .NET 10 SDK and runtime on development/build hosts and current .NET and Windows Desktop runtimes on framework-dependent deployment hosts. Rebuild self-contained outputs with patched runtime packs, since end-user runtime updates cannot replace embedded copies. This is separate from the package change. [Microsoft release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)
- Before rollout, confirm the exact native engine and PKCS assembly file version in clean extracted publish directories, run stock and replay regression in both configurations, validate backup/restore and offline startup, and exercise native Windows DPAPI/MSAL and representative IMAP flows with disposable profiles and controlled resources. Repeat native SQLite verification on Windows and supported Linux distribution targets.
- Keep the last known application artefacts and a consistent SQLite backup taken before pilot deployment. If rollback is required, restore executable and native binaries together. Validate the backup with the rollback build on a disposable copy first, account for any stock written since backup, and withhold distribution of the reverted vulnerable build pending remediation.

The two Core dependency edits were approved for Task 04C.0B. Host SDK and runtime servicing remains separate. The completed Google Phase A evidence remains in HANDOVER.md. OAuth implementation remains unstarted.

## Task 04C.0B implementation verification

Scott approved the two Core package-reference edits above. The repository copy was edited and then copied into a disposable archive of HEAD for verification. The full package sets from the eight restores were compared with the Task 04C.0A baseline assets. The only version differences were Microsoft.Data.Sqlite and Microsoft.Data.Sqlite.Core 10.0.4 → 10.0.16, SQLitePCLRaw bundle, core, native library and provider 2.1.11 → 2.1.14, and PKCS 10.0.0 → 10.0.16. PKCS became direct in Core. MailKit resolved to 4.16.0. Fresh official NuGet.org restores with transitive audit and warnings treated as errors passed for Core, Platform, Desktop, Windows, RegressionTests, Desktop linux-x64, Desktop win-x64 and Windows win-x64. Zero known package vulnerabilities were reported for each graph. The three original advisories, downgrade warnings and audit-data errors were absent.

The Linux probe created a database with SQLite 3.49.1 and reopened a disposable copy with 3.54.0. A fresh 3.54.0 database also passed. Checks covered bound parameters, commit, rollback, foreign keys, uniqueness, concurrent reader isolation, replay insert-on-conflict and integrity. The original regression source and all application, schema, credential and diagnostic source files matched HEAD. Debug and Release each passed 106/106 including the persisted fingerprint `323342E1A163D8A298F49169BDE91E2DEC53F2C7220A8876B3B876C140C1F099`. All five projects built in both configurations with zero errors. Warning totals per configuration were Core 19, Desktop 1, Platform 0, RegressionTests 0 and WPF 0 in sequential builds that reused Core. WPF used the 10.0.14 reference pack on Linux. The 21/21 mutation result is historical.

| Release publish | Native SQLite and PKCS verification | Runtime |
|---|---|---|
| Desktop linux-x64 framework-dependent | Exact 2.1.14 native asset and PKCS 10.0.16 package asset. Published probe loaded SQLite 3.54.0. | Requires serviced host. Probe used a disposable 10.0.16 runtime. |
| Desktop linux-x64 self-contained | Exact 2.1.14 native asset and PKCS 10.0.16 package asset. Published probe loaded SQLite 3.54.0. | Microsoft.NETCore.App.Runtime.linux-x64 10.0.16 |
| Desktop win-x64 framework-dependent | Exact 2.1.14 native DLL and Windows-specific PKCS 10.0.16 package asset. | Requires serviced host. |
| WPF win-x64 self-contained | Exact 2.1.14 native DLL and PKCS DLL from the serviced WindowsDesktop runtime pack. | Microsoft.NETCore.App.Runtime.win-x64 and Microsoft.WindowsDesktop.App.Runtime.win-x64, both 10.0.16 |

Publish manifests were checked for the expected dependencies and against the previous vulnerable versions. The Windows outputs were cross-published and inspected on Linux. Native Windows execution remains a deployment gate. The SDK and runtime installed on the development host remain 10.0.114 and 10.0.14. Microsoft provides SDK 10.0.405 and runtime 10.0.16. Framework-dependent outputs require a serviced host runtime. No host changes or deployments were made. [Microsoft servicing release](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.16/10.0.16.md)

## Task 04C.0C independent High review and Task 04C.0D commit approval

High independently confirmed the eight clean NuGet graphs, the seven expected package version changes, the three resolved advisories, the SQLite 3.54.0 execution and compatibility checks, and a SHA-256 match between the loaded native SQLite library and the intended NuGet asset. All five projects built in both configurations and 106/106 regressions passed in each. The published SQLite and PKCS binaries matched the intended assets, with the previous vulnerable binaries absent. Application and regression source matched HEAD. The 21/21 diagnostic mutation result remains historical.

High independently verified both self-contained publishes using the explicit command-line property `-p:RuntimeFrameworkVersion=10.0.16`. The inspected output manifests contained the intended .NET runtime packs, including the Windows Desktop pack for WPF. Ordinary publishing can select a different version under the installed SDK. For future self-contained releases, select an appropriate current security-serviced runtime version explicitly and verify the runtime pack versions in the published manifests and binaries before distribution. Framework-dependent deployments require serviced host runtimes.

Scott approved the commit after correction of the publishing documentation finding. Native Windows execution, supported Linux target validation, offline startup and backup/restore verification remain outstanding. Existing production acceptance requirements still apply. Google Phase A findings remain in HANDOVER.md. Task 04C.3 is next and remains unstarted.
