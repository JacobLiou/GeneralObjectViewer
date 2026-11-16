# Changelog

## 1.0.0 — SDK internal landing (2026-11-16)

First internal SDK deliverable aligned with [`PRD-SDK.md`](PRD-SDK.md).

### Packages

- `ObjectViewer.Core` — inspection session, adapters, policies, search, refresh, snapshots/diff, controlled editing
- `ObjectViewer.Wpf` — embeddable `ObjectViewerControl` (net8.0-windows)
- `ObjectViewer.Extensions` — optional JSON/YAML/XML/CSV import (optional package)

### Host integration

- Minimal embed path: `ObjectViewerControl.SetRootAsync(InspectionRequest)`
- Sample host: `samples/MinimalHost` (Core + Wpf only; no Demo reference)
- Host docs: root `readme.md`, `doc/PUBLIC_API.md`

### API additions

- `InspectionRequest.SensitivePolicy` / `InspectionRequest.MemberPolicy` — inject host policies (PRD-SDK §6.6)

### Known limitations

- Sync getters cannot be force-aborted
- Snapshots cover loaded nodes only (masked-safe)
- WPF is the only UI stack in 1.0
- Demo Studio is not an SDK deliverable
- No Watch / remote proxy / DB import in 1.0
