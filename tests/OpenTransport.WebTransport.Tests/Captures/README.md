# Capture snapshots

Copies of capture files of the spec repository (`conformance/captures`, taken by its draft capture
tool from real clients), at commit `255ab3b15bdbaf4773e202b951cebf8a6d5a94fe`. `CaptureReplayTests`
replays the SETTINGS payload and the CONNECT field section of each file against the listener.

| File | Client |
| --- | --- |
| `chrome-all-1.json` | Chrome 158.0.8127.88 (Linux) |
| `firefox-all-1.json` | Firefox 161.0 (Linux) |
| `rust-wtransport-all-1.json` | `wtransport` 0.7.2 |
| `mac-dart-all-1.json` | the Dart client of this project (Rust `quinn` core), from a Mac |
| `apple2-safari-d07-1.json` | Safari 27.2 (macOS), the passing draft 07 run |
| `apple2-safari-d02+07+13-1.json` | Safari 27.2 (macOS), the passing draft 02, 07 and 13 run |

The files are data and are never edited here; a newer capture replaces its file.
