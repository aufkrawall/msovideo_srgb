using System;
using System.Runtime.InteropServices;

namespace msovideo_srgb
{
    /// <summary>
    /// Colour control through the Intel display driver escape interface (D3DKMTEscape).
    /// Neither admin rights nor an Intel background service are required. Tested on an
    /// UHD 600 (Gen9.5, DEV_3185) with driver 31.0.101.2140.
    /// </summary>
    public static class IntelDisplayColorManager
    {
        // Escape header
        private const uint GfxEscapeDisplayControl = 1; // major escape code
        private const ushort EscapeVersion = 2;
        private const ushort FileVersion = 1;

        // Minor escape code
        private const uint ComEscGetSetCscCoefficients = 18;
        private const uint ComEscSetGamma = 23;
        private const uint ComEscGetLastAppliedGamma = 24;

        // CSC operation
        private const uint CscGet = 1;
        private const uint CscSet = 2;

        // CSC matrix type
        private const uint CscHueAndSaturation = 0;

        // CSC mode
        private const uint CscModeNotActive = 0;
        private const uint CscModeRgbRgb = 2;

        // LUT type
        private const uint LutTypeRelative = 0;
        private const uint LutTypeAbsolute = 1;

        private const int CscPayloadSize = 256;
        private const int GammaPayloadSize = 6154;
        private const int LutEntries = 1024;

        // The driver clamps coefficients to this range.
        private const float CscMin = -4.0f;
        private const float CscMax = 3.9921875f;

        #region Native interop

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct D3dkmtOpenAdapterFromDeviceName
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pDeviceName;
            public uint hAdapter;
            public Luid AdapterLuid;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct D3dkmtOpenAdapterFromGdiDisplayName
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            public uint hAdapter;
            public Luid AdapterLuid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3dkmtCloseAdapter
        {
            public uint hAdapter;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3dkmtEscape
        {
            public uint hAdapter;
            public uint hDevice;
            public uint Type; // 0 = D3DKMT_ESCAPE_DRIVERPRIVATE
            public uint Flags;
            public IntPtr pPrivateDriverData;
            public uint PrivateDriverDataSize;
            public uint hContext;
        }

        [DllImport("gdi32.dll", EntryPoint = "D3DKMTOpenAdapterFromDeviceName")]
        private static extern int NativeOpenAdapterFromDeviceName(ref D3dkmtOpenAdapterFromDeviceName data);

        [DllImport("gdi32.dll", EntryPoint = "D3DKMTOpenAdapterFromGdiDisplayName")]
        private static extern int NativeOpenAdapterFromGdiDisplayName(ref D3dkmtOpenAdapterFromGdiDisplayName data);

        [DllImport("gdi32.dll", EntryPoint = "D3DKMTCloseAdapter")]
        private static extern int NativeCloseAdapter(ref D3dkmtCloseAdapter data);

        [DllImport("gdi32.dll", EntryPoint = "D3DKMTEscape")]
        private static extern int NativeEscape(ref D3dkmtEscape data);

        #endregion

        #region Saved state

        public class SavedState
        {
            public float[] CscMatrix;
            public uint CscMode;
            public ushort[] GammaRed;
            public ushort[] GammaGreen;
            public ushort[] GammaBlue;
            public ushort GammaValidEntries;
            public uint GammaType;
        }

        #endregion

        #region Detection

        public static bool IsIntelDisplay(Display display)
        {
            if (display == null) return false;

            // DISPLAYCONFIG_ADAPTER_NAME.adapterDevicePath is of the form
            // "\\?\pci#ven_8086&dev_...#{...}" for Intel adapters.
            string adapter = display.SourceAdapterName ?? string.Empty;
            return adapter.IndexOf("ven_8086", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool Probe(Display display)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0) return false;

            try
            {
                byte[] csc = new byte[CscPayloadSize];
                BitConverter.GetBytes(CscGet).CopyTo(csc, 0);
                BitConverter.GetBytes((int)display.TargetId).CopyTo(csc, 4);
                BitConverter.GetBytes(CscHueAndSaturation).CopyTo(csc, 8);

                int status = RawEscape(hAdapter, ComEscGetSetCscCoefficients, csc);
                return status == 0 && csc[12] != 0; // bCSCFeatureSupport
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        #endregion

        #region Public calibration API

        public static bool IsCalibrationActive(Display display)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0) return false;

            try
            {
                byte[] csc = ReadCsc(hAdapter, display.TargetId);
                return csc != null && BitConverter.ToUInt32(csc, 50) == CscModeRgbRgb;
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        public static SavedState Capture(Display display)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0) return null;

            try
            {
                var state = new SavedState();

                byte[] csc = ReadCsc(hAdapter, display.TargetId);
                if (csc != null)
                {
                    state.CscMatrix = new float[9];
                    for (int i = 0; i < 9; i++)
                        state.CscMatrix[i] = BitConverter.ToSingle(csc, 14 + i * 4);
                    state.CscMode = BitConverter.ToUInt32(csc, 50);
                }

                byte[] gamma = new byte[GammaPayloadSize];
                BitConverter.GetBytes((int)display.TargetId).CopyTo(gamma, 0);
                BitConverter.GetBytes(LutTypeRelative).CopyTo(gamma, 6150);
                if (RawEscape(hAdapter, ComEscGetLastAppliedGamma, gamma) == 0)
                {
                    state.GammaRed = ReadGammaChannel(gamma, 0);
                    state.GammaGreen = ReadGammaChannel(gamma, 2048);
                    state.GammaBlue = ReadGammaChannel(gamma, 4096);
                    state.GammaValidEntries = BitConverter.ToUInt16(gamma, 6148);
                    state.GammaType = BitConverter.ToUInt32(gamma, 6150);
                }

                return state;
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        public static void Restore(Display display, SavedState state)
        {
            if (state == null) return;

            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0) return;

            try
            {
                if (state.CscMatrix != null)
                {
                    SetCsc(hAdapter, display.TargetId, state.CscMatrix, state.CscMode);
                }
                else
                {
                    ClearCsc(hAdapter, display.TargetId);
                }

                ClearAbsoluteGamma(hAdapter, display.TargetId);

                if (state.GammaRed != null && state.GammaValidEntries > 0)
                {
                    SetGamma(hAdapter, display.TargetId, state.GammaRed, state.GammaGreen,
                        state.GammaBlue, state.GammaValidEntries, state.GammaType);
                }
                else
                {
                    ClearGamma(hAdapter, display.TargetId);
                }
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        public static void Apply(Display display, Calibration calibration, bool optimizeMatrix)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0)
                throw new ExternalAPIException("IntelDisplayColorManager", -1);

            try
            {
                // The Intel Gen9.5 driver honours the 3x3 CSC escape (verified visually)
                // but IGNORES the gamma LUT escapes (verified: no panel effect). Therefore
                // all achievable correction is folded into the matrix. When requested,
                // OptimizeMatrix approximates the tone response in the matrix as well.
                Matrix matrix = calibration.MatrixRGBToRGB ?? Matrix.Identity();

                // Whitepoint/gamma are delivered by the profile's VCGT via WCS
                // (Windows loads it into the driver's gamma LUT). The CSC matrix here
                // carries only the primaries/colour-space correction, so the two do
                // not double-correct.

                if (optimizeMatrix && calibration.FinalGamma != null)
                {
                    Matrix optimization = OptimizeMatrix(matrix,
                        (i, x) => new ScaledToneCurve(calibration.FinalGamma[i]).SampleAt(x));
                    matrix = matrix * optimization;
                }

                float[] coefficients = new float[9];
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        coefficients[i * 3 + j] = (float)matrix[i, j];

                int status = SetCsc(hAdapter, display.TargetId, coefficients, CscModeRgbRgb);
                if (status != 0)
                    throw new ExternalAPIException("Intel CSC escape", status);
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        /// <summary>
        /// Iteratively approximates a nonlinear tone response into a 3x3 matrix,
        /// so the correction survives on hardware that only exposes a CSC.
        /// Adapted from ADLDisplayColorManager.OptimizeMatrix.
        /// </summary>
        private static Matrix OptimizeMatrix(Matrix matrix, Func<int, double, double> sampleAt)
        {
            ToneCurve srgb = new SrgbEOTF();
            Matrix white = Colorimetry.XYToXYZ(Colorimetry.D65);
            Matrix white3x3 = Matrix.FromDiagonal(white);

            Matrix target = matrix.Map(x => x > 0 ? (x < 1 ? x : 1) : 0);
            target = Matrix.FromDiagonal(target * white).Inverse() * white3x3 * target;

            Matrix finalOptimization = Matrix.Identity();
            for (int iteration = 0; iteration < 10000; iteration++)
            {
                Matrix result = matrix * finalOptimization;
                result = result.Map(x => x > 0 ? (x < 1 ? x : 1) : 0);
                result = result.Map((r, c, x) => sampleAt(r, srgb.SampleInverseAt(x)));
                result = Matrix.FromDiagonal(result * white).Inverse() * white3x3 * result;

                Matrix optimization = result.Inverse() * target;
                if (Matrix.Identity().DifferenceMax(optimization) < 1E-10)
                    break;

                optimization = 0.9 * Matrix.Identity() + 0.1 * optimization;
                finalOptimization = optimization * finalOptimization;
            }
            return finalOptimization;
        }

        public static void Clear(Display display)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0) return;

            try
            {
                ClearCsc(hAdapter, display.TargetId);
                ClearGamma(hAdapter, display.TargetId);
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        #endregion

        #region Escape helpers

        private static ushort ToLutValue(double value)
        {
            if (double.IsNaN(value)) value = 0;
            return (ushort)Math.Round(Math.Max(0.0, Math.Min(1.0, value)) * ushort.MaxValue);
        }

        private static byte[] ReadCsc(uint hAdapter, uint displayId)
        {
            byte[] csc = new byte[CscPayloadSize];
            BitConverter.GetBytes(CscGet).CopyTo(csc, 0);
            BitConverter.GetBytes((int)displayId).CopyTo(csc, 4);
            BitConverter.GetBytes(CscHueAndSaturation).CopyTo(csc, 8);
            return RawEscape(hAdapter, ComEscGetSetCscCoefficients, csc) == 0 ? csc : null;
        }

        private static int SetCsc(uint hAdapter, uint displayId, float[] coefficients, uint mode)
        {
            byte[] csc = new byte[CscPayloadSize];
            BitConverter.GetBytes(CscSet).CopyTo(csc, 0);
            BitConverter.GetBytes((int)displayId).CopyTo(csc, 4);
            BitConverter.GetBytes(CscHueAndSaturation).CopyTo(csc, 8);

            for (int i = 0; i < 9; i++)
            {
                float value = coefficients[i];
                if (value < CscMin) value = CscMin;
                if (value > CscMax) value = CscMax;
                BitConverter.GetBytes(value).CopyTo(csc, 14 + i * 4);
            }

            BitConverter.GetBytes(mode).CopyTo(csc, 50);
            return RawEscape(hAdapter, ComEscGetSetCscCoefficients, csc);
        }

        private static void ClearCsc(uint hAdapter, uint displayId)
        {
            float[] identity = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };
            SetCsc(hAdapter, displayId, identity, CscModeNotActive);
        }

        private static int SetGamma(uint hAdapter, uint displayId,
            ushort[] red, ushort[] green, ushort[] blue, ushort validEntries, uint lutType)
        {
            byte[] gamma = new byte[GammaPayloadSize];
            BitConverter.GetBytes((int)displayId).CopyTo(gamma, 0);

            for (int i = 0; i < LutEntries; i++)
            {
                BitConverter.GetBytes(red[i]).CopyTo(gamma, 4 + i * 2);
                BitConverter.GetBytes(green[i]).CopyTo(gamma, 4 + 2048 + i * 2);
                BitConverter.GetBytes(blue[i]).CopyTo(gamma, 4 + 4096 + i * 2);
            }

            BitConverter.GetBytes(validEntries).CopyTo(gamma, 6148);
            BitConverter.GetBytes(lutType).CopyTo(gamma, 6150);
            return RawEscape(hAdapter, ComEscSetGamma, gamma);
        }

        private static void ClearAbsoluteGamma(uint hAdapter, uint displayId)
        {
            // The ABSOLUTE LUT is a separate hardware stage from the legacy 256-entry
            // relative ramp (GET_LAST_APPLIED_GAMMA cannot read it back). Reset it
            // explicitly to linear so Apply(LUT) is always fully undone.
            ushort[] linear = new ushort[LutEntries];
            for (int i = 0; i < LutEntries; i++)
                linear[i] = (ushort)Math.Round(i * ushort.MaxValue / (double)(LutEntries - 1));
            SetGamma(hAdapter, displayId, linear, linear, linear, LutEntries, LutTypeAbsolute);
        }

        private static void ClearGamma(uint hAdapter, uint displayId)
        {
            ClearAbsoluteGamma(hAdapter, displayId);

            ushort[] relative = new ushort[LutEntries];
            for (int i = 0; i < 256; i++)
                relative[i] = (ushort)(i * 257);
            SetGamma(hAdapter, displayId, relative, relative, relative, 256, LutTypeRelative);
        }

        private static ushort[] ReadGammaChannel(byte[] gamma, int offset)
        {
            ushort[] channel = new ushort[LutEntries];
            for (int i = 0; i < LutEntries; i++)
                channel[i] = BitConverter.ToUInt16(gamma, 4 + offset + i * 2);
            return channel;
        }

        /// <summary>
        /// Sends a driver-private escape to the adapter. The payload is prefixed
        /// with the 16-byte escape header and returned in-place (GET escapes).
        /// </summary>
        private static int RawEscape(uint hAdapter, uint minor, byte[] payload)
        {
            int total = 16 + payload.Length;
            byte[] full = new byte[total];

            // The first header field stays 0.
            BitConverter.GetBytes(EscapeVersion).CopyTo(full, 4);
            BitConverter.GetBytes(FileVersion).CopyTo(full, 6);
            BitConverter.GetBytes(GfxEscapeDisplayControl).CopyTo(full, 8);
            BitConverter.GetBytes(minor).CopyTo(full, 12);
            Buffer.BlockCopy(payload, 0, full, 16, payload.Length);

            IntPtr buffer = Marshal.AllocHGlobal(total);
            try
            {
                Marshal.Copy(full, 0, buffer, total);
                var escape = new D3dkmtEscape
                {
                    hAdapter = hAdapter,
                    Type = 0,
                    pPrivateDriverData = buffer,
                    PrivateDriverDataSize = (uint)total
                };
                int status = NativeEscape(ref escape);
                Marshal.Copy(buffer, full, 0, total);
                Buffer.BlockCopy(full, 16, payload, 0, payload.Length);
                return status;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static uint OpenAdapter(Display display)
        {
            // Preferred: the adapter device path reported by
            // DISPLAYCONFIG_ADAPTER_NAME (DISPLAYCONFIG_ADAPTER_NAME.adapterDevicePath).
            if (!string.IsNullOrEmpty(display.SourceAdapterName))
            {
                var open = new D3dkmtOpenAdapterFromDeviceName { pDeviceName = display.SourceAdapterName };
                if (NativeOpenAdapterFromDeviceName(ref open) == 0 && open.hAdapter != 0)
                    return open.hAdapter;
            }

            // Fallback: the GDI display name (e.g. "\\.\DISPLAY1").
            if (!string.IsNullOrEmpty(display.SourceDeviceName))
            {
                var open = new D3dkmtOpenAdapterFromGdiDisplayName { DeviceName = display.SourceDeviceName };
                if (NativeOpenAdapterFromGdiDisplayName(ref open) == 0 && open.hAdapter != 0)
                    return open.hAdapter;
            }

            return 0;
        }

        private static void CloseAdapter(uint hAdapter)
        {
            var close = new D3dkmtCloseAdapter { hAdapter = hAdapter };
            NativeCloseAdapter(ref close);
        }

        #endregion
    }
}
