# Changelog

Changes in this fork. For everything else, see the [upstream releases](https://github.com/guzenco/msovideo_srgb/releases).

## 2.0.4.2

Based on upstream v2.0.4.

### Improved

- **Error messages:** the Intel applicator now reports an error if turning the clamp off fails, or if the profile that carries white point and gamma cannot be installed or removed. Driver errors show the status code in readable form.
- **Log privacy:** the log masks the user profile path and no longer contains the Windows user name, the full path of the ICC profile or the full graphics adapter path.

### Fixed

- **Monitor data (EDID) check:** about 1 in 128 valid EDIDs was rejected, so the display was treated as sRGB and clamping to sRGB had no effect. Corrupt EDIDs were accepted. Affects all GPUs.
- **Duplicate desktop mode:** the Intel applicator no longer clamps duplicated displays. Windows assigns one profile to both, so one display would have received the other's white point and gamma.

## 2.0.4.1

Based on upstream v2.0.4.

### New

- **Intel Gen9/Gen9.5 calibration:** added an `Intel` applicator that calibrates primaries, white point and gamma on Intel GPUs without MHC2 support. It is offered only on Gen9/Gen9.5 hardware. Tested on UHD Graphics 600 with driver 31.0.101.2140 only.
- **Diagnostics log:** the app writes `msovideo_srgb.log` next to the exe. It can contain user names, local paths and display identifiers.

### Fixed

- **Profiles created as administrator:** a generated profile installed by an elevated instance is handed back to the user, so later runs without elevation can replace it. If replacing fails, the error explains why.
