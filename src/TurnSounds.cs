using System;
using System.IO;
using System.Media;

namespace CompactAiUsageBar
{
    internal enum TurnSignal
    {
        None, Ready, Input, Error
    }

    internal sealed class TurnSounds : IDisposable
    {
        private readonly SoundPlayer ready = CreateSound(520, 690, 145);
        private readonly SoundPlayer input = CreateSound(720, 720, 90);
        private readonly SoundPlayer error = CreateSound(440, 340, 105);

        public void Play(TurnSignal signal)
        {
            var player = signal == TurnSignal.Ready ? ready : signal == TurnSignal.Input ? input : error;
            try { player.Play(); }
            catch (InvalidOperationException) { }
            catch (TimeoutException) { }
        }

        private static SoundPlayer CreateSound(double start, double end, int milliseconds)
        {
            const int sampleRate = 16000;
            int samples = sampleRate * milliseconds / 1000;
            int length = samples * (start != end && end > start ? 2 : 1);
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, true);
            writer.Write(new[] { 'R', 'I', 'F', 'F' });
            writer.Write(36 + length * 2);
            writer.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(new[] { 'd', 'a', 't', 'a' });
            writer.Write(length * 2);
            double phase = 0;
            for (int i = 0; i < length; i++)
            {
                double progress = (i % samples) / (double)samples;
                double pitch = length > samples ? (i < samples ? start : end) : start + (end - start) * progress;
                phase += 2 * Math.PI * pitch / sampleRate;
                double envelope = Math.Min(1, progress * 18) * Math.Pow(1 - progress, 2);
                writer.Write((short)(Math.Sin(phase) * envelope * 2300));
            }
            writer.Dispose();
            stream.Position = 0;
            return new SoundPlayer(stream);
        }

        public void Dispose()
        {
            foreach (var player in new[] { ready, input, error })
            {
                player.Stream.Dispose();
                player.Dispose();
            }
        }
    }
}
