using System;
using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public sealed class ChunkedAudioStreamingTests
    {
        private static readonly AudioStreamFormat Stereo16 = new(44100, 2, 16);
        private static readonly AudioStreamFormat Mono8 = new(22050, 1, 8);

        private sealed class CountingSource(byte[] pcm, AudioStreamFormat format) : IAudioPcmChunkSource, IDisposable
        {
            private readonly ArrayPcmChunkSource _inner = new(pcm, format);
            public int Reads;
            public int MaxRequestedFrames;
            public long MaxFrameOffset;
            public bool Disposed;

            public AudioStreamFormat Format => _inner.Format;
            public long FrameCount => _inner.FrameCount;

            public int ReadPcm(long frameOffset, Span<byte> destination)
            {
                Reads++;
                MaxFrameOffset = Math.Max(MaxFrameOffset, frameOffset);
                MaxRequestedFrames = Math.Max(MaxRequestedFrames, destination.Length / Format.FrameBytes);
                return _inner.ReadPcm(frameOffset, destination);
            }

            public void Dispose() => Disposed = true;
        }

        private static byte[] Pattern(int frames, int frameBytes)
        {
            var pcm = new byte[frames * frameBytes];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (byte)((i * 31 + 7) & 0xFF);
            return pcm;
        }

        private static byte[] ReadAll(ChunkedAudioStreamBuffer buffer, int chunkFrames)
        {
            byte[] result = Array.Empty<byte>();
            var chunk = new byte[chunkFrames * buffer.Format.FrameBytes];
            int read;
            while ((read = buffer.ReadPcmFrames(chunk)) > 0)
            {
                var before = result.Length;
                Array.Resize(ref result, before + read * buffer.Format.FrameBytes);
                Array.Copy(chunk, 0, result, before, read * buffer.Format.FrameBytes);
            }
            return result;
        }

        [Fact]
        public void StreamsChunksInOrderWithoutMaterializingWholeTrack()
        {
            var pcm = Pattern(10000, Stereo16.FrameBytes);
            var source = new CountingSource(pcm, Stereo16);
            var options = new AudioStreamingOptions(ChunkFrames: 256, RingBytes: 1024, ShortClipByteThreshold: 1024);
            using var buffer = new ChunkedAudioStreamBuffer(source, options);
            var streamed = ReadAll(buffer, 256);
            Assert.Equal(pcm, streamed);
            Assert.True(source.Reads > 1);
            Assert.True(source.MaxRequestedFrames <= buffer.CapacityFrames);
            Assert.True(buffer.MaxBufferedBytes <= Math.Max(1024, 256 * Stereo16.FrameBytes));
            Assert.Equal(10000, buffer.PositionFrames);
            Assert.True(buffer.IsAtEnd);
            Assert.Equal(0, buffer.RemainingFrames);
        }

        [Fact]
        public void BoundedRamUsageForMultiMinuteTrack()
        {
            int frames = 44100 * 60 * 3;
            var stub = new LongStubSource(frames);
            var options = new AudioStreamingOptions(ChunkFrames: 4096, RingBytes: 1 << 18, ShortClipByteThreshold: 4L * 1024 * 1024);
            using var buffer = new ChunkedAudioStreamBuffer(stub, options);
            Assert.False(buffer.IsShortClip);
            Assert.Equal(frames, buffer.FrameCount);
            Assert.True(buffer.MaxBufferedBytes <= (1 << 18));
            Assert.True(buffer.TotalBytes > buffer.MaxBufferedBytes * 100);
            var dest = new byte[4096 * Stereo16.FrameBytes];
            int total = 0;
            for (int i = 0; i < 20; i++) total += buffer.ReadPcmFrames(dest);
            Assert.Equal(4096 * 20, total);
            Assert.Equal(4096 * 20, buffer.PositionFrames);
            Assert.Equal(2, stub.Reads);
        }

        private sealed class LongStubSource(int frameCount) : IAudioPcmChunkSource
        {
            public int Reads;
            public AudioStreamFormat Format => Stereo16;
            public long FrameCount => frameCount;
            public int ReadPcm(long frameOffset, Span<byte> destination)
            {
                Reads++;
                if (frameOffset < 0 || frameOffset >= FrameCount || destination.Length == 0) return 0;
                int frames = (int)Math.Min(destination.Length / Format.FrameBytes, FrameCount - frameOffset);
                for (int i = 0; i < frames * Format.FrameBytes; i++)
                    destination[i] = (byte)((frameOffset * Format.FrameBytes + i) & 0xFF);
                return frames;
            }
        }

        [Fact]
        public void EndOfStreamCompletionAndRepeatedReadsStayAtEnd()
        {
            var pcm = Pattern(300, Stereo16.FrameBytes);
            using var buffer = new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(ChunkFrames: 64, RingBytes: 256));
            var all = ReadAll(buffer, 64);
            Assert.Equal(pcm, all);
            Assert.True(buffer.IsAtEnd);
            Assert.Equal(0, buffer.ReadPcmFrames(new byte[64 * Stereo16.FrameBytes]));
            Assert.Equal(300, buffer.PositionFrames);
        }

        [Fact]
        public void LoopingWrapsAndCounts()
        {
            var pcm = Pattern(200, Stereo16.FrameBytes);
            using var buffer = new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(ChunkFrames: 64, RingBytes: 256)) { Loop = true };
            var dest = new byte[250 * Stereo16.FrameBytes];
            int read = buffer.ReadPcmFrames(dest);
            Assert.Equal(250, read);
            Assert.Equal(pcm.AsSpan(0, 200 * Stereo16.FrameBytes).ToArray(), dest.AsSpan(0, 200 * Stereo16.FrameBytes).ToArray());
            Assert.Equal(pcm.AsSpan(0, 50 * Stereo16.FrameBytes).ToArray(), dest.AsSpan(200 * Stereo16.FrameBytes, 50 * Stereo16.FrameBytes).ToArray());
            Assert.Equal(1, buffer.LoopCount);
            Assert.Equal(50, buffer.PositionFrames);
            Assert.False(buffer.IsAtEnd);
        }

        [Fact]
        public void SeekAndResetRepositionCursor()
        {
            var pcm = Pattern(1000, Stereo16.FrameBytes);
            using var buffer = new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(ChunkFrames: 128, RingBytes: 512));
            buffer.SeekFrame(500);
            Assert.Equal(500, buffer.PositionFrames);
            var dest = new byte[128 * Stereo16.FrameBytes];
            Assert.Equal(128, buffer.ReadPcmFrames(dest));
            Assert.Equal(pcm.AsSpan(500 * Stereo16.FrameBytes, 128 * Stereo16.FrameBytes).ToArray(), dest);
            buffer.SeekSeconds(0.01);
            Assert.Equal(441, buffer.PositionFrames);
            buffer.Reset();
            Assert.Equal(0, buffer.PositionFrames);
            Assert.Equal(128, buffer.ReadPcmFrames(dest));
            Assert.Equal(pcm.AsSpan(0, 128 * Stereo16.FrameBytes).ToArray(), dest);
            buffer.SeekFrame(-10);
            Assert.Equal(0, buffer.PositionFrames);
            buffer.SeekFrame(long.MaxValue);
            Assert.Equal(1000, buffer.PositionFrames);
            Assert.True(buffer.IsAtEnd);
        }

        [Fact]
        public void ShortClipPassthroughIsIdenticalAndMarkedShort()
        {
            var pcm = Pattern(100, Mono8.FrameBytes);
            var options = new AudioStreamingOptions(ChunkFrames: 32, RingBytes: 64, ShortClipByteThreshold: 4L * 1024 * 1024);
            var service = new AudioStreamingService(_ => new ArrayPcmChunkSource(pcm, Mono8));
            using var buffer = service.Open(new ArrayPcmChunkSource(pcm, Mono8), options);
            Assert.True(buffer.IsShortClip);
            Assert.False(options.RequiresStreaming(pcm.Length));
            Assert.Equal(pcm, ReadAll(buffer, 32));
        }

        [Fact]
        public void LongSourceRequiresStreaming()
        {
            var pcm = Pattern(5000, Stereo16.FrameBytes);
            var options = new AudioStreamingOptions(ChunkFrames: 256, RingBytes: 1024, ShortClipByteThreshold: 1024);
            var service = AudioStreamingService.Shared;
            Assert.True(options.RequiresStreaming(pcm.Length));
            using var buffer = service.Open(new ArrayPcmChunkSource(pcm, Stereo16), options);
            Assert.False(buffer.IsShortClip);
        }

        [Fact]
        public void InvalidConfigurationIsRejected()
        {
            var pcm = Pattern(10, Stereo16.FrameBytes);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(ChunkFrames: 0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(RingBytes: 0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(ShortClipByteThreshold: -1)));
            Assert.Throws<ArgumentException>(() => new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, new AudioStreamFormat(0, 2, 16))));
            Assert.Throws<ArgumentNullException>(() => new ChunkedAudioStreamBuffer(null!));
        }

        [Fact]
        public void PrefetchReportsBufferedWindowWithinBound()
        {
            var pcm = Pattern(5000, Stereo16.FrameBytes);
            using var buffer = new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(pcm, Stereo16), new AudioStreamingOptions(ChunkFrames: 256, RingBytes: 1024));
            int buffered = buffer.PrefetchWindow();
            Assert.True(buffered > 0);
            Assert.True(buffer.BufferedBytes <= buffer.MaxBufferedBytes);
            Assert.Equal(buffered, buffer.BufferedFrames);
        }

        [Fact]
        public void DisposeDisposesUnderlyingSourceOnce()
        {
            var source = new CountingSource(Pattern(10, Stereo16.FrameBytes), Stereo16);
            var buffer = new ChunkedAudioStreamBuffer(source);
            buffer.Dispose();
            buffer.Dispose();
            Assert.True(source.Disposed);
            Assert.Throws<ObjectDisposedException>(() => buffer.ReadPcmFrames(new byte[4]));
        }

        [Fact]
        public void StreamingServiceTryOpenHonorsLoopAndMissingPaths()
        {
            var pcm = Pattern(100, Stereo16.FrameBytes);
            var service = new AudioStreamingService(path => path == "music/track.wav" ? new ArrayPcmChunkSource(pcm, Stereo16) : null);
            Assert.True(service.TryOpen("music/track.wav", true, out var buffer));
            Assert.NotNull(buffer);
            Assert.True(buffer!.Loop);
            buffer.Dispose();
            Assert.False(service.TryOpen("missing.wav", false, out var missing));
            Assert.Null(missing);
            Assert.False(service.TryOpen(null, false, out _));
            Assert.False(service.TryOpen("   ", false, out _));
            var noOpener = new AudioStreamingService();
            Assert.False(noOpener.TryOpen("music/track.wav", false, out _));
        }

        [Fact]
        public void EmptySourceEndsImmediately()
        {
            using var buffer = new ChunkedAudioStreamBuffer(new ArrayPcmChunkSource(Array.Empty<byte>(), Stereo16));
            Assert.Equal(0, buffer.FrameCount);
            Assert.True(buffer.IsAtEnd);
            Assert.Equal(0, buffer.ReadPcmFrames(new byte[16]));
            Assert.Equal(0, buffer.PrefetchWindow());
        }

        [Fact]
        public void PlaybackDrainTrackerWaitsForBufferDrainAndSubtractsQueuedFrames()
        {
            var format = new AudioStreamFormat(48000, 2, 16);
            var tracker = new ChunkedPlaybackDrainTracker(96000);
            Assert.Equal(96000, tracker.QueuedFrames(0));
            Assert.False(tracker.HasDrained(sourceAtEnd: true, loop: false, framesAvailable: 48000, playing: true));
            Assert.Equal(1.0, tracker.PlayedPositionSeconds(96000, format, framesAvailable: 48000), 4);
            Assert.True(tracker.HasDrained(sourceAtEnd: true, loop: false, framesAvailable: 96000, playing: true));
            Assert.False(tracker.HasDrained(sourceAtEnd: true, loop: true, framesAvailable: 96000, playing: true));
            Assert.True(tracker.HasDrained(sourceAtEnd: true, loop: false, framesAvailable: 1000, playing: false));
            Assert.Equal(2.0, tracker.PlayedPositionSeconds(96000, format, framesAvailable: 96000), 4);
        }

        [Fact]
        public void Invalid_format_source_throws_on_buffer_construction()
        {
            var source = new InvalidFormatChunkSource();
            Assert.Throws<ArgumentException>(() =>
            {
                try
                {
                    _ = new ChunkedAudioStreamBuffer(source);
                }
                catch
                {
                    source.Dispose();
                    throw;
                }
            });
            Assert.True(source.Disposed);
        }

        private sealed class InvalidFormatChunkSource : IAudioPcmChunkSource, IDisposable
        {
            public bool Disposed { get; private set; }
            public AudioStreamFormat Format => new(0, 0, 0);
            public long FrameCount => 0;
            public int ReadPcm(long startFrame, Span<byte> destination) => 0;
            public void Dispose() => Disposed = true;
        }
    }
}
