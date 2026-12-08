## Summary

<!-- Describe what this pull request changes and why. -->

## Type of Change

- [ ] Bug fix
- [ ] New feature or enhancement
- [ ] Hardware / sensor accuracy improvement
- [ ] Security or privacy hardening
- [ ] Localization (English / Bengali / new locale)
- [ ] Documentation or CI update

## Safety, Privacy & Quality Checklist

- [ ] Preserves real-hardware-only integrity (never fabricates or randomizes unavailable sensor readings).
- [ ] Hardware monitoring remains strictly read-only; no BIOS, voltage, fan-curve, or partition modifications.
- [ ] Preserves Windows security protections (never bypasses UAC, Driver Signature Enforcement, Secure Boot, HVCI Memory Integrity, or Windows Defender).
- [ ] Zero telemetry, zero hidden uploads, and zero hardcoded developer-machine specifications or paths.
- [ ] Debug and Release builds succeed with `0 Warnings, 0 Errors`.
- [ ] Automated CI-safe tests (`dotnet test --filter "Category!=PhysicalHardware"`) pass locally, and new regression tests cover the change.
- [ ] If UI strings were added or changed, both English (`en`) and Bengali (`bn`) entries in `LocalizationCatalog.cs` have 100% key parity.
- [ ] Third-party licenses (`THIRD_PARTY_LICENSES.txt`) updated if any dependency changed.

## Verification Notes

<!-- Summarize how you tested this change (specify clearly whether tests used simulated fixtures or live physical hardware). -->
