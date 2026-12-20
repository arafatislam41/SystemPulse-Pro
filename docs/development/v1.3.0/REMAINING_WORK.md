# SystemPulse Pro v1.3.0 — Remaining Work & Limitations

## Untested / Externally Blocked Items (Honest Disclosure)
1. **Extended 30–60 Minute v1.3.0 Soak:** A 2-minute live passive monitoring validation passed cleanly (`0.36%` CPU, `125.8 MB` private memory, `0` errors). A full 30–60 minute uninterrupted soak including tray-hidden & Explorer-restart cycles on a clean user desktop is recommended before public release.
2. **Interactive Multi-Monitor & Physical Hardware Matrix:** Laptop battery wear, multi-GPU laptops, Intel hybrid/AMD Ryzen X3D thermal sensors under Advanced Mode + PawnIO, and interactive peripheral tests (Display Pixel Test, Keyboard, Mic, Webcam, USB) require live manual testing across physical machines.
3. **Code Signing Certificate:** Authenticode EV/OV signing remains `Pending Developer Certificate` (inherited from v1.2.2-beta). Production automatic updater continues to enforce strict signature verification and rejects unsigned packages.
4. **Partial Bengali Localization:** All new v1.3.0 navigation labels and page titles have 100% EN/BN catalog parity; some inner technical table headers and diagnostic detail sentences remain English and should be expanded in a future localization pass.
5. **Release Packaging & Publication:** No v1.3.0 installer/portable packages have been generated or published yet; `dist/v1.2.2-beta/` remains untouched and `dev/v1.3.0` remains local-only pending developer review.
