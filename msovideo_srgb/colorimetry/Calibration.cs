using System;

namespace msovideo_srgb
{
    public class Calibration
    {
        public ToneCurve[] DeGamma { get; set; }
        public ToneCurve[] ReGamma { get; set; }
        public ToneCurve[] Vcgt { get; set; }

        public Matrix MatrixXYZToXYZ { get; set; }
        public Matrix MatrixRGBToRGB { get; set; }
        public Matrix RGBGains { get; set; }

        public double PeakLuminance { get; set; }
        public double MaxFullFrameLuminance { get; set; }
        public double MinLuminance { get; set; }

        public Colorimetry.ColorSpace NativeColorSpace { get; set; }
        public Matrix NativeColorSpacePCS { get; set; }
        public Matrix NativeWhite { get; set; }

        public ToneCurve[] FinalGamma { get; set; }
        public Colorimetry.ColorSpace TargetColorSpace { get; set; }
        public Matrix TargetColorSpacePCS { get; set; }
        public Matrix TargetWhite { get; set; }

        public Calibration(EDID edid, Colorimetry.ColorSpace targetColorSpace, Colorimetry.Point targetWhitePoint)
        {
            var profileGenerator = new ICCProfileGenerator();

            Colorimetry.ColorSpace edidColorSpace = Colorimetry.sRGB;
            Colorimetry.Point edidWhite = Colorimetry.D65;
            double edidGamma = 2.2;
            if (edid != null)
            {
                edidColorSpace = edid.ColorSpace;
                edidWhite = edidColorSpace.White;
                edidGamma = edid.Gamma;

                edidColorSpace.White = Colorimetry.D65;

                profileGenerator.SetManufacturerID(edid.ManufacturerId);
                profileGenerator.SetDeviceModel(edid.ProductCodeId);
            }

            NativeColorSpace = edidColorSpace;
            NativeColorSpacePCS = Colorimetry.RGBToPCSXYZ(NativeColorSpace);
            NativeWhite = Colorimetry.XYToXYZ(edidWhite);
            
            RGBGains = Matrix.One3x1();
            if (targetWhitePoint.Equals(Colorimetry.NativeWhite))
            {
                TargetWhite = NativeWhite;
            }
            else
            {
                TargetWhite = Colorimetry.XYToXYZ(targetWhitePoint);
                RGBGains = Colorimetry.RGBGainsForWhite(NativeColorSpacePCS, NativeWhite, TargetWhite);
                ApplyRGBGainsToNative(RGBGains);
            }

            CreateCSCMatrices(targetColorSpace);

            ToneCurve gamma = new GammaToneCurve(edidGamma);

            FinalGamma = new ToneCurve[3];
            ReGamma = new ToneCurve[3];
            for (int i = 0; i < 3; i++)
            {
                FinalGamma[i] = new ScaledToneCurve(sampleAt: (x) => gamma.SampleAt(x));
                ReGamma[i] = new ScaledToneCurve(sampleAt: (x) => gamma.SampleInverseAt(x));
            }

            PeakLuminance = 80;
            MaxFullFrameLuminance = 80;
            MinLuminance = 0;
        }

        public Calibration(ICCMatrixProfile profile, Colorimetry.ColorSpace targetColorSpace, Colorimetry.Point targetWhitePoint, double luminance,
            bool useVcgt = false,
            ToneCurve gamma = null,
            bool rawNative = false)
        {
            // rawNative: "Native" white means the panel's own white (profile vcgt not loaded) in every
            // gamma mode, and the output curves map to raw panel drive values with the profile's
            // response extrapolated above vcgt(1) (needed to reach the raw white). Used by applicators
            // whose output LUT replaces the profile vcgt (Intel: CSC + Windows vcgt).
            Func<int, double, double> rawInverse = (c, x) => rawNative ? profile.RawSampleInverse(c, x) : profile.TrcSampleInverse(c, x);

            NativeColorSpacePCS = Colorimetry.XYZToPCSXYZ(profile.matrixXYZ, profile.whitePoint);
            NativeColorSpace = new Colorimetry.ColorSpace(Colorimetry.PCSXYZToXYZ(NativeColorSpacePCS, Colorimetry.XYToXYZ(Colorimetry.D65)));
            NativeWhite = profile.whitePoint;

            // Input profile's vcgt, kept for diagnostics only (ReGamma already contains it).
            Vcgt = profile.vcgt;

            RGBGains = Matrix.One3x1();
            if (targetWhitePoint.Equals(Colorimetry.NativeWhite))
            {
                if (rawNative && profile.vcgt != null)
                {
                    RGBGains = profile.RawNativeGains();
                    TargetWhite = Colorimetry.PCSXYZToXYZ(NativeColorSpacePCS, NativeWhite) * RGBGains;
                    TargetWhite /= TargetWhite[1];
                    ApplyRGBGainsToNative(RGBGains);
                }
                else if (gamma == null && !useVcgt && profile.vcgt != null)
                {
                    Matrix appliedRGBGains = Matrix.FromDiagonal(new double[] {
                        profile.TrcSample(0, profile.vcgt[0].SampleAt(1), true, Matrix.One3x1()),
                        profile.TrcSample(1, profile.vcgt[1].SampleAt(1), true, Matrix.One3x1()),
                        profile.TrcSample(2, profile.vcgt[2].SampleAt(1), true, Matrix.One3x1())
                    });

                    Matrix reverseRGBGains = appliedRGBGains.Inverse() * Matrix.One3x1();

                    TargetWhite = Colorimetry.PCSXYZToXYZ(NativeColorSpacePCS, NativeWhite) * reverseRGBGains;
                    TargetWhite /= TargetWhite[1];
                    ApplyRGBGainsToNative(reverseRGBGains);
                }
                else
                {
                    TargetWhite = NativeWhite;
                }
            }
            else
            {
                TargetWhite = Colorimetry.XYToXYZ(targetWhitePoint);
                RGBGains = Colorimetry.RGBGainsForWhite(NativeColorSpacePCS, NativeWhite, TargetWhite);
                ApplyRGBGainsToNative(RGBGains);
            }

            CreateCSCMatrices(targetColorSpace);

            double currentLuminance = profile.Luminance(RGBGains, gamma);
            RGBGains *= Math.Min(luminance, currentLuminance) / currentLuminance;

            FinalGamma = new ToneCurve[3];
            ReGamma = new ToneCurve[3];
            if (gamma != null || (useVcgt && profile.vcgt != null))
            {
                DeGamma = new ToneCurve[3];

                for (int i = 0; i < 3; i++)
                {
                    int _i = i;
                    ToneCurve scale;
                    if (gamma != null)
                    {
                        FinalGamma[i] = gamma;
                        if (gamma.IsAbsolute())
                        {
                            DeGamma[i] = new ScaledToneCurve(gamma, white: RGBGains[i]);
                            scale = new GammaToneCurve(1);
                        }
                        else
                        {
                            DeGamma[i] = new ScaledToneCurve(gamma);
                            scale = new ScaledToneCurve(new GammaToneCurve(1), black: profile.trcBlack, white: RGBGains[i]);
                        }
                    }
                    else
                    {
                        // rawNative: each channel's calibrated TRC is normalised to reach 1 at full input, so the
                        // white is set by the gains alone (TRC tops below 1 would otherwise tint it), and the
                        // output follows that normalised TRC exactly, whatever the gains.
                        FinalGamma[i] = rawNative
                            ? new ScaledToneCurve(isAbsolute: false, sampleAt: (x) => profile.TrcSample(_i, x, false), black: profile.TrcSample(_i, 0, false), white: 1)
                            : new ScaledToneCurve(isAbsolute: true, sampleAt: (x) => profile.TrcSample(_i, x, !useVcgt, RGBGains));
                        DeGamma[i] = new ScaledToneCurve(isAbsolute: false, sampleAt: (x) => profile.TrcSample(_i, x, !useVcgt), white: rawNative ? 1 : profile.TrcSample(_i, 1, !useVcgt));
                        scale = new ScaledToneCurve(new GammaToneCurve(1), profile.TrcSample(_i, 0), RGBGains[i]);
                    }
                    ReGamma[i] = new ScaledToneCurve(isAbsolute: true, sampleAt: (x) => rawInverse(_i, scale.SampleAt(x)));
                }
            }
            else
            {
                for (int i = 0; i < 3; i++)
                {
                    int _i = i;
                    FinalGamma[i] = rawNative
                        ? new ScaledToneCurve(isAbsolute: true, sampleAt: (x) => RawNormalized(profile, _i, x, RGBGains[_i]))
                        : new ScaledToneCurve(isAbsolute: true, sampleAt: (x) => profile.TrcSample(_i, x, !useVcgt, RGBGains));
                    ReGamma[i] = new ScaledToneCurve(isAbsolute: true, sampleAt: (x) => rawInverse(_i, x));
                }
            }

            PeakLuminance = luminance;
            MaxFullFrameLuminance = luminance;
            MinLuminance = profile.tagBlack * profile.luminance;
        }

        // Raw panel tone for drive x * white drive, normalised like ICCMatrixProfile.TrcSample(i, x, true, gains).
        private static double RawNormalized(ICCMatrixProfile profile, int i, double x, double gain)
        {
            double black = profile.RawSample(i, 0);
            double whiteDrive = profile.RawSampleInverse(i, gain);
            double white = profile.RawSample(i, whiteDrive);
            double sample = profile.RawSample(i, x * whiteDrive);
            return white - black <= 0 ? x : black + (sample - black) * (1 - black) / (white - black);
        }

        private void ApplyRGBGainsToNative(Matrix rgbGains)
        {
            Matrix newNativeXYZ = Colorimetry.PCSXYZToXYZ(NativeColorSpacePCS, NativeWhite) * Matrix.FromDiagonal(rgbGains);
            Matrix newNativeWhite = newNativeXYZ * Matrix.One3x1();
            newNativeXYZ /= newNativeWhite[1];
            newNativeWhite /= newNativeWhite[1];

            NativeColorSpacePCS = Colorimetry.XYZToPCSXYZ(newNativeXYZ, newNativeWhite);
            NativeColorSpace = new Colorimetry.ColorSpace(Colorimetry.PCSXYZToXYZ(NativeColorSpacePCS, Colorimetry.XYToXYZ(Colorimetry.D65)));
            NativeWhite = newNativeWhite;
        }

        private void CreateCSCMatrices(Colorimetry.ColorSpace targetColorSpace)
        {
            if (targetColorSpace.Equals(Colorimetry.Native))
            {
                TargetColorSpace = NativeColorSpace;
                TargetColorSpacePCS = NativeColorSpacePCS;
                MatrixXYZToXYZ = Matrix.Identity();
                MatrixRGBToRGB = Matrix.Identity();
            }
            else
            {
                TargetColorSpace = targetColorSpace;
                TargetColorSpacePCS = Colorimetry.RGBToPCSXYZ(TargetColorSpace);
                MatrixXYZToXYZ = Colorimetry.XYZToXYZ(TargetColorSpace, NativeColorSpace);
                MatrixRGBToRGB = Colorimetry.RGBToRGB(TargetColorSpace, NativeColorSpace);
            }
        }
    }
}
