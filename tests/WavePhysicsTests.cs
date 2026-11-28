using System;
using System.Collections.Generic;
using System.Globalization;

namespace WecStudio
{
    internal static class WavePhysicsTests
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const double Deg = Math.PI / 180.0;
        private static int checks;

        internal static void Run()
        {
            checks = 0;
            TestSineSpeedAndWork();
            TestTorqueSignAndTrueZero();
            TestWaveMetricTrueZeros();
            TestAsynchronousTorque();
            TestAngleWrap();
            TestGapsAndDropouts();
            TestNoExtrapolation();
            TestDuplicateAndRegressedSamples();
            TestRaoWithoutTorque();
            TestRaoAndCwr();
            TestCwrRequiresWindowPower();
            TestIrregularLargeOrigin();
            TestStaleWindow();
            TestInputGatesAndInvalidOptions();
        }

        // ------------------------------------------------------------------
        // Analytic speed, power and work
        // ------------------------------------------------------------------

        private static void TestSineSpeedAndWork()
        {
            const double period = 2.0;
            const double omega = Math.PI;              // 2*pi/period
            const double amplitudeDeg = 30.0;
            const double amplitude = amplitudeDeg * Deg;
            const double torque = 12.0;
            const double endTime = 5.7;
            const double dt = 0.01;

            WavePoint[] angle = Make(0, endTime, dt, delegate(double t)
            {
                return amplitudeDeg * Math.Sin(omega * t);
            });
            WavePoint[] torqueSeries = Make(0, endTime, dt, delegate(double t) { return torque; });

            WaveOptions options = Options(period);
            WaveResult result = WavePhysics.Analyze(angle, torqueSeries, null, options);

            Check(result.Speed.Length > 500, "sine: expected a dense speed series");
            Check(!ContainsNaN(result.Speed), "sine: a continuous angle series must not create speed gaps");
            Check(!ContainsNaN(result.Power), "sine: a continuous torque series must not create power gaps");
            Check(result.Power.Length == result.Speed.Length, "sine: speed/power timestamps should align");
            CheckPointsFinite(result.Speed, "sine speed");
            CheckPointsFinite(result.Power, "sine power");

            double sinc = Math.Sin(omega * dt / 2.0) / (omega * dt / 2.0);
            foreach (WavePoint point in result.Speed)
            {
                double expected = amplitude * omega * Math.Cos(omega * point.T) * sinc;
                Near(point.V, expected, 1e-8, "sine: secant speed at interval midpoint");
            }
            foreach (WavePoint point in result.Power)
            {
                double expected = -torque * amplitude * omega * Math.Cos(omega * point.T) * sinc;
                Near(point.V, expected, 1e-7, "sine: instantaneous power");
            }

            double expectedEnergy = -torque * amplitude * Math.Sin(omega * endTime);
            Near(result.Energy, expectedEnergy, 1e-6, "sine: work integral");
            Near(result.ValidSeconds, endTime, 1e-9, "sine: valid power duration");
            Near(result.MeanPower, expectedEnergy / endTime, 1e-6, "sine: mean power");
            IsNan(result.Rao, "sine: RAO without incident elevation must be unavailable");
            IsNan(result.Cwr, "sine: CWR without incident elevation must be unavailable");
        }

        private static void TestTorqueSignAndTrueZero()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double amplitudeDeg = 20.0;
            const double amplitude = amplitudeDeg * Deg;
            const double endTime = 0.5;
            const double dt = 0.005;

            WavePoint[] angle = Make(0, endTime, dt, delegate(double t)
            {
                return amplitudeDeg * Math.Sin(omega * t);
            });
            WavePoint[] zeroTorque = Make(0, endTime, dt, delegate(double t) { return 0.0; });
            WavePoint[] positiveTorque = Make(0, endTime, dt, delegate(double t) { return 4.0; });

            WaveOptions options = Options(period);
            WaveResult zero = WavePhysics.Analyze(angle, zeroTorque, null, options);
            Check(zero.Energy == 0.0, "zero torque: energy must be a true zero, not NaN");
            Check(zero.MeanPower == 0.0, "zero torque: mean power must be a true zero, not NaN");
            Check(zero.ValidSeconds > 0.49, "zero torque: valid duration must still be reported");
            Check(!ContainsNaN(zero.Power), "zero torque: finite zero power points must be kept");
            foreach (WavePoint point in zero.Power) Check(point.V == 0.0, "zero torque: power value must be zero");

            WaveResult negativeSign = WavePhysics.Analyze(angle, positiveTorque, null, options);
            WaveOptions plusOptions = Options(period);
            plusOptions.TorqueSign = 1.0;
            WaveResult positiveSign = WavePhysics.Analyze(angle, positiveTorque, null, plusOptions);

            Check(negativeSign.Energy < 0.0, "default sign: increasing angle with positive torque must give negative work");
            Check(positiveSign.Energy > 0.0, "+1 sign: increasing angle with positive torque must give positive work");
            Near(negativeSign.Energy, -4.0 * amplitude, 1e-9,
                "default sign: work equals minus torque times angular displacement");
            Near(positiveSign.Energy, 4.0 * amplitude, 1e-9,
                "+1 sign: work equals torque times angular displacement");
            Near(negativeSign.Energy, -positiveSign.Energy, 1e-9, "torque sign must exactly reverse work");
            Check(negativeSign.MeanPower * positiveSign.MeanPower < 0.0, "torque sign must reverse mean power");
        }

        private static void TestWaveMetricTrueZeros()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double waveAmp = 0.04;

            WavePoint[] stillAngle = Make(0, 8.0, 0.01, delegate(double t) { return 0.0; });
            WavePoint[] elevation = Make(0, 8.0, 0.01, delegate(double t)
            {
                return waveAmp * Math.Sin(omega * t);
            });
            WavePoint[] zeroTorque = Make(0, 8.0, 0.01, delegate(double t) { return 0.0; });
            WaveOptions options = Options(period);
            options.Cycles = 2;

            WaveResult result = WavePhysics.Analyze(stillAngle, zeroTorque, elevation, options);
            Check(result.Rao == 0.0, "true-zero RAO: a still hinge with a valid wave must give 0 rad/m, not NaN");
            Check(result.Cwr == 0.0, "true-zero CWR: zero power over a covered window must give 0, not NaN");
            Check(result.Energy == 0.0, "true-zero CWR: energy must be a true zero");
            Check(result.MeanPower == 0.0, "true-zero CWR: mean power must be a true zero");
            Check(result.ValidSeconds > 7.9, "true-zero CWR: valid duration must still be reported");

            WaveResult noTorque = WavePhysics.Analyze(stillAngle, null, elevation, options);
            Check(noTorque.Rao == 0.0, "true-zero RAO: RAO should remain available without torque");
            IsNan(noTorque.Cwr, "unavailable CWR: absent torque must give NaN, distinct from a true zero");
        }

        private static void TestAsynchronousTorque()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double amplitudeDeg = 6.0;
            const double amplitude = amplitudeDeg * Deg;
            const double phase = 0.4;
            const double endTime = 7.7;
            const double angleStep = 0.005;
            const double torqueStep = 0.017;
            const double torqueConstant = 7.0;

            WavePoint[] angle = Make(0, endTime, angleStep, delegate(double t)
            {
                return amplitudeDeg * Math.Sin(omega * t + phase);
            });
            WavePoint[] torque = Make(-0.103, endTime + 0.103, torqueStep,
                delegate(double t) { return torqueConstant; });

            WaveResult constant = WavePhysics.Analyze(angle, torque, null, Options(period));
            Check(constant.Power.Length == constant.Speed.Length,
                "asynchronous constant torque: every speed midpoint should be bracketed");
            Check(!ContainsNaN(constant.Power), "asynchronous constant torque: no power gaps expected");
            double expectedEnergy = -torqueConstant * amplitude *
                (Math.Sin(omega * endTime + phase) - Math.Sin(phase));
            Near(constant.Energy, expectedEnergy, 1e-6, "asynchronous constant torque: work integral");
            Near(constant.ValidSeconds, endTime, 1e-9, "asynchronous constant torque: valid duration");

            WavePoint[] varying = Make(-0.103, endTime + 0.103, torqueStep, delegate(double t)
            {
                return 2.0 + 1.5 * Math.Sin(omega * t - 0.9);
            });
            WaveResult result = WavePhysics.Analyze(angle, varying, null, Options(period));
            double sinc = Math.Sin(omega * angleStep / 2.0) / (omega * angleStep / 2.0);
            int paired = 0;
            foreach (WavePoint point in result.Power)
            {
                if (!IsFinite(point.V)) continue;
                double omegaSecant = amplitude * omega * Math.Cos(omega * point.T + phase) * sinc;
                double torqueAtMid = 2.0 + 1.5 * Math.Sin(omega * point.T - 0.9);
                Near(point.V, -torqueAtMid * omegaSecant, 2e-3,
                    "asynchronous varying torque: interpolated pairing at same time");
                paired++;
            }
            Check(paired > 1000, "asynchronous varying torque: expected many paired power points");
        }

        private static void TestAngleWrap()
        {
            const double period = 2.0;
            const double rateDeg = 60.0;
            const double rate = rateDeg * Deg;
            const double dt = 0.005;

            WavePoint[] increasing = Make(0, 2.0, dt, delegate(double t)
            {
                return WrapDeg(170.0 + rateDeg * t);
            });
            WavePoint[] torque = Make(0, 2.0, dt, delegate(double t) { return 2.0; });
            WaveResult up = WavePhysics.Analyze(increasing, torque, null, Options(period));
            Check(!ContainsNaN(up.Speed), "wrap increasing: unwrap must not insert gaps");
            foreach (WavePoint point in up.Speed)
                Near(point.V, rate, 1e-9, "wrap increasing: speed must stay positive after winding");
            Near(up.Energy, -2.0 * rate * 2.0, 1e-8, "wrap increasing: work must follow unwrapped angle");

            WavePoint[] decreasing = Make(0, 2.0, dt, delegate(double t)
            {
                return WrapDeg(-170.0 - rateDeg * t);
            });
            WaveResult down = WavePhysics.Analyze(decreasing, torque, null, Options(period));
            Check(!ContainsNaN(down.Speed), "wrap decreasing: unwrap must not insert gaps");
            foreach (WavePoint point in down.Speed)
                Near(point.V, -rate, 1e-9, "wrap decreasing: speed must stay negative after winding");
            Near(down.Energy, 2.0 * rate * 2.0, 1e-8, "wrap decreasing: work must follow unwrapped angle");
        }

        // ------------------------------------------------------------------
        // Gaps, dropouts and non-finite input
        // ------------------------------------------------------------------

        private static void TestGapsAndDropouts()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double amplitudeDeg = 20.0;
            const double amplitude = amplitudeDeg * Deg;
            const double dt = 0.01;

            WavePoint[] fullAngle = Make(0, 6.0, dt, delegate(double t)
            {
                return amplitudeDeg * Math.Sin(omega * t);
            });
            WavePoint[] fullTorque = Make(0, 6.0, dt, delegate(double t) { return 5.0; });

            List<WavePoint> gappedAngle = new List<WavePoint>();
            foreach (WavePoint point in fullAngle)
                if (point.T <= 2.0 + 1e-12 || point.T >= 2.8 - 1e-12)
                    gappedAngle.Add(point);

            WaveResult gapped = WavePhysics.Analyze(gappedAngle.ToArray(), fullTorque, null, Options(period));
            Check(ContainsNaN(gapped.Speed), "angle gap: speed must contain a NaN separator");
            Check(ContainsNaN(gapped.Power), "angle gap: power must contain a NaN separator");
            CheckPointsFiniteOrNaN(gapped.Speed, "angle gap speed");
            foreach (WavePoint point in gapped.Speed)
                if (IsFinite(point.V))
                    Check(point.T <= 2.0 || point.T >= 2.8, "angle gap: no interval may bridge the gap");
            Near(gapped.ValidSeconds, 5.2, 1e-9, "angle gap: valid duration must exclude the gap");
            double expectedEnergy = -5.0 * amplitude *
                ((Math.Sin(omega * 2.0) - Math.Sin(0.0)) +
                 (Math.Sin(omega * 6.0) - Math.Sin(omega * 2.8)));
            Near(gapped.Energy, expectedEnergy, 1e-6, "angle gap: work must exclude the gap");

            List<WavePoint> gappedTorque = new List<WavePoint>();
            foreach (WavePoint point in fullTorque)
                if (point.T <= 2.0 + 1e-12 || point.T >= 3.0 - 1e-12)
                    gappedTorque.Add(point);
            WaveResult torqueGap = WavePhysics.Analyze(fullAngle, gappedTorque.ToArray(), null, Options(period));
            Check(!ContainsNaN(torqueGap.Speed), "torque gap: continuous angle must keep a continuous speed plot");
            Check(ContainsNaN(torqueGap.Power), "torque gap: power plot must break with NaN");
            Check(FinitePoints(torqueGap.Power) < FinitePoints(torqueGap.Speed),
                "torque gap: power must have fewer valid points than speed");
            Check(torqueGap.ValidSeconds < 5.9 && torqueGap.ValidSeconds > 4.0,
                "torque gap: valid duration must exclude missing power intervals");
            Finite(torqueGap.Energy, "torque gap: remaining work should still be available");

            List<WavePoint> withNaN = new List<WavePoint>(fullAngle);
            withNaN.Insert(300, new WavePoint(3.0, double.NaN));
            WaveResult nonFinite = WavePhysics.Analyze(withNaN.ToArray(), fullTorque, null, Options(period));
            Check(ContainsNaN(nonFinite.Speed), "non-finite angle value: must break the speed segment");
            CheckPointsFiniteOrNaN(nonFinite.Speed, "non-finite angle speed");
        }

        private static void TestNoExtrapolation()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            WavePoint[] angle = Make(0, 6.0, 0.01, delegate(double t)
            {
                return 15.0 * Math.Sin(omega * t);
            });
            WavePoint[] shortTorque = Make(2.0, 4.0, 0.01, delegate(double t) { return 3.0; });

            WaveResult result = WavePhysics.Analyze(angle, shortTorque, null, Options(period));
            Check(!ContainsNaN(result.Speed), "no extrapolation: speed should remain continuous");
            Check(ContainsNaN(result.Power), "no extrapolation: power must not be extended outside torque");
            foreach (WavePoint point in result.Power)
                if (IsFinite(point.V))
                    Check(point.T > 2.0 && point.T < 4.0,
                        "no extrapolation: finite power timestamps must lie strictly inside torque coverage");
            Check(result.ValidSeconds > 1.9 && result.ValidSeconds <= 2.0 + 1e-9,
                "no extrapolation: valid power duration must use only the covered interval");
        }

        private static void TestDuplicateAndRegressedSamples()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double dt = 0.01;

            List<WavePoint> angle = new List<WavePoint>(Make(0, 4.0, dt, delegate(double t)
            {
                return 10.0 * Math.Sin(omega * t);
            }));
            angle.Insert(201, new WavePoint(2.0, 999.0));         // duplicate timestamp
            angle.Add(new WavePoint(1.505, -999.0));              // regressed input order, not on grid
            angle.Add(new WavePoint(Double.NaN, 1.0));            // non-finite timestamp
            angle.Add(new WavePoint(Double.PositiveInfinity, 1.0));

            List<WavePoint> torque = new List<WavePoint>(Make(0, 4.0, dt, delegate(double t)
            {
                return 3.0;
            }));
            torque.Add(new WavePoint(3.0, 50.0));                 // duplicate timestamp
            torque.Add(new WavePoint(0.505, -4.0));               // regressed input order

            WaveResult result = WavePhysics.Analyze(angle.ToArray(), torque.ToArray(), null, Options(period));
            Check(ContainsNaN(result.Speed), "duplicates: duplicate timestamps must break the speed plot");
            CheckPointsFiniteOrNaN(result.Speed, "duplicates speed");
            CheckPointsFiniteOrNaN(result.Power, "duplicates power");
            Finite(result.Energy, "duplicates: remaining intervals should still integrate");

            WavePoint[] ordered = Make(0, 4.0, dt, delegate(double t)
            {
                return 10.0 * Math.Sin(omega * t);
            });
            WavePoint[] orderedTorque = Make(0, 4.0, dt, delegate(double t) { return 3.0; });
            WaveResult a = WavePhysics.Analyze(ordered, orderedTorque, null, Options(period));
            WaveResult b = WavePhysics.Analyze(Reverse(ordered), Reverse(orderedTorque), null, Options(period));
            Near(a.Energy, b.Energy, 1e-9, "regressed input: sorting by timestamp must recover the same work");
            Near(a.ValidSeconds, b.ValidSeconds, 1e-12, "regressed input: same valid duration after sorting");

            WavePoint[] duplicateOnly =
            {
                new WavePoint(1.0, 0.0),
                new WavePoint(1.0, 5.0)
            };
            WaveResult none = WavePhysics.Analyze(duplicateOnly, duplicateOnly, null, Options(period));
            Check(none.Speed.Length == 0, "duplicate-only input: no valid interval may be invented");
            Check(none.WaveStatus != null && none.WaveStatus.Length > 0, "duplicate-only input: status must explain the rejection");
        }

        // ------------------------------------------------------------------
        // RAO and CWR
        // ------------------------------------------------------------------

        private static void TestRaoWithoutTorque()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double angleAmpDeg = 5.0;
            const double angleAmp = angleAmpDeg * Deg;
            const double waveAmp = 0.04;

            WavePoint[] angle = Make(0, 12.0, 0.01, delegate(double t)
            {
                return angleAmpDeg * Math.Sin(omega * t + 0.3);
            });
            WavePoint[] elevation = Make(0, 12.0, 0.01, delegate(double t)
            {
                return waveAmp * Math.Sin(omega * t - 0.2);
            });

            WaveOptions options = Options(period);
            options.Cycles = 3;
            WaveResult result = WavePhysics.Analyze(angle, null, elevation, options);
            Near(result.Rao, angleAmp / waveAmp, 1e-7, "RAO without torque: angle fundamental / wave amplitude");
            Check(result.Power.Length == 0, "RAO without torque: power must be unavailable");
            IsNan(result.Energy, "RAO without torque: energy must be NaN");
            Check(result.ValidSeconds == 0.0, "RAO without torque: no valid power duration");
            IsNan(result.Cwr, "RAO without torque: CWR must be unavailable");
            Check(result.WaveStatus.Contains("CWR"), "RAO without torque: status should mention CWR");
            Check(result.WaveStatus.Contains("力矩") || result.WaveStatus.Contains("扭矩"),
                "RAO without torque: status should explain missing torque");

            WaveOptions unconfirmed = Options(period);
            unconfirmed.Cycles = 3;
            unconfirmed.IncidentConfirmed = false;
            WaveResult rejected = WavePhysics.Analyze(angle, null, elevation, unconfirmed);
            IsNan(rejected.Rao, "unconfirmed incident elevation: RAO must be unavailable");
            IsNan(rejected.Cwr, "unconfirmed incident elevation: CWR must be unavailable");
            Check(rejected.WaveStatus.Contains("入射"), "unconfirmed incident elevation: status must mention incident wave");
            Check(rejected.WaveStatus.Contains("确认"), "unconfirmed incident elevation: status must mention confirmation");

            WavePoint[] flat = Make(0, 12.0, 0.01, delegate(double t) { return 0.0; });
            WaveOptions confirmed = Options(period);
            confirmed.Cycles = 3;
            WaveResult flatResult = WavePhysics.Analyze(angle, null, flat, confirmed);
            IsNan(flatResult.Rao, "flat wave: RAO must not use a vanished denominator");
            IsNan(flatResult.Cwr, "flat wave: CWR must not be invented");
            Check(flatResult.WaveStatus.Contains("平波") || flatResult.WaveStatus.Contains("基频"),
                "flat wave: status must explain the vanishing fundamental");

            WavePoint[] sparse = Make(0, 12.0, 0.4, delegate(double t)
            {
                return waveAmp * Math.Sin(omega * t);
            });
            WaveOptions sparseOptions = Options(period);
            sparseOptions.Cycles = 3;
            sparseOptions.MaxGap = 0.5;
            WaveResult sparseResult = WavePhysics.Analyze(angle, null, sparse, sparseOptions);
            IsNan(sparseResult.Rao, "sparse wave: RAO must reject too few samples per cycle");
            Check(sparseResult.WaveStatus.Contains("样本"), "sparse wave: status must mention insufficient samples");

            List<WavePoint> brokenElevation = new List<WavePoint>();
            foreach (WavePoint point in elevation)
                if (point.T <= 7.0 + 1e-12 || point.T >= 8.0 - 1e-12)
                    brokenElevation.Add(point);
            WaveOptions gapOptions = Options(period);
            gapOptions.Cycles = 3;
            WaveResult gapResult = WavePhysics.Analyze(angle, null, brokenElevation.ToArray(), gapOptions);
            IsNan(gapResult.Rao, "wet-window gap: RAO must reject non-contiguous incident coverage");
            Check(gapResult.WaveStatus.Contains("缺口") || gapResult.WaveStatus.Contains("不连续"),
                "wet-window gap: status must explain discontinuous time coverage");
        }

        private static void TestRaoAndCwr()
        {
            const double period = 2.0;
            const double omega = Math.PI;
            const double dt = 0.01;
            const double angleAmp = 0.10;
            const double waveAmp = 0.05;
            const double anglePhase = 0.4;
            const double wavePhase = -0.7;
            const double damping = 8.0;
            const double width = 0.42;
            const double depth = 2.0;
            const double density = 1000.0;
            const double boundary = 3.0;

            List<WavePoint> angle = new List<WavePoint>();
            List<WavePoint> elevation = new List<WavePoint>();
            for (int i = 0; i <= 800; i++)
            {
                double t = i * dt;
                double a = t < boundary ? 0.30 : angleAmp;
                double e = t < boundary ? 0.09 : waveAmp;
                angle.Add(new WavePoint(t, a / Deg * Math.Sin(omega * t + anglePhase)));
                elevation.Add(new WavePoint(t, e * Math.Sin(omega * t + wavePhase)));
            }

            double sinc = Math.Sin(omega * dt / 2.0) / (omega * dt / 2.0);
            List<WavePoint> torque = new List<WavePoint>();
            for (int i = 0; i < 800; i++)
            {
                double mid = (i + 0.5) * dt;
                double a = mid < boundary ? 0.30 : angleAmp;
                double d = mid < boundary ? 1.0 : damping;
                double omegaSecant = a * omega * Math.Cos(omega * mid + anglePhase) * sinc;
                torque.Add(new WavePoint(mid, d * omegaSecant));
            }

            WaveOptions options = Options(period);
            options.Cycles = 2;
            options.Depth = depth;
            options.Width = width;
            options.Density = density;
            WaveResult result = WavePhysics.Analyze(angle.ToArray(), torque.ToArray(), elevation.ToArray(), options);

            Near(result.Rao, angleAmp / waveAmp, 1e-8, "RAO: single angular amplitude over incident amplitude");
            Check(IsFinite(result.Cwr), "CWR: expected a finite ratio");
            Check(result.WaveStatus.Contains("RAO") && result.WaveStatus.Contains("CWR"),
                "RAO/CWR: status should report both metrics");

            double expectedWindowMean = -damping *
                Math.Pow(angleAmp * omega * sinc, 2.0) * 0.5;
            Check(IsFinite(result.MeanPower), "CWR: overall mean power should be available");
            Check(Math.Abs(result.MeanPower - expectedWindowMean) > 5e-3,
                "CWR: test data must distinguish overall mean from the last-window mean");

            double cg = ReferenceGroupVelocity(period, depth);
            double expectedCwr = expectedWindowMean /
                (width * (density * 9.81 * waveAmp * waveAmp / 2.0) * cg);
            Near(result.Cwr, expectedCwr, Math.Abs(expectedCwr) * 1e-6 + 1e-12,
                "CWR: ratio (not percent) from the same window's mean power and finite-depth group velocity");
            Check(Math.Abs(result.Cwr) < 1.0, "CWR: returned value must be a ratio, not percent");
        }

        private static void TestCwrRequiresWindowPower()
        {
            const double period = 2.0;
            const double omega = Math.PI;

            WavePoint[] angle = Make(0, 12.0, 0.01, delegate(double t)
            {
                return 5.0 * Math.Sin(omega * t + 0.3);
            });
            WavePoint[] elevation = Make(0, 12.0, 0.01, delegate(double t)
            {
                return 0.04 * Math.Sin(omega * t - 0.2);
            });
            List<WavePoint> torque = new List<WavePoint>();
            foreach (WavePoint point in Make(0, 12.0, 0.01, delegate(double t) { return 2.0; }))
                if (point.T <= 7.05 + 1e-12 || point.T >= 7.95 - 1e-12)
                    torque.Add(point);

            WaveOptions options = Options(period);
            options.Cycles = 3;
            WaveResult result = WavePhysics.Analyze(angle, torque.ToArray(), elevation, options);
            Check(IsFinite(result.Rao), "CWR power gap: RAO must remain available without torque coverage");
            IsNan(result.Cwr, "CWR power gap: the same window's mean power is incomplete");
            Check(result.WaveStatus.Contains("CWR"), "CWR power gap: status must mention CWR");
            Check(result.WaveStatus.Contains("不连续") || result.WaveStatus.Contains("功率") ||
                result.WaveStatus.Contains("覆盖"),
                "CWR power gap: status must explain the incomplete power window");
        }

        private static void TestIrregularLargeOrigin()
        {
            const double period = 1.6;
            const double omega = 2.0 * Math.PI / period;
            const double origin = 1.7e9;
            const double angleAmpDeg = 8.0;
            const double waveAmp = 0.03;

            List<double> times = new List<double>();
            double local = 0;
            int index = 0;
            while (local <= 11.5 && index < 5000)
            {
                times.Add(local);
                double step = 0.01 * (1.0 + 0.35 * Math.Sin(index * 0.7));
                local += step;
                index++;
            }

            WavePoint[] angle = new WavePoint[times.Count];
            WavePoint[] elevation = new WavePoint[times.Count];
            for (int i = 0; i < times.Count; i++)
            {
                double t = times[i];
                angle[i] = new WavePoint(origin + t,
                    WrapDeg(178.0 + angleAmpDeg * Math.Sin(omega * t + 0.2)));
                elevation[i] = new WavePoint(origin + t,
                    0.25 + waveAmp * Math.Sin(omega * t - 1.1));
            }

            WaveOptions options = Options(period);
            options.Cycles = 3;
            WaveResult result = WavePhysics.Analyze(angle, null, elevation, options);
            Near(result.Rao, angleAmpDeg * Deg / waveAmp, 1e-3,
                "irregular large-origin RAO: unwrapped offset angle and centred fundamental fit");
            Check(result.WaveStatus.Contains("RAO"), "irregular large-origin RAO: status should report RAO");
        }

        // ------------------------------------------------------------------
        // Staleness, gates and invalid options
        // ------------------------------------------------------------------

        private static void TestStaleWindow()
        {
            const double period = 2.0;
            const double omega = Math.PI;

            WavePoint[] angle = Make(0, 10.0, 0.01, delegate(double t)
            {
                return 8.0 * Math.Sin(omega * t);
            });
            WavePoint[] elevation = Make(0, 10.0, 0.01, delegate(double t)
            {
                return 0.04 * Math.Sin(omega * t);
            });
            WavePoint[] torque = Make(0, 14.0, 0.01, delegate(double t) { return 3.0; });

            WaveOptions options = Options(period);
            options.Cycles = 2;
            WaveResult result = WavePhysics.Analyze(angle, torque, elevation, options);

            IsNan(result.Rao, "stale window: RAO must not be presented as current");
            IsNan(result.Cwr, "stale window: CWR must not be presented as current");
            Check(result.WaveStatus.Contains("陈旧"),
                "stale window: status must explain that the wave window is stale");
            Check(IsFinite(result.Energy), "stale window: speed/power for the available overlap should remain available");
            Check(result.ValidSeconds > 9.0, "stale window: valid power duration should cover the angle record");
        }

        private static void TestInputGatesAndInvalidOptions()
        {
            WaveOptions good = Options(2.0);
            WaveResult empty = WavePhysics.Analyze(null, null, null, good);
            Check(empty != null, "empty input: Analyze must return a result object");
            Check(empty.Speed.Length == 0 && empty.Power.Length == 0, "empty input: arrays must be empty, not null");
            IsNan(empty.Energy, "empty input: energy must be unavailable");
            IsNan(empty.MeanPower, "empty input: mean power must be unavailable");
            IsNan(empty.Rao, "empty input: RAO must be unavailable");
            IsNan(empty.Cwr, "empty input: CWR must be unavailable");
            Check(empty.ValidSeconds == 0.0, "empty input: valid duration must be zero");
            Check(!String.IsNullOrEmpty(empty.WaveStatus), "empty input: a Chinese reason is required");

            WavePoint[] angle = Make(0, 2.0, 0.01, delegate(double t)
            {
                return 10.0 * Math.Sin(Math.PI * t);
            });
            WaveResult noOptions = WavePhysics.Analyze(angle, null, null, null);
            Check(!String.IsNullOrEmpty(noOptions.WaveStatus), "null options: a Chinese reason is required");
            IsNan(noOptions.Rao, "null options: no metrics may be invented");

            WaveOptions badPeriod = Options(2.0);
            badPeriod.Period = 0.0;
            WaveResult periodResult = WavePhysics.Analyze(angle, null, null, badPeriod);
            Check(periodResult.Speed.Length == 0, "invalid period: analysis must be rejected");
            Check(periodResult.WaveStatus.Contains("周期"), "invalid period: status must mention period");

            WaveOptions badGap = Options(2.0);
            badGap.MaxGap = 0.0;
            Check(WavePhysics.Analyze(angle, null, null, badGap).WaveStatus.Contains("MaxGap"),
                "invalid MaxGap: status must mention MaxGap");

            WaveOptions badCycles = Options(2.0);
            badCycles.Cycles = 0;
            Check(WavePhysics.Analyze(angle, null, null, badCycles).WaveStatus.Contains("Cycles"),
                "invalid Cycles: status must mention Cycles");

            WaveOptions badSign = Options(2.0);
            badSign.TorqueSign = 0.0;
            Check(WavePhysics.Analyze(angle, null, null, badSign).WaveStatus.Contains("TorqueSign"),
                "invalid TorqueSign: status must mention TorqueSign");

            // CWR-only physical options must not destroy a valid RAO.
            WavePoint[] raoAngle = Make(0, 12.0, 0.01, delegate(double t)
            {
                return 5.0 * Math.Sin(Math.PI * t + 0.3);
            });
            WavePoint[] raoWave = Make(0, 12.0, 0.01, delegate(double t)
            {
                return 0.04 * Math.Sin(Math.PI * t - 0.2);
            });
            WavePoint[] raoTorque = Make(0, 12.0, 0.01, delegate(double t) { return 2.0; });
            WaveOptions badDepth = Options(2.0);
            badDepth.Cycles = 3;
            badDepth.Depth = 0.0;
            WaveResult depthResult = WavePhysics.Analyze(raoAngle, raoTorque, raoWave, badDepth);
            Check(IsFinite(depthResult.Rao), "invalid CWR depth: valid RAO should still be returned");
            IsNan(depthResult.Cwr, "invalid CWR depth: CWR denominator must not be invented");
            Check(depthResult.WaveStatus.Contains("水深"), "invalid CWR depth: status must mention depth");
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static WaveOptions Options(double period)
        {
            WaveOptions options = new WaveOptions();
            options.Period = period;
            options.Depth = 2.0;
            options.Width = 0.42;
            options.Density = 1000.0;
            options.MaxGap = 0.25;
            options.TorqueSign = -1.0;
            options.Cycles = 3;
            options.IncidentConfirmed = true;
            return options;
        }

        private static WavePoint[] Make(double start, double end, double step, Func<double, double> value)
        {
            List<WavePoint> points = new List<WavePoint>();
            int count = (int)Math.Floor((end - start) / step + 1e-9);
            for (int i = 0; i <= count; i++)
            {
                double t = start + i * step;
                if (t > end + step * 1e-9) break;
                points.Add(new WavePoint(t, value(t)));
            }
            return points.ToArray();
        }

        private static WavePoint[] Reverse(WavePoint[] input)
        {
            WavePoint[] result = new WavePoint[input.Length];
            for (int i = 0; i < input.Length; i++) result[i] = input[input.Length - 1 - i];
            return result;
        }

        private static double WrapDeg(double degrees)
        {
            double value = degrees % 360.0;
            if (value > 180.0) value -= 360.0;
            if (value <= -180.0) value += 360.0;
            return value;
        }

        private static double ReferenceGroupVelocity(double period, double depth)
        {
            const double g = 9.81;
            double omega = 2.0 * Math.PI / period;
            double mu = omega * omega * depth / g;
            double low = 0;
            double high = Math.Max(1.0, mu);
            while (high * Math.Tanh(high) < mu) high *= 2.0;
            for (int i = 0; i < 200; i++)
            {
                double middle = (low + high) * 0.5;
                if (middle * Math.Tanh(middle) < mu) low = middle;
                else high = middle;
            }
            double x = (low + high) * 0.5;
            double celerity = omega * depth / x;
            double factor = twoXFactor(2.0 * x);
            return 0.5 * celerity * (1.0 + factor);
        }

        private static double twoXFactor(double twoX)
        {
            return twoX > 40.0 ? 0.0 : twoX / Math.Sinh(twoX);
        }

        private static bool IsFinite(double value)
        {
            return !Double.IsNaN(value) && !Double.IsInfinity(value);
        }

        private static bool ContainsNaN(WavePoint[] series)
        {
            if (series == null) return false;
            for (int i = 0; i < series.Length; i++)
                if (Double.IsNaN(series[i].V)) return true;
            return false;
        }

        private static int FinitePoints(WavePoint[] series)
        {
            int count = 0;
            foreach (WavePoint point in series)
                if (IsFinite(point.V)) count++;
            return count;
        }

        private static void CheckPointsFinite(WavePoint[] series, string what)
        {
            foreach (WavePoint point in series)
                Check(IsFinite(point.V), what + ": every value must be finite");
        }

        private static void CheckPointsFiniteOrNaN(WavePoint[] series, string what)
        {
            foreach (WavePoint point in series)
                Check(IsFinite(point.V) || Double.IsNaN(point.V), what + ": value must be finite or NaN");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }

        private static void Near(double actual, double expected, double tolerance, string message)
        {
            if (!IsFinite(actual) || Double.IsNaN(expected) ||
                Math.Abs(actual - expected) > tolerance)
                throw new InvalidOperationException(String.Format(Inv,
                    "{0} (expected {1:R}, actual {2:R}, tolerance {3:R})",
                    message, expected, actual, tolerance));
            checks++;
        }

        private static void IsNan(double value, string message)
        {
            Check(Double.IsNaN(value), message);
        }

        private static void Finite(double value, string message)
        {
            Check(IsFinite(value), message);
        }
    }
}
