using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System;
using System.IO;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class SongPreviewPlayer : IDisposable
    {
        private readonly object syncRoot = new();
        private IWavePlayer? outputDevice;
        private WaveStream? audioReader;
        private VolumeSampleProvider? volumeProvider;
        private float volume = 0.8f;

        public event EventHandler? PlaybackStateChanged;
        public event EventHandler<Exception>? PlaybackFailed;

        public string CurrentFilePath { get; private set; } = string.Empty;

        public PlaybackState PlaybackState
        {
            get
            {
                lock (syncRoot)
                    return outputDevice?.PlaybackState ?? PlaybackState.Stopped;
            }
        }

        public TimeSpan CurrentTime
        {
            get
            {
                lock (syncRoot)
                    return audioReader?.CurrentTime ?? TimeSpan.Zero;
            }
        }

        public TimeSpan TotalTime
        {
            get
            {
                lock (syncRoot)
                    return audioReader?.TotalTime ?? TimeSpan.Zero;
            }
        }

        public float Volume
        {
            get => volume;
            set
            {
                lock (syncRoot)
                {
                    volume = Math.Clamp(value, 0f, 1f);
                    if (volumeProvider != null)
                        volumeProvider.Volume = volume;
                }
            }
        }

        public void Toggle(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("The selected preview audio file was not found.", filePath);

            lock (syncRoot)
            {
                filePath = Path.GetFullPath(filePath);
                if (!CurrentFilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase)
                    || outputDevice == null
                    || audioReader == null)
                {
                    Load(filePath);
                    outputDevice!.Play();
                }
                else if (outputDevice.PlaybackState == PlaybackState.Playing)
                {
                    outputDevice.Pause();
                }
                else
                {
                    if (audioReader.Position >= audioReader.Length)
                        audioReader.Position = 0;
                    outputDevice.Play();
                }
            }

            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Stop()
        {
            lock (syncRoot)
            {
                if (outputDevice == null || audioReader == null)
                    return;

                outputDevice.Stop();
                audioReader.Position = 0;
            }

            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SwitchTrackPreservingPosition(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("The selected preview audio file was not found.", filePath);

            lock (syncRoot)
            {
                filePath = Path.GetFullPath(filePath);
                if (CurrentFilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase))
                    return;

                var position = audioReader?.CurrentTime ?? TimeSpan.Zero;
                var wasPlaying = outputDevice?.PlaybackState == PlaybackState.Playing;
                Load(filePath);
                var seconds = Math.Clamp(position.TotalSeconds, 0, audioReader!.TotalTime.TotalSeconds);
                audioReader.CurrentTime = TimeSpan.FromSeconds(seconds);
                if (wasPlaying)
                    outputDevice!.Play();
            }

            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Seek(TimeSpan position)
        {
            lock (syncRoot)
            {
                if (audioReader == null)
                    return;

                var seconds = Math.Clamp(position.TotalSeconds, 0, audioReader.TotalTime.TotalSeconds);
                audioReader.CurrentTime = TimeSpan.FromSeconds(seconds);
            }

            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            lock (syncRoot)
                DisposePlayback();
            GC.SuppressFinalize(this);
        }

        private void Load(string filePath)
        {
            DisposePlayback();
            audioReader = Path.GetExtension(filePath).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
                ? new VorbisWaveReader(filePath)
                : new AudioFileReader(filePath);
            outputDevice = new WaveOutEvent
            {
                DesiredLatency = 200,
                NumberOfBuffers = 3,
            };
            outputDevice.PlaybackStopped += OutputDevice_PlaybackStopped;
            volumeProvider = new VolumeSampleProvider(new MultiChannelToStereoSampleProvider(audioReader.ToSampleProvider()))
            {
                Volume = volume,
            };
            outputDevice.Init(volumeProvider);
            CurrentFilePath = filePath;
        }

        private void OutputDevice_PlaybackStopped(object? sender, StoppedEventArgs e)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            if (e.Exception != null)
                PlaybackFailed?.Invoke(this, e.Exception);
        }

        private void DisposePlayback()
        {
            if (outputDevice != null)
            {
                outputDevice.PlaybackStopped -= OutputDevice_PlaybackStopped;
                outputDevice.Stop();
                outputDevice.Dispose();
                outputDevice = null;
            }

            audioReader?.Dispose();
            audioReader = null;
            volumeProvider = null;
            CurrentFilePath = string.Empty;
        }
    }

    public sealed class MultiChannelToStereoSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider source;
        private readonly int sourceChannels;
        private float[] sourceBuffer = Array.Empty<float>();

        public MultiChannelToStereoSampleProvider(ISampleProvider source)
        {
            this.source = source ?? throw new ArgumentNullException(nameof(source));
            sourceChannels = source.WaveFormat.Channels;
            if (sourceChannels <= 0)
                throw new ArgumentException("The source must expose at least one audio channel.", nameof(source));
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            var requestedFrames = count / 2;
            var requestedSourceSamples = requestedFrames * sourceChannels;
            if (sourceBuffer.Length < requestedSourceSamples)
                sourceBuffer = new float[requestedSourceSamples];

            var sourceSamplesRead = source.Read(sourceBuffer, 0, requestedSourceSamples);
            var framesRead = sourceSamplesRead / sourceChannels;
            for (var frame = 0; frame < framesRead; frame++)
            {
                var sourceOffset = frame * sourceChannels;
                var (left, right) = MixFrame(sourceBuffer, sourceOffset);
                var targetOffset = offset + (frame * 2);
                buffer[targetOffset] = Math.Clamp(left, -1f, 1f);
                buffer[targetOffset + 1] = Math.Clamp(right, -1f, 1f);
            }

            return framesRead * 2;
        }

        private (float Left, float Right) MixFrame(float[] samples, int offset)
        {
            if (sourceChannels == 1)
                return (samples[offset], samples[offset]);
            if (sourceChannels == 2)
                return (samples[offset], samples[offset + 1]);

            if (sourceChannels % 2 == 0)
            {
                var left = 0f;
                var right = 0f;
                for (var channel = 0; channel < sourceChannels; channel += 2)
                {
                    left += samples[offset + channel];
                    right += samples[offset + channel + 1];
                }

                return (left, right);
            }

            var oddLeft = samples[offset];
            var oddRight = samples[offset + 1];
            for (var channel = 2; channel < sourceChannels; channel++)
            {
                var level = channel == 2 ? 0.707f : 0.5f;
                oddLeft += samples[offset + channel] * level;
                oddRight += samples[offset + channel] * level;
            }

            return (oddLeft, oddRight);
        }
    }
}
