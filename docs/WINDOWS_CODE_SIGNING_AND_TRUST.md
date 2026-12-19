# Windows Code Signing, SmartScreen & Security Trust Readiness

## 1. Current Signing Status (Honest Disclosure)
- **Current Release Status:** **`Pending Developer Certificate`**
- **First-Party Binaries:** `SystemPulsePro.exe`, `SystemPulsePro.Worker.exe`, `SystemPulsePro.Updater.exe`, `SystemPulsePro.dll`, `SystemPulsePro.Core.dll`, `SystemPulsePro.Infrastructure.dll`, and `SystemPulsePro-Setup-1.2.2-win-x64.exe` are currently **unsigned** because no publicly trusted OV/EV code-signing certificate or Microsoft Artifact Signing account has been provisioned yet.
- **Third-Party Binaries:** Bundled `smartctl.exe` (`Smartmontools 7.5`, GPLv2) and third-party NuGet assemblies (`LibreHardwareMonitorLib.dll`, `Vortice.*`, `e_sqlite3.dll`) are **never re-signed** by SystemPulse Pro so upstream provenance and licensing remain intact.

---

## 2. Legitimate Signing Architecture Ready in `v1.2.2`
SystemPulse Pro ships a ready-to-use signing and verification pipeline (`scripts/sign-release.ps1` and `.github/workflows/release-sign.yml`) supporting:
1. **Microsoft Artifact Signing (Azure Trusted Signing)** — recommended when eligible (SHA-256 digest + RFC 3161 timestamp at `http://timestamp.acs.microsoft.com`, short-lived hardware-backed certificates).
2. **Windows SDK `signtool.exe` with Verified Individual/OV/EV Certificate** — SHA-256 digest (`/fd SHA256`) + RFC 3161 trusted timestamp (`/tr http://timestamp.digicert.com /td SHA256`), storing private keys strictly in hardware tokens (YubiKey/HSM) or protected GitHub Environment secrets (`release-signing`).

### Strict Non-Negotiable Trust Rules
- Never fabricate publisher identities or ship private keys in Git.
- Never install custom root certificates onto user systems or use self-signed certificates as a substitute for public trust.
- Never remove Mark of the Web (MOTW), disable Windows Defender, bypass SmartScreen or Smart App Control, add antivirus exclusions automatically, or modify Windows security policies (UAC, Secure Boot, HVCI, WDAC/AppLocker).
- Always sign first-party executables **before** generating installer payloads, Portable ZIPs, `SHA256SUMS-*.txt`, and cryptographically signed update manifests (`update-manifest-*.sig.json`).
- Keep update manifest verification public keys strictly separate from offline release signing keys.

---

## 3. Compatibility with Windows Security Controls

| Windows Security Mechanism | SystemPulse Pro v1.2.2 Behavior | Important Reality & Limitations |
|---|---|---|
| **Windows Defender Antivirus** | Read-only monitoring & standard Win32/D3D11/WMI APIs; never disables Defender or creates exclusions. | Unsigned binaries or low-level hardware utilities occasionally trigger heuristic false positives. |
| **Windows Defender SmartScreen** | Discloses unsigned status honestly; ready for Authenticode signing + RFC 3161 timestamping. | **Signing does NOT guarantee instant SmartScreen acceptance.** Reputation-based SmartScreen warnings may persist after signing until sufficient download reputation accrues. |
| **Smart App Control (SAC)** | Respects OS enforcement policy cleanly. | On Windows 11 with SAC in Enforcement mode, unsigned executables without cloud reputation are blocked until legitimately signed. |
| **Windows UAC** | Launches `asInvoker` in Standard Mode; Installer de-elevates app launch after Finish; Advanced Mode elevation requires explicit user click. | Standard Mode works without elevation. |
| **Secure Boot & HVCI (Memory Integrity)** | Never disables or modifies Secure Boot or HVCI; optional PawnIO signed driver requires explicit user approval and respects OS signature enforcement. | If HVCI/WDAC blocks optional kernel drivers, SystemPulse Pro degrades gracefully to Standard Mode. |
| **Enterprise WDAC / AppLocker** | Treated as authoritative administrative security policy — never bypassed. | Enterprise admins may explicitly allow-list signed publisher/hashes if desired. |

---

## 4. Official False-Positive Submission Procedure
If Windows Defender or a third-party antivirus flags a clean release binary:
1. Verify the file's SHA-256 against the official GitHub Release `SHA256SUMS-1.2.2.txt` and ensure it was built cleanly from tagged open-source code.
2. **Microsoft Security Intelligence (Windows Defender & SmartScreen):** Submit the exact file as a **Software Developer** at `https://www.microsoft.com/en-us/wdsi/filesubmission`, selecting *"Incorrectly detected as malware/PUA"* and providing the GitHub Release URL and build provenance.
3. **Third-Party Vendors:** Submit through the respective vendor's official false-positive portal (e.g., VirusTotal vendor contact list, Malwarebytes, Bitdefender, Kaspersky, ESET) with SHA-256 and public GitHub repository link.
4. Never instruct users to disable real-time protection or whitelist folders blindly.
