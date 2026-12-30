# Security and privacy

K2 Flood Guard is a local Windows input-filtering utility. Version 1.0 does not intentionally save keystrokes, transmit data, install a driver, or modify startup/registry settings.

The application uses a user-mode `WH_KEYBOARD_LL` hook and keeps only a short-lived queue of scan codes and timestamps needed for flood detection. Counters are held in memory.

## Reporting a vulnerability

Please open an issue in this repository and include the version, Windows version, reproduction steps, and potential impact. Do not attach raw keyboard logs, passwords, private messages, or other personal input.

## Safe testing

Use the synthetic unit tests first. The hook smoke test installs and removes the hook without suppressing input. Do not test with real credentials or private conversations.
