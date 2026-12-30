# Credits — slimit fork (local enhancements)

## Base

- **ssprea/slimit** — upstream slimit (slimitd / slimit-gui / snvctl):
  daemon/GUI architecture, gRPC contracts shape, profile/OC machinery, build
  system. License: see the upstream repository. This fork = upstream + local
  Linux enhancements (T12–T21); the delta is recorded in `LOCAL-CHANGES.diff`.

## Enhancement sources (ideas/interfaces used — no code taken)

- **NVAPI / NVML (NVIDIA)** — `libnvidia-api.so.1` (NVAPI RM client) + NVML:
  voltage rails (NVVDD/MSVDD), telemetry, capability gating. NVIDIA
  driver/library terms.
- **ilya-zlobintsev/LACT — GPL-3.0** — verified Linux NVAPI interface IDs
  (VOLT_RAILS control, CLK_PROP_RELS, CLK_MEASURE fallbacks). IDs only, no code.
- **MSI Afterburner (MSI)** — UI style reference only (slider+numeric pairs,
  tab layout) for the GUI redesign; no code taken.
- **CommunityToolkit.Mvvm — MIT** — MVVM toolkit (RelayCommand naming).
- **.NET / Avalonia / gRPC — MIT** — build + runtime (daemon/GUI).

## Companion repos

- **nv-tdp-unlocker-linux** — https://github.com/Ichhabekeinenase/nv-tdp-unlocker-linux
  — TDP/UEFI unlocker (VBIOS power-limit override + GA102 silicon tuner +
  VIX loader). The slimit enhancements in this fork are built for it; its
  `CREDITS.md` credits ssprea/slimit and links back here.
- **hawtmale-oss/nv-tdp-unlocker** — GPL-2.0 — the TDP-Unlocker/GA102-tuner
  suite the companion repo ports to Linux (fork:
  https://github.com/Ichhabekeinenase/nv-tdp-unlocker).

## AI assistance

All local enhancement work was produced with AI assistance: **Qwen4**
(`local-ninfer/qwen4-35b-a3b`) through an agentic coding harness; no Claude
involved. The AI is a tool, not an author.
