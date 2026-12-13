using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace LinkedCoop.Core
{
    public class LinkMessage
    {
        public const byte Connected = 250;
        public const byte Disconnected = 251;

        public byte Type;
        public byte[] Payload;

        public BinaryReader Read() => new BinaryReader(new MemoryStream(Payload ?? Array.Empty<byte>()));
    }

    /// <summary>
    /// One TCP connection on this PC between the two copies of the game.
    /// Player 1 listens, player 2 connects; both keep trying until the other one is there.
    /// Messages are read on a worker thread and handed to the game's main thread through <see cref="Inbox"/>.
    /// </summary>
    public class Link
    {
        public readonly ConcurrentQueue<LinkMessage> Inbox = new ConcurrentQueue<LinkMessage>();

        private readonly bool isHost;
        private readonly int port;
        private readonly Action<string> log;
        private readonly object sendLock = new object();
        private NetworkStream stream;
        private volatile bool isStopping;

        public bool IsConnected => stream != null;

        public Link(bool isHost, int port, Action<string> log)
        {
            this.isHost = isHost;
            this.port = port;
            this.log = log;
        }

        public void Start()
        {
            var thread = new Thread(Run) { IsBackground = true, Name = "LinkedCoop link" };
            thread.Start();
        }

        public void Stop()
        {
            isStopping = true;
            try { stream?.Close(); } catch { }
        }

        public void Send(byte type, Action<BinaryWriter> write = null)
        {
            NetworkStream target = stream;
            if (target == null)
            {
                return;
            }
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            write?.Invoke(writer);
            writer.Flush();
            byte[] frame = new byte[5 + body.Length];
            BitConverter.GetBytes((int)body.Length).CopyTo(frame, 0);
            frame[4] = type;
            Buffer.BlockCopy(body.GetBuffer(), 0, frame, 5, (int)body.Length);
            try
            {
                lock (sendLock)
                {
                    target.Write(frame, 0, frame.Length);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is SocketException)
            {
                // The reader thread notices the same failure and reports the disconnect.
            }
        }

        private void Run()
        {
            TcpListener listener = null;
            while (!isStopping)
            {
                TcpClient client = null;
                try
                {
                    if (isHost)
                    {
                        if (listener == null)
                        {
                            listener = new TcpListener(IPAddress.Loopback, port);
                            listener.Start();
                            log($"Waiting for player 2 on port {port}.");
                        }
                        client = listener.AcceptTcpClient();
                    }
                    else
                    {
                        client = new TcpClient();
                        client.Connect(IPAddress.Loopback, port);
                    }
                    client.NoDelay = true;
                    stream = client.GetStream();
                    Inbox.Enqueue(new LinkMessage { Type = LinkMessage.Connected });
                    ReadLoop(stream);
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
                {
                    // Not there yet, or gone: try again below.
                }
                catch (Exception ex)
                {
                    log("Link error: " + ex);
                }
                finally
                {
                    if (stream != null)
                    {
                        stream = null;
                        Inbox.Enqueue(new LinkMessage { Type = LinkMessage.Disconnected });
                    }
                    try { client?.Close(); } catch { }
                }
                if (!isStopping)
                {
                    Thread.Sleep(500);
                }
            }
            try { listener?.Stop(); } catch { }
        }

        private void ReadLoop(NetworkStream source)
        {
            byte[] header = new byte[5];
            while (!isStopping)
            {
                ReadExactly(source, header, 5);
                int length = BitConverter.ToInt32(header, 0);
                if (length < 0 || length > 64 * 1024 * 1024)
                {
                    throw new IOException("Bad frame length " + length);
                }
                byte[] payload = new byte[length];
                ReadExactly(source, payload, length);
                Inbox.Enqueue(new LinkMessage { Type = header[4], Payload = payload });
            }
        }

        private static void ReadExactly(Stream source, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = source.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new IOException("The other copy closed the link.");
                }
                offset += read;
            }
        }
    }
}
