# Opt-in Linux Secret Service verification

Run this from the repository root on Linux. The ordinary Debug and Release regression runs use controlled helper processes and synthetic data. They do not contact Secret Service. The following separate check connects the real production adapter to a disposable GNOME Keyring.

## Prerequisites

Use .NET 10, Bash, coreutils, D-Bus, GNOME Keyring and libsecret's `/usr/bin/secret-tool`. The script checks for tools under `/usr/bin`. A private Unix socket must be permitted. No package installation or desktop keyring configuration is performed.

```bash
dotnet build NbnStock.RegressionTests -c Debug
bash NbnStock.RegressionTests/run-isolated-keyring.sh \
  NbnStock.RegressionTests/bin/Debug/net10.0/NbnStock.RegressionTests.dll
```

For a custom artifacts path, pass the actual built DLL. Use a trusted local build. Run the script as an ordinary user. Never invoke the keyring test mode directly or substitute the active session bus.

## Isolation and results

The script creates a private temporary home, data/config/cache and runtime directories. It starts a dedicated D-Bus daemon on a unique socket and a foreground GNOME Keyring daemon in a clean environment without a graphical session. The test refuses a normal desktop environment. The lock operation targets the disposable keyring only.

Expect checks for creation, replacement, removal, provider/account and case isolation, missing entries, exact Unicode, leading U+FEFF, spaces, LF, CRLF, 4096 UTF-8 bytes, locked lookup/removal and an unavailable bus. The script waits for both daemons to stop and verifies that its temporary home was removed. Treat any failure, timeout or absent final cleanup confirmation as incomplete verification.

## Runtime contract and limitations

- Package libsecret with the CLI at the expected path and a working Secret Service implementation. GNOME success does not establish KDE compatibility. Test the target desktop, unlock prompts and prompt dismissal separately with disposable credentials.
- The persistent adapter sends credentials on stdin only. The 4096-byte limit avoids observed truncation with larger piped inputs on libsecret 0.21.8.2. Supported data is strict UTF-8 without NUL, including exact whitespace and leading U+FEFF.
- The operation deadline is 60 seconds across all commands with up to two additional seconds for child cleanup. Stdout is bounded to 4096 bytes for ordinary operations and 32768 for matching metadata. Stderr is bounded to 4096 bytes. Neither stream is logged.
- One lookup may prompt. Metadata searches use exact application and hashed-key attributes without requesting unlock. A recognised locked diagnostic plus one matching item and no secret indicates Locked. A missing lookup with no matches returns null. Unknown formats, multiple entries or conflicting observations fail as Indeterminate or Unavailable. A denied prompt without reliable lock evidence is not proof of a lock.
- The CLI cannot guarantee an atomic snapshot across commands, or distinguish every provider that hides locked items from a genuine absence. Verify the supported CLI/provider combinations before rollout. No automatic session-only fallback is allowed.
