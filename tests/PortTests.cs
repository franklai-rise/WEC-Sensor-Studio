using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace WecStudio
{
    // Deterministic smoke tests for the injected polling engine, the profile round trip and
    // the streaming disk-first recorder. No serial port is opened and no real device is probed.
    internal static class PortTests
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly List<string> Failures = new List<string>();
        private static string tempRoot;

        internal static void Run()
        {
            Failures.Clear();
            tempRoot = Path.Combine(Path.GetTempPath(), "WecStudio_PortTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                TestProfileRoundTrip();
                TestProfileValidation();
                TestPollingInjected();
                TestPollingFaultAndCancellation();
                TestPollingValidation();
                TestRecordLiveInjected();
                TestRecordLiveCancellation();
                TestRecordLiveFailures();
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); }
                catch (Exception) { /* A leaked temp directory must not hide test results. */ }
            }

            if (Failures.Count > 0)
                throw new InvalidOperationException("PortTests failed:" + Environment.NewLine +
                    String.Join(Environment.NewLine, Failures.ToArray()));
            Console.WriteLine("PortTests: all checks passed.");
        }

        private static void Test(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Failures.Add(name + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        private static void Expect<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(message + " (unexpected " + ex.GetType().Name + ": " + ex.Message + ")", ex);
            }
            throw new InvalidOperationException(message + " (no exception)");
        }

        private static CaptureOptions[] MakeBuses(params int[] channelsPerBus)
        {
            var buses = new CaptureOptions[channelsPerBus.Length];
            for (int b = 0; b < channelsPerBus.Length; b++)
            {
                var channels = new RtuChannel[channelsPerBus[b]];
                for (int c = 0; c < channels.Length; c++)
                {
                    channels[c] = new RtuChannel
                    {
                        Name = "B" + (b + 1) + "通道" + (c + 1),
                        Unit = 1 + b,
                        Function = 3,
                        Address = 100 + c,
                        Format = c == 0 ? "Int16" : "Float32",
                        Order = c == 0 ? "AB" : "ABCD",
                        Gain = 1.5 + 0.5 * b,
                        Offset = -0.25 * b
                    };
                }
                buses[b] = new CaptureOptions
                {
                    Port = "COM" + (b + 1),
                    Baud = 9600 + 2400 * b,
                    Timeout = 500,
                    Period = 25,
                    Parity = b == 1 ? Parity.Even : Parity.None,
                    Stop = b == 2 ? StopBits.Two : StopBits.One,
                    Channels = channels
                };
            }
            return buses;
        }

        private static void TestProfileRoundTrip()
        {
            Test("profile one port stays legacy text", delegate
            {
                CaptureOptions[] buses = MakeBuses(1);
                string path = Path.Combine(tempRoot, "profile_one.csv");
                DualPortProfile.Save(buses, path);
                string settings = path + ".settings.txt";
                Check(File.Exists(settings), "single-port settings file was not created");
                Check(File.ReadAllLines(settings)[0].StartsWith("Modbus RTU / ", StringComparison.Ordinal),
                    "single-port profile should keep the 1.1 text format");
                CheckProfileEqual(buses, DualPortProfile.Load(settings));
            });

            Test("profile two ports stays version 2", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 2);
                string path = Path.Combine(tempRoot, "profile_two.csv");
                DualPortProfile.Save(buses, path);
                string settings = path + ".settings.txt";
                Check(ProfileVersion(settings) == "2", "two-port profile must remain XML version 2 for 1.1");
                CheckProfileEqual(buses, DualPortProfile.Load(settings));
            });

            Test("profile three ports round trips as version 3", delegate
            {
                CaptureOptions[] buses = MakeBuses(2, 1, 2);
                string path = Path.Combine(tempRoot, "profile_three.csv");
                DualPortProfile.Save(buses, path);
                string settings = path + ".settings.txt";
                Check(ProfileVersion(settings) == "3", "three-port profile should use XML version 3");
                CheckProfileEqual(buses, DualPortProfile.Load(settings));
            });

            Test("version 3 profile round trip keeps gain and offset", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1, 1);
                buses[2].Channels[0].Gain = 0.125;
                buses[2].Channels[0].Offset = -7.75;
                string path = Path.Combine(tempRoot, "profile_gain.csv");
                DualPortProfile.Save(buses, path);
                CaptureOptions[] loaded = DualPortProfile.Load(path + ".settings.txt");
                Check(loaded.Length == 3, "three buses expected");
                Check(loaded[2].Channels[0].Gain == 0.125, "gain did not round trip");
                Check(loaded[2].Channels[0].Offset == -7.75, "offset did not round trip");
            });
        }

        private static void TestProfileValidation()
        {
            Test("profile rejects four ports", delegate
            {
                Expect<InvalidDataException>(delegate
                {
                    DualPortProfile.Save(MakeBuses(1, 1, 1, 1), Path.Combine(tempRoot, "four.csv"));
                }, "four ports should be rejected");
            });

            Test("profile rejects duplicate COM ports", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                buses[1].Port = buses[0].Port;
                Expect<InvalidDataException>(delegate
                {
                    DualPortProfile.Save(buses, Path.Combine(tempRoot, "dupport.csv"));
                }, "duplicate COM ports should be rejected");
            });

            Test("profile rejects duplicate channel names", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1, 1);
                buses[2].Channels[0].Name = buses[0].Channels[0].Name;
                Expect<InvalidDataException>(delegate
                {
                    DualPortProfile.Save(buses, Path.Combine(tempRoot, "dupname.csv"));
                }, "duplicate channel names should be rejected");
            });

            Test("profile rejects a port without channels", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                buses[1].Channels = new RtuChannel[0];
                Expect<InvalidDataException>(delegate
                {
                    DualPortProfile.Save(buses, Path.Combine(tempRoot, "nochannel.csv"));
                }, "a port without channels should be rejected");
            });

            Test("profile rejects an unknown version", delegate
            {
                string path = Path.Combine(tempRoot, "unknown.settings.txt");
                File.WriteAllText(path, "<WecRtuCapture version=\"99\"></WecRtuCapture>");
                Expect<InvalidDataException>(delegate { DualPortProfile.Load(path); },
                    "unknown profile version should be rejected");
            });
        }

        private static void TestPollingInjected()
        {
            Test("polling three injected buses maps bus and channel indices", delegate
            {
                CaptureOptions[] buses = MakeBuses(2, 1, 2);
                var busCounts = new int[buses.Length];
                var channelValues = new HashSet<string>(StringComparer.Ordinal);
                var statuses = new List<string>();
                var times = new List<double>();
                int expected = 0;
                foreach (CaptureOptions bus in buses)
                    expected += bus.Channels.Length * 3;

                DualPortPolling.Run(buses,
                    delegate(int busIndex, int channelIndex, double seconds, double value)
                    {
                        busCounts[busIndex]++;
                        channelValues.Add(busIndex.ToString(Inv) + "/" + channelIndex.ToString(Inv));
                        times.Add(seconds);
                        double cycle = value - (100 * busIndex + 10 * channelIndex);
                        Check(cycle == 0 || cycle == 1 || cycle == 2,
                            "injected sample value was not delivered unchanged");
                    },
                    delegate(int busIndex, string message) { statuses.Add(busIndex + "|" + message); },
                    CancellationToken.None,
                    delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                    {
                        int busIndex = Array.IndexOf(buses, bus);
                        for (int cycle = 0; cycle < 3; cycle++)
                            for (int channel = 0; channel < bus.Channels.Length; channel++)
                            {
                                token.ThrowIfCancellationRequested();
                                accept(channel, 100 * busIndex + 10 * channel + cycle);
                            }
                    });

                int delivered = 0;
                foreach (int count in busCounts)
                    delivered += count;
                Check(delivered == expected, "expected " + expected + " samples but received " + delivered);
                Check(busCounts[0] == 6 && busCounts[1] == 3 && busCounts[2] == 6,
                    "per-bus channel counts were not delivered correctly");
                for (int b = 0; b < buses.Length; b++)
                    for (int c = 0; c < buses[b].Channels.Length; c++)
                        Check(channelValues.Contains(b.ToString(Inv) + "/" + c.ToString(Inv)),
                            "missing bus/channel pair " + b + "/" + c);
                for (int i = 1; i < times.Count; i++)
                    Check(times[i] >= times[i - 1], "timestamps must be non-decreasing on the consumer");
                for (int b = 0; b < buses.Length; b++)
                {
                    Check(statuses.Any(s => s.StartsWith(b + "|正在连接", StringComparison.Ordinal)),
                        "missing connect status for bus " + b);
                    Check(statuses.Any(s => s.StartsWith(b + "|正在采集", StringComparison.Ordinal)),
                        "missing collecting status for bus " + b);
                }
            });
        }

        private static void TestPollingFaultAndCancellation()
        {
            Test("polling keeps other ports running after one fault", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1, 1);
                var statuses = new List<string>();
                int samples = 0;
                IOException failure = null;
                try
                {
                    DualPortPolling.Run(buses,
                        delegate(int busIndex, int channelIndex, double seconds, double value)
                        {
                            Interlocked.Increment(ref samples);
                        },
                        delegate(int busIndex, string message) { statuses.Add(busIndex + "|" + message); },
                        CancellationToken.None,
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            int busIndex = Array.IndexOf(buses, bus);
                            if (busIndex == 1)
                                throw new IOException("模拟端口故障");
                            accept(0, busIndex + 1);
                        });
                }
                catch (IOException ex)
                {
                    failure = ex;
                }

                Check(failure != null, "aggregate IOException was not thrown");
                Check(failure.Message.IndexOf("COM2", StringComparison.Ordinal) >= 0,
                    "aggregate error should name the failed port");
                Check(samples == 2, "healthy ports should still deliver their samples");
                Check(statuses.Any(s => s.StartsWith("1|已中断", StringComparison.Ordinal)),
                    "failed port should report an interrupted status");
                Check(statuses.Any(s => s.StartsWith("0|正在采集", StringComparison.Ordinal)) &&
                    statuses.Any(s => s.StartsWith("2|正在采集", StringComparison.Ordinal)),
                    "healthy ports should report collecting status");
            });

            Test("polling cancellation ends without a fault exception", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                using (var cts = new CancellationTokenSource())
                using (var accepted = new CountdownEvent(buses.Length))
                {
                    var canceller = new Thread(delegate()
                    {
                        accepted.Wait(5000);
                        cts.Cancel();
                    });
                    canceller.IsBackground = true;
                    canceller.Start();
                    int samples = 0;
                    DualPortPolling.Run(buses,
                        delegate(int busIndex, int channelIndex, double seconds, double value)
                        {
                            Interlocked.Increment(ref samples);
                        },
                        delegate(int busIndex, string message) { },
                        cts.Token,
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            accept(0, 42.0);
                            accepted.Signal();
                            token.WaitHandle.WaitOne(5000);
                        });
                    canceller.Join(5000);
                    Check(samples == 2, "both ports should deliver one sample before cancellation");
                }
            });
        }

        private static void TestPollingValidation()
        {
            Action<CaptureOptions, Action<int, double>, CancellationToken> neverAccept =
                delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                {
                    throw new InvalidOperationException("validation should fail before polling");
                };

            Test("polling rejects duplicate COM ports", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                buses[1].Port = buses[0].Port;
                Expect<ArgumentException>(delegate
                {
                    DualPortPolling.Run(buses, delegate(int b, int c, double t, double v) { },
                        delegate(int b, string s) { }, CancellationToken.None, neverAccept);
                }, "duplicate COM ports should be rejected");
            });

            Test("polling rejects duplicate channel names", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                buses[1].Channels[0].Name = buses[0].Channels[0].Name;
                Expect<ArgumentException>(delegate
                {
                    DualPortPolling.Run(buses, delegate(int b, int c, double t, double v) { },
                        delegate(int b, string s) { }, CancellationToken.None, neverAccept);
                }, "duplicate channel names should be rejected");
            });

            Test("polling rejects more than three ports", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1, 1, 1);
                Expect<ArgumentException>(delegate
                {
                    DualPortPolling.Run(buses, delegate(int b, int c, double t, double v) { },
                        delegate(int b, string s) { }, CancellationToken.None, neverAccept);
                }, "four ports should be rejected");
            });

            Test("polling rejects an empty channel list", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                buses[1].Channels = new RtuChannel[0];
                Expect<ArgumentException>(delegate
                {
                    DualPortPolling.Run(buses, delegate(int b, int c, double t, double v) { },
                        delegate(int b, string s) { }, CancellationToken.None, neverAccept);
                }, "a port without channels should be rejected");
            });
        }

        private static void TestRecordLiveInjected()
        {
            Test("RecordLive writes disk-first sparse CSV with flattened indices", delegate
            {
                CaptureOptions[] buses = MakeBuses(2, 1, 2);
                string path = Path.Combine(tempRoot, "live.csv");
                var readings = new List<double[]>();
                var statusBuses = new List<int>();
                int callbacks = 0;
                int[] offsets = { 0, 2, 3 };

                CaptureDialog.RecordLive(buses, path, CancellationToken.None,
                    delegate(int index, double seconds, double value)
                    {
                        callbacks++;
                        int dataLines = CountDataLines(ReadShared(path));
                        Check(dataLines >= callbacks, "reading reached the callback before reaching disk");
                        readings.Add(new double[] { index, seconds, value });
                    },
                    delegate(int busIndex, string message) { statusBuses.Add(busIndex); },
                    delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                    {
                        int busIndex = Array.IndexOf(buses, bus);
                        for (int channel = 0; channel < bus.Channels.Length; channel++)
                        {
                            token.ThrowIfCancellationRequested();
                            accept(channel, 100 + 10 * busIndex + channel);
                        }
                    });

                Check(callbacks == 5, "expected five flattened samples, got " + callbacks);
                Check(readings.Count == 5, "expected five callbacks");
                for (int i = 1; i < readings.Count; i++)
                    Check(readings[i][1] >= readings[i - 1][1], "live timestamps must be non-decreasing");
                for (int bus = 0; bus < buses.Length; bus++)
                {
                    Check(statusBuses.Contains(bus), "missing live status for bus " + bus);
                    for (int channel = 0; channel < buses[bus].Channels.Length; channel++)
                    {
                        int expectedIndex = offsets[bus] + channel;
                        double expectedValue = 100 + 10 * bus + channel;
                        bool found = false;
                        foreach (double[] reading in readings)
                        {
                            if (reading[0] == expectedIndex && reading[2] == expectedValue)
                            {
                                found = true;
                                break;
                            }
                        }
                        Check(found, "flattened index/value mismatch for bus " + bus + " channel " + channel);
                    }
                }

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                Check(lines.Length == 6, "CSV should contain one header and five data rows");
                string[] header = lines[0].Split(',');
                Check(header.Length == 6 && header[0] == "time_s", "unexpected CSV header");
                int nonEmpty = 0;
                for (int column = 1; column < header.Length; column++)
                {
                    string name = header[column].Trim('"');
                    Check(name.Length > 0, "CSV channel name is empty");
                }
                for (int line = 1; line < lines.Length; line++)
                {
                    string[] cells = lines[line].Split(',');
                    Check(cells.Length == 6, "sparse row should keep the full column count");
                    nonEmpty = 0;
                    for (int column = 1; column < cells.Length; column++)
                        if (cells[column].Length > 0)
                            nonEmpty++;
                    Check(nonEmpty == 1, "each raw CSV row must contain exactly one channel value");
                    double parsed;
                    Check(Double.TryParse(cells[0], NumberStyles.Float, Inv, out parsed),
                        "CSV time is not a finite number");
                }

                CaptureOptions[] loaded = DualPortProfile.Load(path + ".settings.txt");
                CheckProfileEqual(buses, loaded);
            });

            Test("RecordLive settings are already safe while polling runs", delegate
            {
                CaptureOptions[] buses = MakeBuses(1);
                string path = Path.Combine(tempRoot, "live_settings.csv");
                CaptureDialog.RecordLive(buses, path, CancellationToken.None,
                    delegate(int index, double seconds, double value) { },
                    delegate(int busIndex, string message) { },
                    delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                    {
                        Check(File.Exists(path + ".settings.txt"),
                            "settings file should exist before the first hardware sample is handled");
                        Check(DualPortProfile.Load(path + ".settings.txt").Length == 1,
                            "settings file should be readable during capture");
                        accept(0, 1.0);
                    });
            });
        }

        private static void TestRecordLiveCancellation()
        {
            Test("RecordLive cancellation keeps a readable partial file", delegate
            {
                CaptureOptions[] buses = MakeBuses(1);
                string path = Path.Combine(tempRoot, "live_cancel.csv");
                using (var cts = new CancellationTokenSource())
                using (var started = new ManualResetEvent(false))
                {
                    var canceller = new Thread(delegate()
                    {
                        started.WaitOne(5000);
                        Thread.Sleep(100);
                        cts.Cancel();
                    });
                    canceller.IsBackground = true;
                    canceller.Start();
                    int readings = 0;
                    CaptureDialog.RecordLive(buses, path, cts.Token,
                        delegate(int index, double seconds, double value)
                        {
                            Interlocked.Increment(ref readings);
                        },
                        delegate(int busIndex, string message) { },
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            accept(0, 1.5);
                            started.Set();
                            token.WaitHandle.WaitOne(5000);
                        });
                    canceller.Join(5000);
                    Check(readings == 1, "one sample should be archived before cancellation");
                    string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                    Check(lines.Length == 2, "cancelled capture should leave a readable header and one row");
                    Check(File.Exists(path + ".settings.txt"), "settings should survive cancellation");
                }
            });
        }

        private static void TestRecordLiveFailures()
        {
            Test("RecordLive refuses existing output files", delegate
            {
                CaptureOptions[] buses = MakeBuses(1);
                string path = Path.Combine(tempRoot, "live_exists.csv");
                File.WriteAllText(path, "original");
                Expect<IOException>(delegate
                {
                    CaptureDialog.RecordLive(buses, path, CancellationToken.None,
                        delegate(int index, double seconds, double value) { },
                        delegate(int busIndex, string message) { },
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            throw new InvalidOperationException("polling must not start");
                        });
                }, "an existing CSV should be refused");
                Check(File.ReadAllText(path) == "original", "existing CSV must not be modified");

                string settingsOnly = Path.Combine(tempRoot, "live_settings_exists.csv");
                File.WriteAllText(settingsOnly + ".settings.txt", "keep");
                Expect<IOException>(delegate
                {
                    CaptureDialog.RecordLive(buses, settingsOnly, CancellationToken.None,
                        delegate(int index, double seconds, double value) { },
                        delegate(int busIndex, string message) { },
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            throw new InvalidOperationException("polling must not start");
                        });
                }, "an existing settings file should be refused");
                Check(!File.Exists(settingsOnly), "header-only CSV should be removed when settings cannot be created");
                Check(File.ReadAllText(settingsOnly + ".settings.txt") == "keep",
                    "existing settings must not be modified");
            });

            Test("RecordLive removes an empty run when every port fails to open", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                string path = Path.Combine(tempRoot, "live_open_failure.csv");
                IOException failure = null;
                try
                {
                    CaptureDialog.RecordLive(buses, path, CancellationToken.None,
                        delegate(int index, double seconds, double value) { },
                        delegate(int busIndex, string message) { },
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            throw new IOException("模拟打开失败");
                        });
                }
                catch (IOException ex)
                {
                    failure = ex;
                }
                Check(failure != null, "open failures should propagate");
                Check(!File.Exists(path), "header-only CSV should be removed after a total open failure");
                Check(!File.Exists(path + ".settings.txt"), "settings should be removed after a total open failure");
            });

            Test("RecordLive propagates an independent port fault", delegate
            {
                CaptureOptions[] buses = MakeBuses(1, 1);
                string path = Path.Combine(tempRoot, "live_fault.csv");
                IOException failure = null;
                try
                {
                    CaptureDialog.RecordLive(buses, path, CancellationToken.None,
                        delegate(int index, double seconds, double value) { },
                        delegate(int busIndex, string message) { },
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            int busIndex = Array.IndexOf(buses, bus);
                            if (busIndex == 0)
                                throw new IOException("模拟端口故障");
                            accept(0, 7.0);
                        });
                }
                catch (IOException ex)
                {
                    failure = ex;
                }
                Check(failure != null, "RecordLive should propagate the polling IOException");
                Check(failure.Message.IndexOf("COM1", StringComparison.Ordinal) >= 0,
                    "propagated error should name the failed port");
                Check(File.Exists(path), "partial raw CSV should remain after a port fault");
                Check(File.ReadAllLines(path, Encoding.UTF8)[0].StartsWith("time_s,", StringComparison.Ordinal),
                    "partial CSV should still have a valid header");
                Check(File.Exists(path + ".settings.txt"), "settings should remain after a port fault");
            });

            Test("RecordLive propagates a callback failure", delegate
            {
                CaptureOptions[] buses = MakeBuses(1);
                string path = Path.Combine(tempRoot, "live_callback.csv");
                bool thrown = false;
                try
                {
                    CaptureDialog.RecordLive(buses, path, CancellationToken.None,
                        delegate(int index, double seconds, double value)
                        {
                            throw new InvalidOperationException("模拟回调故障");
                        },
                        delegate(int busIndex, string message) { },
                        delegate(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
                        {
                            accept(0, 2.0);
                        });
                }
                catch (InvalidOperationException ex)
                {
                    thrown = ex.Message.IndexOf("模拟回调故障", StringComparison.Ordinal) >= 0;
                }
                Check(thrown, "callback exceptions should propagate unchanged");
                Check(File.ReadAllLines(path, Encoding.UTF8).Length >= 2,
                    "the archived sample should remain after a callback failure");
            });
        }

        private static void CheckProfileEqual(CaptureOptions[] expected, CaptureOptions[] actual)
        {
            Check(actual != null, "loaded profile is null");
            Check(expected.Length == actual.Length, "port count changed during round trip");
            for (int i = 0; i < expected.Length; i++)
            {
                CaptureOptions e = expected[i], a = actual[i];
                Check(e.Port == a.Port, "port name changed at index " + i);
                Check(e.Baud == a.Baud, "baud changed at index " + i);
                Check(e.Parity == a.Parity, "parity changed at index " + i);
                Check(e.Stop == a.Stop, "stop bits changed at index " + i);
                Check(e.Timeout == a.Timeout, "timeout changed at index " + i);
                Check(e.Period == a.Period, "scan period changed at index " + i);
                Check(e.Channels.Length == a.Channels.Length, "channel count changed at index " + i);
                for (int c = 0; c < e.Channels.Length; c++)
                {
                    RtuChannel ec = e.Channels[c], ac = a.Channels[c];
                    Check(ec.Name == ac.Name, "channel name changed at port " + i + " channel " + c);
                    Check(ec.Unit == ac.Unit, "unit changed at port " + i + " channel " + c);
                    Check(ec.Function == ac.Function, "function changed at port " + i + " channel " + c);
                    Check(ec.Address == ac.Address, "address changed at port " + i + " channel " + c);
                    Check(ec.Format == ac.Format, "format changed at port " + i + " channel " + c);
                    Check(ec.Order == ac.Order, "byte order changed at port " + i + " channel " + c);
                    Check(ec.Gain == ac.Gain, "gain changed at port " + i + " channel " + c);
                    Check(ec.Offset == ac.Offset, "offset changed at port " + i + " channel " + c);
                }
            }
        }

        private static string ProfileVersion(string settingsPath)
        {
            var doc = new XmlDocument();
            doc.Load(settingsPath);
            return doc.DocumentElement.GetAttribute("version");
        }

        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        private static int CountDataLines(string text)
        {
            int lines = 0;
            foreach (string line in text.Split('\n'))
                if (line.TrimEnd('\r').Length > 0)
                    lines++;
            return Math.Max(0, lines - 1);
        }
    }
}
