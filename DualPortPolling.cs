using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WecStudio
{
    internal static class DualPortPolling
    {
        private const int QueueCapacity = 4096;

        private struct Notice
        {
            public int Bus;
            public int Channel;
            public double Seconds;
            public double Value;
            public string Status;
        }

        internal static void Run(CaptureOptions[] buses, Action<int, int, double, double> onSample,
            Action<int, string> onPortStatus, CancellationToken token)
        {
            Run(buses, onSample, onPortStatus, token, PollPort);
        }

        internal static void Run(CaptureOptions[] buses, Action<int, int, double, double> onSample,
            Action<int, string> onPortStatus, CancellationToken token,
            Action<CaptureOptions, Action<int, double>, CancellationToken> poll)
        {
            if (buses == null || buses.Length < 1 || buses.Length > 3)
                throw new ArgumentException("请选择一个至三个独立串口。");
            if (onSample == null || onPortStatus == null || poll == null)
                throw new ArgumentNullException("采集回调不能为空。");
            var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int busIndex = 0; busIndex < buses.Length; busIndex++)
            {
                CaptureOptions bus = buses[busIndex];
                if (bus == null || String.IsNullOrWhiteSpace(bus.Port) ||
                    !ports.Add(bus.Port.Trim()))
                    throw new ArgumentException("每个启用的串口需要不同的 COM 号。");
                if (bus.Channels == null || bus.Channels.Length == 0)
                    throw new ArgumentException("每个启用的串口至少需要一个通道。");
                foreach (RtuChannel channel in bus.Channels)
                {
                    if (channel == null || String.IsNullOrWhiteSpace(channel.Name))
                        throw new ArgumentException("通道名称不能为空。");
                    if (!names.Add(channel.Name))
                        throw new ArgumentException("通道名称必须在本次采集中唯一。");
                }
            }

            if (token.IsCancellationRequested)
                return;

            var clock = Stopwatch.StartNew();
            var timestampLock = new object();
            var failures = new string[buses.Length];
            var workers = new List<Task>();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var queue = new BlockingCollection<Notice>(QueueCapacity))
            {
                int remainingWorkers = buses.Length;
                try
                {
                    for (int bus = 0; bus < buses.Length; bus++)
                    {
                        int index = bus;
                        workers.Add(Task.Factory.StartNew(delegate
                        {
                            bool firstResponse = true;
                            try
                            {
                                if (stop.IsCancellationRequested)
                                    return;
                                Send(queue, new Notice { Bus = index, Status = "正在连接" }, stop);
                                poll(buses[index], delegate(int channel, double value)
                                {
                                    // The common clock is sampled at acceptance of a validated response.
                                    // Disk I/O, chart updates and user callbacks never hold this short lock.
                                    lock (timestampLock)
                                    {
                                        var item = new Notice { Bus = index, Channel = channel, Seconds = clock.Elapsed.TotalSeconds, Value = value };
                                        Send(queue, item, stop);
                                    }
                                    if (firstResponse)
                                    {
                                        firstResponse = false;
                                        Send(queue, new Notice { Bus = index, Status = "正在采集" }, stop);
                                    }
                                }, stop.Token);
                            }
                            catch (OperationCanceledException ex)
                            {
                                if (!stop.IsCancellationRequested)
                                {
                                    failures[index] = buses[index].Port + "：" + ex.Message;
                                    queue.TryAdd(new Notice { Bus = index, Status = "已中断：" + ex.Message });
                                }
                            }
                            catch (Exception ex)
                            {
                                failures[index] = buses[index].Port + "：" + ex.Message;
                                // If the queue itself overflowed, the final exception still names the lost port.
                                queue.TryAdd(new Notice { Bus = index, Status = "已中断：" + ex.Message });
                            }
                            finally
                            {
                                if (Interlocked.Decrement(ref remainingWorkers) == 0)
                                    queue.CompleteAdding();
                            }
                        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
                    }

                    foreach (Notice item in queue.GetConsumingEnumerable())
                    {
                        if (item.Status == null)
                            onSample(item.Bus, item.Channel, item.Seconds, item.Value);
                        else
                            onPortStatus(item.Bus, item.Status);
                    }
                }
                finally
                {
                    // In particular, any disk error in onSample must stop the producers before disposing the queue.
                    stop.Cancel();
                    Task.WaitAll(workers.ToArray());
                }
            }

            var errors = failures.Where(s => s != null).ToArray();
            if (errors.Length > 0)
                throw new IOException(String.Join("；", errors));
        }

        private static void Send(BlockingCollection<Notice> queue, Notice notice, CancellationTokenSource stop)
        {
            if (queue.TryAdd(notice))
                return;
            stop.Cancel();
            throw new IOException("数据缓存已满，已停止采集以保留已记录的数据。");
        }

        private static void PollPort(CaptureOptions bus, Action<int, double> accept, CancellationToken token)
        {
            using (var port = new SerialPort(bus.Port, bus.Baud, bus.Parity, 8, bus.Stop))
            {
                port.Handshake = Handshake.None;
                port.WriteTimeout = bus.Timeout;
                port.Open();
                port.DiscardInBuffer();

                int bits = 1 + 8 + (bus.Parity == Parity.None ? 0 : 1) + (bus.Stop == StopBits.Two ? 2 : 1);
                int gapMs = bus.Baud > 19200 ? 2 : (int)Math.Ceiling(3500.0 * bits / bus.Baud);
                var cycle = new Stopwatch();
                while (!token.IsCancellationRequested)
                {
                    cycle.Restart();
                    for (int channel = 0; channel < bus.Channels.Length; channel++)
                    {
                        if (token.WaitHandle.WaitOne(gapMs))
                            return;
                        double value;
                        try
                        {
                            value = RtuReader.Read(port, bus.Channels[channel], bus.Timeout, token);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            throw new IOException(bus.Channels[channel].Name + "：" + ex.Message, ex);
                        }
                        accept(channel, value);
                    }

                    long waitMs = bus.Period - cycle.ElapsedMilliseconds;
                    if (waitMs > 0 && token.WaitHandle.WaitOne((int)waitMs))
                        return;
                }
            }
        }
    }
}