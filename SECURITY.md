# Security Policy

## Supported Versions

| Version | Status | Security Updates |
|---|---|---|
| `v1.1.2-beta` (`1.1.x`) | Public Beta (Current) | Supported |
| `< 1.1.2` | Legacy / Pre-public | Not supported |

---

## Security Architecture & Guarantees

SystemPulse Pro is designed with defense-in-depth for privileged hardware diagnostics:

- **Standard Mode by Default**: The application manifest specifies `asInvoker` and launches without Administrator privileges or automatic UAC prompts.
- **Explicit User Approval for Elevation & Optional Drivers**:
  - Administrator relaunch occurs only after explicit user action via standard Windows UAC (`runas`).
  - Optional **PawnIO** (`v2.2.0`) driver installation is never bundled silently and requires explicit informed in-app user approval plus Windows UAC.
- **TOCTOU-Hardened Elevated Driver Staging**:
  - When completing an approved elevated PawnIO installation, SystemPulse Pro rejects UNC paths, relative paths, device namespaces, and filesystem symlinks/reparse points (`IsSafeLocalInstallerPath`).
  - Before elevated execution, the installer binary is copied into an atomically created staging directory under `%ProgramData%\SystemPulsePro\VerifiedDriverStaging\` whose Windows ACL restricts all access strictly to `BUILTIN\Administrators` and `NT AUTHORITY\SYSTEM` (inheritance disabled).
  - Both exact pinned **SHA-256** checksum verification and native Windows **`WinVerifyTrust` Authenticode** digital signature verification are performed on the Administrator-locked copy prior to execution, and the staging folder is removed immediately afterward.
- **Windows Security Protections Always Preserved**: SystemPulse Pro never disables or bypasses UAC, Driver Signature Enforcement, Secure Boot, HVCI Memory Integrity, or Windows Defender, and never uses vulnerable legacy WinRing0 drivers (`CVE-2020-14979`).
- **Read-Only Hardware Monitoring & SMART Benchmark Guards**: Hardware monitoring is strictly read-only. Intensive disk benchmarks are blocked by default on drives reporting SMART anomalies or Warning/Critical health, and raw physical device paths (`\\.\PhysicalDrive*`) are permanently refused.
- **Installer Hardening**: The per-user Setup utility enforces canonical trailing-separator Zip-Slip validation, drive-root guards, pre-commit payload verification, and atomic Stage → Verify → Backup → Swap → Auto-Rollback deployment.
- **100% Offline Privacy & Default Redaction**: Zero telemetry or hidden uploads. Exported diagnostic, HTML, CSV, and compatibility reports redact drive serial numbers, computer hostnames, MAC addresses, and local `C:\Users\<username>` paths by default. The `Contact Developer` button opens a clean `mailto:` link with zero attached hardware data.

---

## Code-Signing Disclosure

Current **Public Beta** builds (`SystemPulsePro.exe` and `SystemPulsePro-Setup-1.1.2-win-x64.exe`) are **not EV Authenticode code-signed**, which may trigger Windows SmartScreen prompts on first launch. Always verify downloaded release packages against the published `SHA256SUMS-1.1.2.txt` manifest from GitHub Releases.

---

## Reporting a Vulnerability

Please **do not** report security vulnerabilities in public GitHub issues.

Instead, report security concerns privately by emailing:
- **Developer**: Md. Arafat Islam
- **Email**: [iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)
- **Subject**: `SystemPulse Pro Security Report`

Please include:
- A clear description of the vulnerability and potential security impact.
- Affected version and operating system configuration.
- Step-by-step reproduction instructions or a minimal proof of concept.
- Please avoid attaching unredacted personal drive serial numbers or private system identifiers.

You can expect an initial acknowledgment within **5 business days**, followed by coordinated remediation and credit (if desired) once a fix is released.
