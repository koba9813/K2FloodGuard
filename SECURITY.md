# Security and privacy

K2 Flood Guard is a local Windows input-filtering utility. Version 1.1 does not intentionally save keystrokes, transmit data, install a driver, modify startup/registry settings, or send Backspace/Ctrl+Z to delete earlier input.

The application uses a user-mode `WH_KEYBOARD_LL` hook and keeps only a short-lived queue of scan codes and timestamps needed for flood detection. Counters are held in memory.

The optional offline trainer reads an existing log only when explicitly run. Its JSON model contains thresholds and aggregate training metadata, not raw key sequences, timestamps, or device IDs. Locally trained models and raw logs are excluded by `.gitignore`; review them before any distribution.

Model loading falls back to the original conservative rule on error: missing, malformed, overly large, unsafe, or training-false-positive models are not applied.

## Reporting a vulnerability

Please open an issue in this repository and include the version, Windows version, reproduction steps, and potential impact. Do not attach raw keyboard logs, passwords, private messages, or other personal input.

## Safe testing

Use the synthetic unit tests first. The hook smoke test installs and removes the hook without suppressing input. Do not test with real credentials or private conversations.
