using System;
using System.Threading;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public class PrefetchingBinkVideoSessionTests
    {
        private static readonly BinkVideoInfo Info = new(
            Width: 2, Height: 2, FrameCount: 5, CurrentFrame: 0, FpsNum: 30, FpsDen: 1, HasAlpha: false,
            AudioTrackCount: 1, ActiveAudioTrack: 0, AudioSampleRate: 48000, AudioChannels: 2,
            AudioBitsPerSample: 16, AudioMaxPacketSize: 8);

        [Fact]
        public void DeliversFramesInOrderThenStaysAtEndUntilSeek()
        {
            var inner = new CountingSession(totalFrames: 5);
            using (var session = new PrefetchingBinkVideoSession(inner))
            {
                var rgba = new byte[Info.RgbaFrameByteCount];
                var pcm = new byte[8];
                for (var i = 1; i <= 5; i++)
                {
                    Assert.True(session.DecodeNextFrame(rgba, pcm, out var pcmBytes));
                    Assert.All(rgba, b => Assert.Equal((byte)i, b));
                    Assert.Equal(4, pcmBytes);
                    Assert.Equal((byte)i, pcm[0]);
                }

                Assert.False(session.DecodeNextFrame(rgba, pcm, out var endPcm));
                Assert.Equal(0, endPcm);
                Assert.False(session.DecodeNextFrame(rgba, pcm, out _));

                session.SeekFrame(0);
                Assert.True(session.DecodeNextFrame(rgba, Span<byte>.Empty, out var mutedPcm));
                Assert.Equal(0, mutedPcm);
                Assert.All(rgba, b => Assert.Equal((byte)1, b));
            }

            Assert.True(inner.Disposed);
        }

        [Fact]
        public void DecodesAheadOfTheCaller()
        {
            var inner = new CountingSession(totalFrames: 100);
            using var session = new PrefetchingBinkVideoSession(inner, depth: 3);

            Assert.True(SpinWait.SpinUntil(() => inner.Decoded == 3, TimeSpan.FromSeconds(10)));
            Thread.Sleep(50);
            Assert.Equal(3, inner.Decoded);

            var rgba = new byte[Info.RgbaFrameByteCount];
            Assert.True(session.DecodeNextFrame(rgba, Span<byte>.Empty, out _));
            Assert.All(rgba, b => Assert.Equal((byte)1, b));
            Assert.True(SpinWait.SpinUntil(() => inner.Decoded == 4, TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public void RethrowsTheDecodeErrorOnEveryCallUntilSeek()
        {
            var inner = new CountingSession(totalFrames: 10, throwAtFrame: 2);
            using var session = new PrefetchingBinkVideoSession(inner);
            var rgba = new byte[Info.RgbaFrameByteCount];

            Assert.True(session.DecodeNextFrame(rgba, Span<byte>.Empty, out _));
            Assert.True(session.DecodeNextFrame(rgba, Span<byte>.Empty, out _));
            var first = Assert.Throws<InvalidOperationException>(() => session.DecodeNextFrame(rgba, Span<byte>.Empty, out _));
            Assert.Equal("simulated decode failure at 2", first.Message);
            Assert.Throws<InvalidOperationException>(() => session.DecodeNextFrame(rgba, Span<byte>.Empty, out _));

            inner.ThrowAtFrame = -1;
            session.SeekFrame(0);
            Assert.True(session.DecodeNextFrame(rgba, Span<byte>.Empty, out _));
        }

        [Fact]
        public void DisposesTheInnerSessionWhenItsInfoFails()
        {
            var inner = new CountingSession(totalFrames: 1, infoFails: true);
            Assert.Throws<InvalidOperationException>(() => new PrefetchingBinkVideoSession(inner));
            Assert.True(inner.Disposed);
        }

        [Fact]
        public void InfoDoesNotWaitForAStalledDecode()
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var inner = new CountingSession(totalFrames: 1) { OnDecode = () => { entered.Set(); release.Wait(); } };
            using var session = new PrefetchingBinkVideoSession(inner);
            var reader = new Thread(() => session.GetInfo()) { IsBackground = true };
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                reader.Start();
                Assert.True(reader.Join(TimeSpan.FromSeconds(10)));
            }
            finally { release.Set(); }
        }

        private sealed class CountingSession(int totalFrames, int throwAtFrame = -1, bool infoFails = false) : IBinkVideoSession
        {
            private int _decoded;

            public int Decoded => Volatile.Read(ref _decoded);

            public int ThrowAtFrame { get; set; } = throwAtFrame;

            public bool Disposed { get; private set; }

            public Action? OnDecode { get; init; }

            public BinkVideoInfo GetInfo() => infoFails ? throw new InvalidOperationException("info failed") : Info;

            public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten)
            {
                pcmBytesWritten = 0;
                OnDecode?.Invoke();
                if (_decoded == ThrowAtFrame)
                    throw new InvalidOperationException($"simulated decode failure at {_decoded}");
                if (_decoded >= totalFrames)
                    return false;

                var value = (byte)(_decoded + 1);
                rgbaBuffer.Fill(value);
                pcmBytesWritten = Math.Min(4, pcmBuffer.Length);
                pcmBuffer[..pcmBytesWritten].Fill(value);
                Volatile.Write(ref _decoded, _decoded + 1);
                return true;
            }

            public void SeekFrame(uint frameIndex) => Volatile.Write(ref _decoded, (int)frameIndex);

            public void Dispose() => Disposed = true;
        }
    }
}
