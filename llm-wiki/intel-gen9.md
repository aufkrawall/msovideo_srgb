# Intel Gen9/Gen9.5 calibration

Everything here was observed on one system: Intel UHD Graphics 600 (Gemini Lake, `DEV_3185`), driver 31.0.101.2140, Windows 11, internal eDP panel. Other Gen9 GPUs and drivers are expected to behave alike but have not been tested.

## Why a separate path is needed

MHC2 requires Gen11 (Ice Lake) or later. On this system the driver reports no MHC2 support, and Intel's public Control Library (IGCL) and Windows ACM are unavailable too.

## Design

| Stage | Mechanism | Carries |
|---|---|---|
| Pipe CSC (3x3 matrix) | `D3DKMTEscape` to the display driver | Colour space conversion |
| Gamma LUT after the CSC | `vcgt` tag in the generated ICC profile, loaded by Windows | White point, luminance limit, tone curve |

Neither stage needs administrator rights. The generated profile is therefore mandatory for this applicator.

Code: `applicators/IntelCalibrationApplicator.cs`, `tools/intel/IntelDisplayColorManager.cs`, `ColorProfileFactory.MakeVcgtCurves` and `ICCProfileGenerator.MakeVcgtTag`.

## CSC escape

The private data is a 16-byte header followed by a 256-byte payload. All fields are little-endian and packed.

Header: `uint32 0`, `uint16 2` (escape version), `uint16 1` (file version), `uint32 1` (display control), `uint32 18` (get/set CSC coefficients).

| Payload offset | Type | Meaning |
|---|---|---|
| 0 | uint32 | Operation: 1 = get, 2 = set |
| 4 | int32 | Display ID, equal to the Windows CCD target ID |
| 8 | uint32 | Matrix type: 0 = hue and saturation, the only type reported as supported |
| 12 | byte | Supported flag, returned by get |
| 14 | float[9] | Row-major matrix, range -4.0 to 3.9921875 |
| 50 | uint32 | Mode: 0 = not active, 2 = RGB to RGB |

- Rows are outputs.
- The hardware stores a sign and a 9-bit mantissa per coefficient, with a step of 2^-12 below 0.125 up to 2^-7 below 4. `Quantize` rounds to these values and preserves row sums, so greys stay neutral.
- The escape returns `0xC000000D` while the panel is off. The matrix survives the panel turning off and on.

## The CSC works on gamma-encoded values

Measured by visual matching: a coefficient of 0.5 on full red matched code value 128, and 0.25 matched 64. A linear-light matrix would have given 188 and 137.

A linear-light conversion can therefore only be approximated. `FitForEncodedInput` fits the six off-diagonal coefficients to minimise the colour error over in-gamut colours while keeping greys exact. On the test profile the predicted RMS error (CIE 1976 delta E) fell from 3.21 to 2.59 for D65 with Rec. 1886 gamma, and from 5.04 to 3.40 for D93 with L*. These are calculated values, not instrument measurements.

## Paths that do not work

| Path | Result |
|---|---|
| Driver absolute gamma LUT escape (1024 entries) | Returns success, no visible effect |
| Driver relative gamma escape | Persists to the registry, so not used |
| Wide gamut and narrow gamut matrix types | Reported as unsupported |
| Driver 3D LUT escape | Reported as unsupported |
| Newer driver colour pipe escapes | Rejected with `0xC000000D` |
| ICC tone curves (TRC) without a `vcgt` tag | No visible effect |

## Native white

With this applicator, "Native" target white means the panel's own white, with the input profile's `vcgt` not loaded. `ICCMatrixProfile.RawSample` models that state and extrapolates above `vcgt(1)` with a local power law, because the profile never measured those drive levels.

## Precision and banding

- The CSC output reaches the gamma LUT with 8 bits, so coloured gradients can band slightly. Greys pass the CSC unchanged.
- Everything after the LUT keeps more than 8 bits.
- No usable driver setting was found that improves this. Setting the driver's `NumGammaBits` registry value to 10 produced a black screen; do not try it.

## Open questions

- Behaviour on other Gen9 GPUs, on external displays and with several displays.
- Whether the calibration holds during exclusive fullscreen or independent flip. The app disables flip optimisation for a moment after applying, as it does for NVAPI, but this was not tested on its own.
- Accuracy measured with a colorimeter.
