using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AvaTrack.Core.Tracking;

namespace AvaTrack.Tracking.IFacialMocap
{
    /// <summary>
    /// Thread-safe UDP receiver for iFacialMocap (default port 49983).
    /// Receives packets on a background thread and swaps double-buffered UnifiedFaceFrame snapshots.
    /// </summary>
    public sealed class IFacialMocapUdpSource : IFaceTrackingSource
    {
        public const int DefaultPort = 49983;
        private const string WakeHandshakePayload = "iFacialMocap_sahuasouryya92108";

        private readonly int _port;
        private readonly object _swapLock = new object();
        private readonly UnifiedFaceFrame _writeBuffer = new UnifiedFaceFrame();
        private readonly UnifiedFaceFrame _readBuffer = new UnifiedFaceFrame();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private UdpClient _udpClient;
        private Thread _receiveThread;
        private volatile bool _isRunning;
        private bool _hasNewFrame;
        private double _lastPacketClockSeconds = -999.0;

        public string SourceId => "iFacialMocap-UDP";
        public int Port => _port;
        public bool IsRunning => _isRunning;
        public bool IsReceivingData => _isRunning && (_clock.Elapsed.TotalSeconds - _lastPacketClockSeconds) < 0.5;
        public double LastPacketAgeSeconds => _clock.Elapsed.TotalSeconds - _lastPacketClockSeconds;

        public IFacialMocapUdpSource(int port = DefaultPort)
        {
            _port = port;
        }

        public void StartSource()
        {
            if (_isRunning)
            {
                return;
            }

            _udpClient = new UdpClient(_port);
            _udpClient.Client.ReceiveTimeout = 250;
            _isRunning = true;

            _receiveThread = new Thread(ReceiveLoop)
            {
                IsBackground = true,
                Name = $"AvaTrack-iFacialMocap-UDP-{_port}"
            };
            _receiveThread.Start();
        }

        public void StopSource()
        {
            _isRunning = false;

            try
            {
                _udpClient?.Close();
                _udpClient?.Dispose();
            }
            catch
            {
                // Ignore socket shutdown race on exit.
            }
            finally
            {
                _udpClient = null;
            }

            if (_receiveThread != null && _receiveThread.IsAlive)
            {
                _receiveThread.Join(300);
            }
            _receiveThread = null;
        }

        public bool SendWakePacket(string iPhoneIpAddress)
        {
            if (string.IsNullOrWhiteSpace(iPhoneIpAddress) || !IPAddress.TryParse(iPhoneIpAddress.Trim(), out IPAddress ip))
            {
                return false;
            }

            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(WakeHandshakePayload);
                using var sender = new UdpClient();
                sender.Send(bytes, bytes.Length, new IPEndPoint(ip, _port));
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool TryReadLatestFaceFrame(UnifiedFaceFrame destination)
        {
            if (destination == null)
            {
                return false;
            }

            lock (_swapLock)
            {
                if (!_hasNewFrame && !_readBuffer.IsValid)
                {
                    return false;
                }

                Array.Copy(_readBuffer.Blendshapes, destination.Blendshapes, destination.Blendshapes.Length);
                destination.HeadRotation = _readBuffer.HeadRotation;
                destination.HeadPosition = _readBuffer.HeadPosition;
                destination.LeftEyeRotation = _readBuffer.LeftEyeRotation;
                destination.RightEyeRotation = _readBuffer.RightEyeRotation;
                destination.TimestampSeconds = _readBuffer.TimestampSeconds;
                destination.Confidence = _readBuffer.Confidence;
                destination.IsValid = _readBuffer.IsValid;
                _hasNewFrame = false;
                return destination.IsValid;
            }
        }

        public static string GetLocalIPv4Address()
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
                socket.Connect("8.8.8.8", 65530);
                if (socket.LocalEndPoint is IPEndPoint endPoint)
                {
                    return endPoint.Address.ToString();
                }
            }
            catch
            {
                // Fallback to DNS host lookup below.
            }

            try
            {
                foreach (IPAddress ip in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                    {
                        return ip.ToString();
                    }
                }
            }
            catch
            {
                // Ignore DNS failures in offline sandbox environments.
            }

            return "127.0.0.1";
        }

        private void ReceiveLoop()
        {
            var remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
            while (_isRunning)
            {
                try
                {
                    UdpClient client = _udpClient;
                    if (client == null)
                    {
                        break;
                    }

                    byte[] data = client.Receive(ref remoteEndPoint);
                    if (data == null || data.Length == 0)
                    {
                        continue;
                    }

                    string payload = Encoding.UTF8.GetString(data);
                    double now = _clock.Elapsed.TotalSeconds;

                    if (IFacialMocapParser.TryParsePacket(payload, _writeBuffer, now))
                    {
                        lock (_swapLock)
                        {
                            Array.Copy(_writeBuffer.Blendshapes, _readBuffer.Blendshapes, _writeBuffer.Blendshapes.Length);
                            _readBuffer.HeadRotation = _writeBuffer.HeadRotation;
                            _readBuffer.HeadPosition = _writeBuffer.HeadPosition;
                            _readBuffer.LeftEyeRotation = _writeBuffer.LeftEyeRotation;
                            _readBuffer.RightEyeRotation = _writeBuffer.RightEyeRotation;
                            _readBuffer.TimestampSeconds = _writeBuffer.TimestampSeconds;
                            _readBuffer.Confidence = _writeBuffer.Confidence;
                            _readBuffer.IsValid = true;
                            _lastPacketClockSeconds = now;
                            _hasNewFrame = true;
                        }
                    }
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                {
                    // Normal poll timeout so _isRunning can be checked cleanly.
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    if (!_isRunning)
                    {
                        break;
                    }
                }
            }
        }

        public void Dispose()
        {
            StopSource();
        }
    }
}
