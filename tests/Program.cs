using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace msovideo_srgb.Tests
{
    /// <summary>
    /// Checks that need no Intel hardware and change no display state.
    /// Exit code 0 means all checks passed.
    /// </summary>
    internal static class Program
    {
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static int _failures;

        private static int Main()
        {
            Run("Only Gen9/Gen9.5 adapters are accepted", Gen9Detection);
            Run("Duplicated, HDR and ACM displays cannot be clamped", ClampPreconditions);
            Run("An unavailable adapter is reported, not ignored", UnavailableAdapter);
            Run("CSC coefficients are representable and keep greys", Quantization);
            Run("White, curves and greys hit their targets", CalibrationTargets);
            Run("Other applicators keep the profile's white as Native", NativeWhiteDefault);
            Run("Only EDIDs with a correct checksum are accepted", EdidChecksum);
            Run("The log masks personal data", LogPrivacy);

            Console.WriteLine(_failures == 0 ? "All checks passed" : _failures + " check(s) failed");
            return _failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action check)
        {
            try
            {
                check();
                Console.WriteLine("PASS  " + name);
            }
            catch (Exception e)
            {
                _failures++;
                Console.WriteLine("FAIL  " + name + ": " + ((e as TargetInvocationException)?.InnerException ?? e).Message);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void CheckNear(double actual, double expected, double tolerance, string what)
        {
            Check(Math.Abs(actual - expected) <= tolerance, $"{what}: {actual:0.#####} instead of {expected:0.#####}");
        }

        private static T InvokePrivate<T>(string method, params object[] args)
        {
            return (T)typeof(IntelDisplayColorManager).GetMethod(method, AnyStatic).Invoke(null, args);
        }

        private static void Gen9Detection()
        {
            string Path(string vendor, string device) => $@"\\?\pci#ven_{vendor}&dev_{device}&subsys_00000000&rev_00#0#{{guid}}";

            // Skylake, Broxton, Apollo Lake, Gemini Lake, Kaby Lake, Amber Lake, Coffee Lake, Whiskey Lake, Comet Lake
            foreach (string id in new[] { "1912", "1a84", "5a85", "3184", "3185", "5917", "591C", "87c0", "87ca", "3e92", "3EA0", "9bc5", "9b41" })
                Check(IntelDisplayColorManager.IsGen9Adapter(Path("8086", id)), id + " was rejected");

            // Broadwell, Cannon Lake, Ice Lake, Jasper Lake, Tiger Lake, Rocket Lake, Alder Lake, DG1, Arc
            foreach (string id in new[] { "1616", "5a52", "8a52", "4e55", "9a49", "4c8a", "46a6", "4905", "56a0" })
                Check(!IntelDisplayColorManager.IsGen9Adapter(Path("8086", id)), id + " was accepted");

            Check(!IntelDisplayColorManager.IsGen9Adapter(Path("10de", "1912")), "another vendor was accepted");
            Check(!IntelDisplayColorManager.IsGen9Adapter(null), "null was accepted");
            Check(!IntelDisplayColorManager.IsGen9Adapter(""), "an empty path was accepted");
        }

        private static CalibrationApplicator IntelApplicator(Display display)
        {
            return (CalibrationApplicator)Activator.CreateInstance(typeof(IntelCalibrationApplicator),
                BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { display }, null);
        }

        private static void ClampPreconditions()
        {
            Check(IntelApplicator(new Display { IsSourceUnique = true }).CanClamp, "a normal display was rejected");

            foreach (Display display in new[]
            {
                new Display { IsSourceUnique = false },
                new Display { IsSourceUnique = true, HdrActive = true },
                new Display { IsSourceUnique = true, AcmActive = true },
            })
            {
                CalibrationApplicator applicator = IntelApplicator(display);
                Check(!applicator.CanClamp && applicator.Warnings.Count == 1,
                    $"duplicated={!display.IsSourceUnique} HDR={display.HdrActive} ACM={display.AcmActive}");
            }
        }

        private static void UnavailableAdapter()
        {
            var display = new Display { SourceAdapterName = @"\\?\none", SourceDeviceName = @"\\.\NONE" };
            Check(!IntelDisplayColorManager.Probe(display), "the probe succeeded");
            Check(!IntelDisplayColorManager.IsCalibrationActive(display), "the calibration was reported as active");

            try
            {
                IntelDisplayColorManager.Clear(display);
            }
            catch (ExternalAPIException)
            {
                return;
            }
            throw new Exception("clearing the matrix failed silently");
        }

        private static void Quantization()
        {
            var random = new Random(1);
            for (int n = 0; n < 2000; n++)
            {
                var m = new double[3, 3];
                for (int r = 0; r < 3; r++)
                {
                    m[r, (r + 1) % 3] = random.NextDouble() - 0.5;
                    m[r, (r + 2) % 3] = random.NextDouble() - 0.5;
                    m[r, r] = 1 - m[r, (r + 1) % 3] - m[r, (r + 2) % 3];
                }

                float[] q = InvokePrivate<float[]>("Quantize", Matrix.FromValues(m));
                for (int r = 0; r < 3; r++)
                    CheckNear(q[r * 3] + q[r * 3 + 1] + q[r * 3 + 2], 1, 1 / 512.0, "row sum");

                foreach (float value in q)
                {
                    double again = InvokePrivate<double>("QuantizeCoefficient", (double)value);
                    Check(again == value, value + " is not a hardware value");
                }
            }
        }

        /// <summary>A wide gamut panel with a bluish native white, calibrated to D65 through its vcgt.</summary>
        private static ICCMatrixProfile SyntheticProfile()
        {
            var space = new Colorimetry.ColorSpace
            {
                Red = new Colorimetry.Point { X = 0.680, Y = 0.320 },
                Green = new Colorimetry.Point { X = 0.265, Y = 0.690 },
                Blue = new Colorimetry.Point { X = 0.150, Y = 0.060 },
                White = Colorimetry.D65,
            };
            Matrix pcs = Colorimetry.RGBToPCSXYZ(space);
            double[] top = { 0.997, 0.920, 0.788 };

            var generator = new ICCProfileGenerator();
            generator.AddTag("wtpt", ICCProfileGenerator.MakeXYZTag(Colorimetry.XYToXYZ(Colorimetry.D65)));
            for (int c = 0; c < 3; c++)
            {
                string channel = "rgb"[c].ToString();
                generator.AddTag(channel + "XYZ", ICCProfileGenerator.MakeXYZTag(pcs[0, c], pcs[1, c], pcs[2, c]));
                generator.AddTag(channel + "TRC", ICCProfileGenerator.MakeCurveTag(x => 0.001 + 0.999 * Math.Pow(x, 2.2), 1024));
            }
            generator.AddTag("lumi", ICCProfileGenerator.MakeLuminanceTag(200));
            generator.AddTag("vcgt", ICCProfileGenerator.MakeVcgtTag(
                top.Select(t => (ToneCurve)new ScaledToneCurve(isAbsolute: true, sampleAt: x => x * t)).ToArray(), 256));

            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, generator.Generate());
                ICCMatrixProfile profile = ICCMatrixProfile.FromFile(path);
                for (int c = 0; c < 3; c++) CheckNear(profile.vcgt[c].SampleAt(1), top[c], 1e-4, "vcgt after reading it back");
                return profile;
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static void CalibrationTargets()
        {
            ICCMatrixProfile profile = SyntheticProfile();
            var whites = new Dictionary<string, Colorimetry.Point>
            {
                { "Native", Colorimetry.NativeWhite }, { "D50", Colorimetry.D50_xy }, { "D65", Colorimetry.D65 }, { "D93", Colorimetry.D93 },
            };
            var gammas = new Dictionary<string, ToneCurve>
            {
                { "none", null }, { "vcgt", null }, { "sRGB", new SrgbEOTF() }, { "2.4", new GammaToneCurve(2.4, 0.001, 0) }, { "L*", new LstarEOTF() },
            };

            foreach (var target in new[] { Colorimetry.sRGB, Colorimetry.Native })
            foreach (var white in whites)
            foreach (var gamma in gammas)
            foreach (double limit in new[] { 1, 0.4 })
            {
                string name = $"white={white.Key} gamma={gamma.Key} limit={limit}";
                Matrix gains = white.Key == "Native" ? profile.RawNativeGains() : Colorimetry.RGBGainsForWhite(profile.matrixXYZ, white.Value);
                var calibration = new Calibration(profile, target, white.Value, profile.Luminance(gains) * limit,
                    gamma.Key == "vcgt", gamma.Value, rawNative: true);

                Matrix fitted = InvokePrivate<Matrix>("FitForEncodedInput", calibration.MatrixRGBToRGB, calibration);
                float[] csc = InvokePrivate<float[]>("Quantize", fitted);
                ToneCurve[] vcgt = ColorProfileFactory.MakeVcgtCurves(calibration);

                Matrix Light(double grey)
                {
                    var light = new double[3, 1];
                    for (int c = 0; c < 3; c++)
                    {
                        double input = Math.Max(0, Math.Min(1, grey * (csc[c * 3] + csc[c * 3 + 1] + csc[c * 3 + 2])));
                        light[c, 0] = profile.RawSample(c, vcgt[c].SampleAt(input));
                    }
                    return profile.matrixXYZ * Matrix.FromValues(light);
                }

                Matrix shown = Light(1);
                double shownSum = shown[0] + shown[1] + shown[2];
                Matrix wanted = calibration.TargetWhite;
                double wantedSum = wanted[0] + wanted[1] + wanted[2];
                CheckNear(shown[0] / shownSum, wanted[0] / wantedSum, 0.0005, name + " white x");
                CheckNear(shown[1] / shownSum, wanted[1] / wantedSum, 0.0005, name + " white y");

                for (int c = 0; c < 3; c++)
                for (int i = 1; i < 256; i++)
                    Check(vcgt[c].SampleAt(i / 255.0) >= vcgt[c].SampleAt((i - 1) / 255.0), name + " vcgt falls at " + i);

                if (gamma.Value == null) continue;
                double black = Light(0)[1] / shown[1];
                var tone = new ScaledToneCurve(gamma.Value);
                foreach (double x in new[] { 0.25, 0.5, 0.75 })
                    CheckNear(Light(x)[1] / shown[1], black + (1 - black) * tone.SampleAt(x), 0.004, name + " grey " + x);
            }
        }

        private static void NativeWhiteDefault()
        {
            ICCMatrixProfile profile = SyntheticProfile();
            var other = new Calibration(profile, Colorimetry.sRGB, Colorimetry.NativeWhite, 200, gamma: new SrgbEOTF());
            for (int i = 0; i < 3; i++) CheckNear(other.TargetWhite[i], profile.whitePoint[i], 1e-9, "target white");
        }

        private static void EdidChecksum()
        {
            bool IsAccepted(byte[] data)
            {
                try
                {
                    new EDID(data);
                    return true;
                }
                catch (EDIDException)
                {
                    return false;
                }
            }

            // Cover every possible checksum value.
            for (int value = 0; value < 256; value++)
            {
                var edid = new byte[128];
                for (int i = 1; i < 7; i++) edid[i] = 0xFF;
                edid[50] = (byte)value;
                edid[127] = (byte)-edid.Sum(b => b);
                Check(IsAccepted(edid), "a valid EDID with checksum " + edid[127] + " was rejected");

                edid[60] ^= 0x55;
                Check(!IsAccepted(edid), "a corrupt EDID with checksum " + edid[127] + " was accepted");
            }
        }

        private static void LogPrivacy()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string masked = Logger.Redact("Could not find '" + home.ToUpperInvariant() + @"\profile.icm'");
            Check(masked == @"Could not find '%USERPROFILE%\profile.icm'", "the user profile path was not masked");

            string adapter = Logger.AdapterId(@"\\?\pci#ven_8086&dev_3185&subsys_00000000&rev_00#0#{guid}");
            Check(adapter == "ven_8086&dev_3185", "adapter logged as " + adapter);
        }
    }
}
