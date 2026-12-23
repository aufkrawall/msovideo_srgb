# Changelog

Changes in this fork. For everything else, see the [upstream releases](https://github.com/guzenco/msovideo_srgb/releases).

## Unreleased

Based on upstream v2.0.4.

### New

- **Intel Gen9/Gen9.5 calibration:** added an `Intel` applicator that calibrates primaries, white point and gamma on Intel GPUs without MHC2 support. It is offered only on Gen9/Gen9.5 hardware. Tested on UHD Graphics 600 with driver 31.0.101.2140 only.
- **Diagnostics log:** the app writes `msovideo_srgb.log` next to the exe. It can contain user names, local paths and display identifiers.

### Fixed

- **Profiles created as administrator:** a generated profile installed by an elevated instance is handed back to the user, so later runs without elevation can replace it. If replacing fails, the error explains why.
