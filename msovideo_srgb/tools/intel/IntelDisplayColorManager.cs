using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace msovideo_srgb
{
    /// <summary>
    /// Colour control through the Intel display driver escape interface (D3DKMTEscape).
    /// Neither admin rights nor an Intel background service are required. Tested on an
    /// UHD 600 (Gen9.5, DEV_3185) with driver 31.0.101.2140.
    ///
    /// Only the pipe CSC is driven here. The post-CSC gamma LUT is owned by Windows
    /// (gamma ramp / profile vcgt); the driver's own gamma escapes either have no
    /// visible effect or are persisted to the registry, so they are never touched.
    /// </summary>
    public static class IntelDisplayColorManager
    {
        /// <summary>
        /// Signal domain the pipe CSC operates on. Linear means the driver linearises
        /// before the CSC and re-encodes after it; Encoded means the CSC sees the
        /// gamma-encoded framebuffer values (no degamma stage in use).
        /// </summary>
        public enum CscDomain { Linear, Encoded }

        /// <summary>
        /// Measured on UHD 600 / driver 31.0.101.2140 (visual match test):
        /// with diag(k) the CSC output equals code value k*255 (k=0.5 -> 128, k=0.25 -> 64),
        /// not the linear-light prediction (188 / 137). The escape-driven CSC therefore runs
        /// on gamma-encoded values and the matrix is fitted accordingly.
        /// </summary>
        public static CscDomain Domain = CscDomain.Encoded;

        // Escape header
        private const uint GfxEscapeDisplayControl = 1; // major escape code
        private const ushort EscapeVersion = 2;
        private const ushort FileVersion = 1;

        // Minor escape code
        private const uint ComEscGetSetCscCoefficients = 18;

        // CSC operation
        private const uint CscGet = 1;
        private const uint CscSet = 2;

        // CSC matrix type
        private const uint CscHueAndSaturation = 0;

        // CSC mode
        private const uint CscModeNotActive = 0;
        private const uint CscModeRgbRgb = 2;

        private const int CscPayloadSize = 256;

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
            public uint VidPnSourceId; // written by the kernel; must be present or it overruns the buffer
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

        #region Detection

        // PCI device IDs of Gen9/Gen9.5 graphics. These high bytes are used by no other Intel generation:
        // Skylake, Kaby Lake, Coffee/Whiskey Lake, Comet Lake.
        private static readonly HashSet<int> Gen9DeviceIdPrefixes = new HashSet<int> { 0x19, 0x59, 0x3E, 0x9B };

        // Apollo Lake/Broxton, Gemini Lake, Amber Lake: the high byte is shared with other generations.
        private static readonly HashSet<int> Gen9DeviceIds = new HashSet<int>
        {
            0x0A84, 0x1A84, 0x1A85, 0x5A84, 0x5A85, 0x3184, 0x3185, 0x87C0, 0x87CA
        };

        /// <summary>
        /// True for Intel Gen9/Gen9.5 adapters. Later generations support MHC2 and must not be touched,
        /// since clearing the CSC would also reset the hue and saturation set in Intel's software.
        /// </summary>
        /// <param name="adapterPath">
        /// DISPLAYCONFIG_ADAPTER_NAME.adapterDevicePath, e.g. "\\?\pci#ven_8086&amp;dev_3185&amp;...".
        /// </param>
        public static bool IsGen9Adapter(string adapterPath)
        {
            Match match = Regex.Match(adapterPath ?? string.Empty, "ven_8086&dev_([0-9a-f]{4})", RegexOptions.IgnoreCase);
            if (!match.Success) return false;

            int deviceId = Convert.ToInt32(match.Groups[1].Value, 16);
            return Gen9DeviceIdPrefixes.Contains(deviceId >> 8) || Gen9DeviceIds.Contains(deviceId);
        }

        public static bool Probe(Display display)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0)
            {
                Logger.Info($"Intel probe {display.SourceDeviceName}: cannot open adapter");
                return false;
            }

            try
            {
                byte[] csc = ReadCsc(hAdapter, display.TargetId, out int status);
                bool supported = status == 0 && csc[12] != 0; // bCSCFeatureSupport
                Logger.Info($"Intel probe {display.SourceDeviceName} target={display.TargetId} status=0x{status:X8} " +
                    $"cscSupported={csc[12]} mode={BitConverter.ToUInt32(csc, 50)}");
                return supported;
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
                byte[] csc = ReadCsc(hAdapter, display.TargetId, out int status);
                return status == 0 && BitConverter.ToUInt32(csc, 50) == CscModeRgbRgb;
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        public static void Apply(Display display, Calibration calibration)
        {
            Matrix matrix = calibration.MatrixRGBToRGB ?? Matrix.Identity();

            // Whitepoint, luminance and tone curve are delivered by the profile's vcgt
            // (post-CSC LUT); the CSC carries only the colour-space conversion.
            if (Domain == CscDomain.Encoded)
            {
                matrix = FitForEncodedInput(matrix, calibration);
            }

            float[] coefficients = Quantize(matrix);

            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0)
                throw new ExternalAPIException("IntelDisplayColorManager", -1);

            try
            {
                int status = SetCsc(hAdapter, display.TargetId, coefficients, CscModeRgbRgb);
                Logger.Info($"Intel CSC apply {display.SourceDeviceName} target={display.TargetId} domain={Domain} status=0x{status:X8} " +
                    $"m=[{string.Join(", ", coefficients.Select(c => c.ToString("0.######")))}]");
                if (status != 0)
                    throw new ExternalAPIException("Intel CSC escape", status);
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        public static void Clear(Display display)
        {
            uint hAdapter = OpenAdapter(display);
            if (hAdapter == 0) return;

            try
            {
                int status = SetCsc(hAdapter, display.TargetId, new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, CscModeNotActive);
                Logger.Info($"Intel CSC clear {display.SourceDeviceName} status=0x{status:X8}");
            }
            finally
            {
                CloseAdapter(hAdapter);
            }
        }

        #endregion

        #region Coefficient encoding

        /// <summary>
        /// The pipe CSC stores each coefficient as sign + 9-bit mantissa whose step depends
        /// on the magnitude (2^-12 below 0.125 ... 2^-7 up to 3.9921875). Coefficients are
        /// pre-rounded to exactly representable values so the driver's own rounding cannot shift
        /// them, and each row is nudged (via its finest-step coefficient) so its sum - and with
        /// it the grey axis - stays as close as possible to the unquantised matrix.
        /// </summary>
        public static float[] Quantize(Matrix matrix)
        {
            float[] result = new float[9];
            for (int r = 0; r < 3; r++)
            {
                double target = matrix[r, 0] + matrix[r, 1] + matrix[r, 2];
                double[] q = new double[3];
                for (int c = 0; c < 3; c++) q[c] = QuantizeCoefficient(matrix[r, c]);

                for (int pass = 0; pass < 2; pass++)
                {
                    double error = target - (q[0] + q[1] + q[2]);
                    if (Math.Abs(error) < 1e-9) break;
                    int finest = Enumerable.Range(0, 3).OrderBy(c => Math.Abs(q[c])).First();
                    q[finest] = QuantizeCoefficient(q[finest] + error);
                }

                for (int c = 0; c < 3; c++) result[r * 3 + c] = (float)q[c];
            }
            return result;
        }

        private static readonly double[] RangeLimits = { 0.125, 0.25, 0.5, 1, 2, 4 };

        public static double QuantizeCoefficient(double value)
        {
            double magnitude = Math.Abs(value);
            for (int i = 0; i < RangeLimits.Length; i++)
            {
                bool last = i == RangeLimits.Length - 1;
                if (magnitude >= RangeLimits[i] && !last) continue;
                double step = Math.Pow(2, -12 + i);
                double mantissa = Math.Round(magnitude / step);
                if (mantissa > 511 && !last) continue; // rounds up into the next range
                return Math.Sign(value) * Math.Min(511, mantissa) * step;
            }
            return Math.Sign(value) * 511 / 128.0;
        }

        #endregion

        #region Encoded-domain fit

        /// <summary>
        /// When the CSC sees gamma-encoded values, a linear-light matrix is only exact on the
        /// grey axis. This fits the off-diagonal coefficients (rows keep their sum, so greys
        /// stay exact) to minimise the colour error over an RGB grid, given that the vcgt
        /// afterwards realises the target tone curve per channel.
        /// </summary>
        public static Matrix FitForEncodedInput(Matrix linear, Calibration calibration)
        {
            Matrix toXYZ = Colorimetry.RGBToXYZ(calibration.NativeColorSpace);
            Func<double, double>[] eotf = new Func<double, double>[3];
            for (int i = 0; i < 3; i++)
            {
                ToneCurve curve = calibration.FinalGamma != null ? new ScaledToneCurve(calibration.FinalGamma[i]) : (ToneCurve)new SrgbEOTF();
                eotf[i] = Tabulate(curve);
            }

            var fit = new EncodedFit(linear, toXYZ, eotf);
            double[] start = fit.OffDiagonals(linear);
            double costBefore = fit.Cost(start, out double maxBefore);
            double[] best = NelderMead(x => fit.Cost(x, out _), start, 0.02, 3000);
            double costAfter = fit.Cost(best, out double maxAfter);

            Matrix result = fit.Build(best);
            Logger.Info($"Intel encoded-domain fit: rms dE {Math.Sqrt(costBefore):0.00} -> {Math.Sqrt(costAfter):0.00}, " +
                $"max dE {maxBefore:0.00} -> {maxAfter:0.00}; m={Logger.Format(result)}");
            return costAfter < costBefore ? result : linear;
        }

        private static Func<double, double> Tabulate(ToneCurve curve)
        {
            const int n = 4096;
            double[] table = new double[n + 1];
            for (int i = 0; i <= n; i++) table[i] = curve.SampleAt(i / (double)n);
            return x =>
            {
                if (x <= 0) return table[0];
                if (x >= 1) return table[n];
                double f = x * n;
                int i = (int)f;
                return table[i] + (table[i + 1] - table[i]) * (f - i);
            };
        }

        private class EncodedFit
        {
            private readonly double[,] _linear;
            private readonly double[,] _toXYZ;
            private readonly double[] _white;
            private readonly Func<double, double>[] _eotf;
            private readonly List<double[]> _samples = new List<double[]>();
            private readonly List<double[]> _reference = new List<double[]>();

            public EncodedFit(Matrix linear, Matrix toXYZ, Func<double, double>[] eotf)
            {
                _linear = ToArray(linear);
                _toXYZ = ToArray(toXYZ);
                _eotf = eotf;
                _white = new double[3];
                for (int r = 0; r < 3; r++) _white[r] = _toXYZ[r, 0] + _toXYZ[r, 1] + _toXYZ[r, 2];

                const int levels = 9;
                for (int a = 0; a < levels; a++)
                    for (int b = 0; b < levels; b++)
                        for (int c = 0; c < levels; c++)
                        {
                            if (a == b && b == c) continue; // greys are exact by construction
                            double[] s = { a / (levels - 1.0), b / (levels - 1.0), c / (levels - 1.0) };
                            double[] lin = { eotf[0](s[0]), eotf[1](s[1]), eotf[2](s[2]) };
                            double[] native = new double[3];
                            bool inGamut = true;
                            for (int r = 0; r < 3; r++)
                            {
                                native[r] = _linear[r, 0] * lin[0] + _linear[r, 1] * lin[1] + _linear[r, 2] * lin[2];
                                inGamut &= native[r] >= -1e-6 && native[r] <= 1 + 1e-6;
                                native[r] = Clamp(native[r]);
                            }
                            if (!inGamut) continue; // unreachable either way; would only distort the fit
                            _samples.Add(s);
                            _reference.Add(Lab(native));
                        }
            }

            public double[] OffDiagonals(Matrix m)
            {
                return new[] { m[0, 1], m[0, 2], m[1, 0], m[1, 2], m[2, 0], m[2, 1] };
            }

            public Matrix Build(double[] x)
            {
                double[,] m = new double[3, 3];
                m[0, 1] = x[0]; m[0, 2] = x[1]; m[1, 0] = x[2]; m[1, 2] = x[3]; m[2, 0] = x[4]; m[2, 1] = x[5];
                for (int r = 0; r < 3; r++)
                {
                    double sum = _linear[r, 0] + _linear[r, 1] + _linear[r, 2];
                    double off = 0;
                    for (int c = 0; c < 3; c++) if (c != r) off += m[r, c];
                    m[r, r] = sum - off;
                }
                return Matrix.FromValues(m);
            }

            public double Cost(double[] x, out double max)
            {
                double[,] m = ToArray(Build(x));
                double sum = 0;
                max = 0;
                double[] native = new double[3];
                for (int k = 0; k < _samples.Count; k++)
                {
                    double[] s = _samples[k];
                    for (int r = 0; r < 3; r++)
                        native[r] = _eotf[r](Clamp(m[r, 0] * s[0] + m[r, 1] * s[1] + m[r, 2] * s[2]));
                    double[] lab = Lab(native);
                    double[] reference = _reference[k];
                    double dl = lab[0] - reference[0], da = lab[1] - reference[1], db = lab[2] - reference[2];
                    double e2 = dl * dl + da * da + db * db;
                    sum += e2;
                    if (e2 > max * max) max = Math.Sqrt(e2);
                }
                return sum / _samples.Count;
            }

            private double[] Lab(double[] rgb)
            {
                double[] f = new double[3];
                for (int r = 0; r < 3; r++)
                {
                    double t = (_toXYZ[r, 0] * rgb[0] + _toXYZ[r, 1] * rgb[1] + _toXYZ[r, 2] * rgb[2]) / _white[r];
                    f[r] = t > 216.0 / 24389 ? Math.Pow(t, 1 / 3.0) : (24389.0 / 27 * t + 16) / 116;
                }
                return new[] { 116 * f[1] - 16, 500 * (f[0] - f[1]), 200 * (f[1] - f[2]) };
            }

            private static double Clamp(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

            private static double[,] ToArray(Matrix m)
            {
                double[,] a = new double[3, 3];
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 3; c++)
                        a[r, c] = m[r, c];
                return a;
            }
        }

        private static double[] NelderMead(Func<double[], double> f, double[] start, double step, int maxEvaluations)
        {
            int n = start.Length;
            var points = new double[n + 1][];
            var values = new double[n + 1];
            for (int i = 0; i <= n; i++)
            {
                points[i] = (double[])start.Clone();
                if (i > 0) points[i][i - 1] += step;
                values[i] = f(points[i]);
            }

            int evaluations = n + 1;
            while (evaluations < maxEvaluations)
            {
                int[] order = Enumerable.Range(0, n + 1).OrderBy(i => values[i]).ToArray();
                points = order.Select(i => points[i]).ToArray();
                values = order.Select(i => values[i]).ToArray();

                if (Math.Abs(values[n] - values[0]) < 1e-10) break;

                double[] centroid = new double[n];
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                        centroid[j] += points[i][j] / n;

                Func<double, double[]> along = t => centroid.Select((c, j) => c + t * (points[n][j] - c)).ToArray();

                double[] reflected = along(-1);
                double fr = f(reflected); evaluations++;
                if (fr < values[0])
                {
                    double[] expanded = along(-2);
                    double fe = f(expanded); evaluations++;
                    if (fe < fr) { points[n] = expanded; values[n] = fe; }
                    else { points[n] = reflected; values[n] = fr; }
                }
                else if (fr < values[n - 1])
                {
                    points[n] = reflected; values[n] = fr;
                }
                else
                {
                    double[] contracted = fr < values[n] ? along(-0.5) : along(0.5);
                    double fc = f(contracted); evaluations++;
                    if (fc < Math.Min(fr, values[n]))
                    {
                        points[n] = contracted; values[n] = fc;
                    }
                    else
                    {
                        for (int i = 1; i <= n; i++)
                        {
                            points[i] = points[i].Select((v, j) => points[0][j] + 0.5 * (v - points[0][j])).ToArray();
                            values[i] = f(points[i]); evaluations++;
                        }
                    }
                }
            }

            int bestIndex = Enumerable.Range(0, n + 1).OrderBy(i => values[i]).First();
            return points[bestIndex];
        }

        #endregion

        #region Escape helpers

        private static byte[] ReadCsc(uint hAdapter, uint displayId, out int status)
        {
            byte[] csc = new byte[CscPayloadSize];
            BitConverter.GetBytes(CscGet).CopyTo(csc, 0);
            BitConverter.GetBytes((int)displayId).CopyTo(csc, 4);
            BitConverter.GetBytes(CscHueAndSaturation).CopyTo(csc, 8);
            status = RawEscape(hAdapter, ComEscGetSetCscCoefficients, csc);
            return csc;
        }

        private static int SetCsc(uint hAdapter, uint displayId, float[] coefficients, uint mode)
        {
            byte[] csc = new byte[CscPayloadSize];
            BitConverter.GetBytes(CscSet).CopyTo(csc, 0);
            BitConverter.GetBytes((int)displayId).CopyTo(csc, 4);
            BitConverter.GetBytes(CscHueAndSaturation).CopyTo(csc, 8);
            for (int i = 0; i < 9; i++)
                BitConverter.GetBytes(coefficients[i]).CopyTo(csc, 14 + i * 4);
            BitConverter.GetBytes(mode).CopyTo(csc, 50);
            return RawEscape(hAdapter, ComEscGetSetCscCoefficients, csc);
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
