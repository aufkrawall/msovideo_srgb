using System.Collections.Generic;

namespace msovideo_srgb
{
    /// <summary>
    /// Global SDR calibration for Intel Gen9/Gen9.5 GPUs.
    /// The color-space conversion is applied via a direct D3DKMTEscape CSC call;
    /// whitepoint, luminance limit and tone curve are applied through the generated
    /// profile's vcgt tag (loaded by Windows into the post-CSC gamma LUT).
    /// No admin rights required.
    /// </summary>
    public class IntelCalibrationApplicator : CalibrationApplicator
    {
        private IntelCalibrationApplicator(Display display) : base(display)
        {
        }

        public override string Name => "Intel";

        public override bool CanClamp => !Display.HdrActive && !Display.AcmActive && Display.IsSourceUnique;
        public override bool CanClampSDR => true;

        public override bool IsCalibrationActiveSDR => IntelDisplayColorManager.IsCalibrationActive(Display);

        // The generated profile always carries the vcgt, so it cannot be optional.
        public override bool ProfileIncludeVcgt => true;
        public override bool ProfileOptional => false;

        // The generated profile's vcgt replaces the input profile's vcgt in the Windows LUT.
        public override bool RawNativeWhite => true;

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

                // Profiles are assigned per desktop source, so duplicated displays would share one vcgt.
                if (!Display.IsSourceUnique)
                {
                    warnings.Add("Duplicate desktop mode – cannot clamp");
                }

                return warnings;
            }
        }

        public static CalibrationApplicator Init(Display display)
        {
            if (!IntelDisplayColorManager.IsGen9Adapter(display.SourceAdapterName)) return null;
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

            IntelDisplayColorManager.Clear(Display);
        }

        public override void ApplySDR(Calibration calibration, ReportSettings reportSettings)
        {
            IntelDisplayColorManager.Apply(Display, calibration);

            // Same as NVAPI: make sure fullscreen flip-model swapchains are re-evaluated
            // after the pipe state changed.
            DXGISwapChainManager.DisableFlipOptimizationForMoment(Display);
        }
    }
}
