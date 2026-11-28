using VoiceFlow.Diagnostics;

namespace VoiceFlow.Diagnostics;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
        {
            return SelfTestConsole.RunAsync().GetAwaiter().GetResult();
        }

        if (args.Contains("--opencode-go-check", StringComparer.OrdinalIgnoreCase))
        {
            return OpenCodeGoCheck.RunAsync().GetAwaiter().GetResult();
        }

        if (args.Contains("--speech-matrix", StringComparer.OrdinalIgnoreCase))
        {
            return SpeechMatrix.RunAsync().GetAwaiter().GetResult();
        }

        if (args.Contains("--chunk-benchmark", StringComparer.OrdinalIgnoreCase))
        {
            return ChunkBenchmark.RunAsync().GetAwaiter().GetResult();
        }

        if (args.Contains("--asr-mixed", StringComparer.OrdinalIgnoreCase))
        {
            return AsrMixedBenchmark.RunAsync().GetAwaiter().GetResult();
        }

        if (args.Contains("--asr-corrigio", StringComparer.OrdinalIgnoreCase))
        {
            var wavIndex = Array.FindIndex(args, a => a.Equals("--wav", StringComparison.OrdinalIgnoreCase));
            var wav = wavIndex >= 0 && wavIndex + 1 < args.Length ? args[wavIndex + 1] : null;
            return AsrConfusionBenchmark.RunAsync(wav).GetAwaiter().GetResult();
        }

        var recordIndex = Array.FindIndex(args, a => a.Equals("--record", StringComparison.OrdinalIgnoreCase));
        if (recordIndex >= 0 && recordIndex + 1 < args.Length)
        {
            var secondsIndex = Array.FindIndex(args, a => a.Equals("--seconds", StringComparison.OrdinalIgnoreCase));
            var seconds = secondsIndex >= 0 && secondsIndex + 1 < args.Length
                          && int.TryParse(args[secondsIndex + 1], out var parsed)
                ? parsed
                : 10;
            return MicRecorder.Run(args[recordIndex + 1], seconds);
        }

        var promptCheck = Array.FindIndex(args, a => a.Equals("--prompt-check", StringComparison.OrdinalIgnoreCase));
        if (promptCheck >= 0 && promptCheck + 1 < args.Length)
        {
            var modelIndex = Array.FindIndex(args, a => a.Equals("--model", StringComparison.OrdinalIgnoreCase));
            var model = modelIndex >= 0 && modelIndex + 1 < args.Length ? args[modelIndex + 1] : null;
            return PromptCheck.RunAsync(args[promptCheck + 1], model).GetAwaiter().GetResult();
        }

        var listModels = Array.FindIndex(args, a => a.Equals("--list-models", StringComparison.OrdinalIgnoreCase));
        if (listModels >= 0 && listModels + 1 < args.Length)
        {
            return PromptCheck.ListModelsAsync(args[listModels + 1]).GetAwaiter().GetResult();
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new DiagnosticsForm());
        return 0;
    }
}
