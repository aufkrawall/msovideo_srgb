using System.Collections.Generic;

namespace msovideo_srgb
{
    /// <summary>
    /// Global SDR calibration for Intel Gen9/Gen9.5 (and compatible) GPUs.
    /// Primaries are applied via a direct D3DKMTEscape CSC call; whitepoint and
    /// gamma are applied through the generated ICC profile's VCGT tag (loaded by
    /// Windows WCS into the driver's gamma LUT). No admin rights required.
    /// </summary>
    public class IntelCalibrationApplicator : CalibrationApplicator
    {
        private IntelDisplayColorManager.SavedState _savedState;

        private IntelCalibrationApplicator(Display display) : base(display)
        {
        }

        public override string Name => "Intel";

        public override bool CanClamp => !Display.HdrActive && !Display.AcmActive;
        public override bool CanClampSDR => true;

        public override bool IsCalibrationActiveSDR => IntelDisplayColorManager.IsCalibrationActive(Display);

        // Gamma is handled by the VCGT tag through WCS, so the (weak) matrix-approximation
        // option is neither needed nor offered for this applicator.
        public override bool SupportMatrixOptimization => false;

        // Gamma/whitepoint reach this GPU only via the profile's VCGT tag (WCS),
        // so the generated profile must always carry it and cannot be optional.
        public override bool ProfileIncludeVcgt => true;
        public override bool ProfileOptional => false;

        public override List<string> Warnings
        {
            get
            {
                List<string> warnings = new List<string>();

                if (Display.HdrActive && Display.AcmActive)
                {
                    warnings.Add("HDR or ACM is active - cannot clamp");
                }
                else if (Display.HdrActive)
                {
                    warnings.Add("HDR is active - cannot clamp");
                }
                else if (Display.AcmActive)
                {
                    warnings.Add("ACM is active - cannot clamp");
                }

                // Gamma + whitepoint are delivered via the profile's VCGT tag through
                // Windows WCS, which this driver supports even though MHC2 is absent.
                // No capability warning is needed; only HDR/ACM states are real blockers.

                return warnings;
            }
        }

        public static CalibrationApplicator Init(Display display)
        {
            if (!IntelDisplayColorManager.IsIntelDisplay(display)) return null;
            if (!IntelDisplayColorManager.Probe(display)) return null;

            return new IntelCalibrationApplicator(display);
        }

        public override void UnapplySDR()
        {
            if (!IsCalibrationActiveSDR) return;

            if (Display.HdrActive)
            {
                throw new ExternalAPIException(
                    "Clamp cannot be disabled while HDR is active. Disable clamp before switching to HDR.");
            }

            if (_savedState != null)
            {
                IntelDisplayColorManager.Restore(Display, _savedState);
                _savedState = null;
            }
            else
            {
                IntelDisplayColorManager.Clear(Display);
            }
        }

        public override void ApplySDR(Calibration calibration, ReportSettings reportSettings)
        {
            // Remember the exact hardware state so UnapplySDR restores it cleanly,
            // including any user gamma ramp that was present before clamping.
            if (_savedState == null)
                _savedState = IntelDisplayColorManager.Capture(Display);

            IntelDisplayColorManager.Apply(Display, calibration, reportSettings.OptimizeMatrix);

            // Break DirectFlip/IndependentFlip promotion so that fullscreen
            // flip-model swapchains keep going through the calibrated pipe.
            DXGISwapChainManager.DisableFlipOptimizationForMoment(Display);
        }
    }
}
