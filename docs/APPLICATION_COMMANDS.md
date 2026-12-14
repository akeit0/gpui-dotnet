# Application commands

Generated from `bindings/application.json`.

| ID | Command | Scope | Flags mask | Version | Payload bytes |
|---:|---|---|---:|---:|---:|
| 1 | Open | window | 0x1FF | 1 | 25–4120 |
| 2 | Close | window | 0x0 | 0 | 0–0 |
| 3 | Activate | window | 0x0 | 0 | 0–0 |
| 4 | SetTitle | window | 0x0 | 1 | 1–4096 |
| 5 | Resize | window | 0x0 | 1 | 8–8 |
| 6 | Minimize | window | 0x0 | 0 | 0–0 |
| 7 | ToggleMaximize | window | 0x0 | 0 | 0–0 |
| 8 | SetTheme | application | 0x0 | 1 | 80–80 |
| 9 | RefreshCode | application | 0x0 | 0 | 0–0 |
| 10 | SetImageBudget | application | 0x0 | 1 | 24–24 |
| 11 | EvictImage | application | 0x0 | 1 | 1–1048576 |
| 12 | ToggleFullscreen | window | 0x0 | 0 | 0–0 |
| 13 | ShowToast | window | 0x0 | 1 | 26–20760 |
| 14 | DismissToast | window | 0x0 | 1 | 1–256 |
| 15 | ClearToasts | window | 0x0 | 0 | 0–0 |
| 20 | SetTray | application | 0x0 | 1 | 38–1048576 |
| 21 | RemoveTray | application | 0x0 | 0 | 0–0 |
