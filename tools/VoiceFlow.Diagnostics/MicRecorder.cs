using System.Windows.Forms;
using NAudio.Wave;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Records the benchmark phrase from the default microphone so the recognition matrix can run on the
/// user's real voice. Audio stays in the chosen file on this machine; nothing is uploaded.
/// </summary>
internal static class MicRecorder
{
    private const int SampleRate = 16_000;

    public const string Phrase =
        "Sí, revisa el último mensaje y compara lo que dije con lo que se corrigió, con lo que salió.";

    public static int Run(string path, int seconds)
    {
        seconds = Math.Clamp(seconds, 3, 60);
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        MessageBox.Show(
            "Pulsa Aceptar y lee la frase en voz alta, a tu ritmo normal:\n\n"
            + $"\"{Phrase}\"\n\n"
            + $"La grabación dura {seconds} segundos y se guarda solo en este equipo.",
            "VoiceFlow · prueba de micrófono",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);

        try
        {
            using var capture = new WaveInEvent
            {
                WaveFormat = new WaveFormat(SampleRate, 16, 1),
                BufferMilliseconds = 50,
            };
            using var writer = new WaveFileWriter(full, capture.WaveFormat);
            capture.DataAvailable += (_, e) => writer.Write(e.Buffer, 0, e.BytesRecorded);

            capture.StartRecording();
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            capture.StopRecording();
            Thread.Sleep(250);
            writer.Flush();

            var duration = new FileInfo(full).Length / (double)(SampleRate * 2);
            MessageBox.Show(
                $"Grabación guardada ({duration:0.0} s):\n{full}",
                "VoiceFlow · prueba de micrófono",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "No se pudo grabar: " + ex.Message
                + "\n\nCierra VoiceFlow si está usando el micrófono e inténtalo de nuevo.",
                "VoiceFlow · prueba de micrófono",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return 1;
        }
    }
}
