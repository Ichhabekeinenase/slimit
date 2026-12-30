# sLimit
## Formerly known as ssprea-nvidia-control


Inspired by MSI Afterburner, sLimit is a highly customizable GUI overclocking tool for NVidia and AMD GPUs that supports Wayland and X11.

## Features

- Overclock profiles
- Fan control and curves (mem-temp-based points; add/remove/apply/reset)
- Fan temp-source selector (hottest auto / Core/Hotspot/Mem single / max-of-2 / auto-hottest)
- Live fan-speed readout (%)
- Dedicated Fan tab
- Fan-curve auto-reset
- Auto apply profile at startup
- Power limit management
- GPU Undervolting (NVVDD/MSVDD rails, `allow_undervolt`)
- Works on Wayland and X11
- Highly customizable (See ![Customization wiki page](https://github.com/ssprea/ssprea-nvidia-control/wiki/Customization))

## Screenshots

Enhanced GUI (GA102 silicon-tuner fork) — live telemetry, NVVDD/MSVDD rail readouts, XBAR/clock telemetry, OC profiles, fan curves, and a Silicon-Tuner expert tab:

![Status](docs/screenshots/status.png)
![Tuning](docs/screenshots/tuning.png)
![Fan](docs/screenshots/fan.png)
![Expert (Silicon-Tuner)](docs/screenshots/experte.png)

## Requirements

- NVidia proprietary driver 555+
- AmdSMI

## Installation:

### Ubuntu/Debian/Mint:

APT Repo available, follow instructions here: https://github.com/ssprea/snvctl-apt-repo/blob/main/README.md

Deb packages available in releases.

### Arch:

There are two AUR packages available:

Latest release version: https://aur.archlinux.org/packages/slimit-gpu

Latest git commit: https://aur.archlinux.org/packages/slimit-gpu-git

```
git clone https://aur.archlinux.org/slimit-gpu.git
cd ssprea-nvidia-control
makepkg -si
```


With yay:

```
yay -S slimit-gpu
```
or

```
yay -S slimit-gpu-git
```


### Windows:

Windows is not currently officially supported, and I don’t provide support for Windows-specific issues.
Currently the latest version that should work on Windows without major problems is 1.1.10, so you’re welcome to give it a try at your own risk.


Currently these features are known to not work on Windows:
  - Startup profile

To run it, download the source code and build manually, then add the snvctl CLI tool exe to the PATH environment variable.
After that you can just run it as an administrator.


-------------------------

### Building:

To build this tool you need to install Make and .NET SDK 10.0


Build and install GUI , Daemon and CLI:
```bash
  git clone https://github.com/ssprea/slimit-gpu.git
  cd ssprea-nvidia-control
  make publish
  sudo make installall
```

Build deb packages to install with dpkg:
```bash
  git clone https://github.com/ssprea/slimit-gpu.git
  cd ssprea-nvidia-control
  make deb
```
The packages will be located in `slimit/SLimit.Gui/bin/Release/deb/` for the gui and `slimit/SLimit.Cli/bin/Release/deb/` for the cli.

You can install them using `sudo dpkg -i <package_path>`


## Local enhancements (nv-tdp-unlocker-linux)

This fork carries the Linux enhancements built for the **nv-tdp-unlocker-linux**
project (tasks T12–T21): NVVDD/MSVDD voltage knobs via NVAPI (volt-rail wrapper,
6.25-mV snap, clamps, OCP guard, readback), tuner-knob bridge
(`GpuApplyTunerKnobs`/`GpuGetTunerTelemetry` → `ga102_tuner_linux.py` via
`SLIMIT_TUNER_SCRIPT`), live telemetry, memory-temperature fan curves, fan
reset + temp-source selector, GUI redesign (opaque theme, tab submenus, expert
mode, German labels), OC profiles, XBAR ratio-clamp fix, mem-OC unified apply,
undervolt path. Delta vs upstream tag 2.0.0: `LOCAL-CHANGES.diff`.

**Companion repo:** https://github.com/Ichhabekeinenase/nv-tdp-unlocker-linux
(TDP/UEFI unlocker: VBIOS power-limit override + GA102 silicon tuner + VIX
loader). Credits: `CREDITS.md`.

## Notice — Test-Environment & Warranty (Disclaimer)

**DE:** Verifiziert unter **Proxmox** mit **Zagitta GPU Unlock** — alles läuft
in einer **Virtuellen Maschine** und wurde **nur so getestet**. Andere Setups
(Bare-Metal, andere Hosts/Hypervisoren) **nicht** getestet. **Absolut keine Garantie** ("AS IS", ohne Mängelgewähr). Companion-Repo (gleicher Disclaimer, DE+EN): https://github.com/Ichhabekeinenase/nv-tdp-unlocker-linux

**EN:** Verified under **Proxmox** with **Zagitta GPU Unlock** — everything runs
in a **virtual machine** and was tested **only that way**. Other setups
(bare-metal, other hosts/hypervisors) **not** tested. **Absolutely no warranty** ("AS IS", without warranty of any kind). Companion repo (same disclaimer, DE+EN): https://github.com/Ichhabekeinenase/nv-tdp-unlocker-linux
