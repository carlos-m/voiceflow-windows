using VoiceFlow.Core.Pipeline;

namespace VoiceFlow.App.UI;

/// <summary>Design preview for the floating indicator. Cycles every state without touching speech or settings.</summary>
internal static class IndicatorPreview
{
    public static int Run()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var context = new PreviewContext();
        Application.Run(context);
        return 0;
    }

    private sealed class PreviewContext : ApplicationContext
    {
        private readonly IndicatorForm _form = new();
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
        private readonly (DictationState State, string Message)[] _steps =
        [
            (DictationState.Listening, "Listening"),
            (DictationState.Processing, "Processing"),
            (DictationState.Inserting, "Inserting"),
            (DictationState.Completed, "Inserted"),
            (DictationState.Error, "Insertion failed"),
            (DictationState.Listening, "Listening"),
        ];

        private int _index;

        public PreviewContext()
        {
            _form.ShowState(_steps[0].State, _steps[0].Message);

            _timer.Tick += (_, _) =>
            {
                _index++;
                if (_index >= _steps.Length)
                {
                    _timer.Stop();
                    _form.HideIndicator();
                    ExitThread();
                    return;
                }

            var step = _steps[_index];
            _form.SetAudioLevel(step.State == DictationState.Listening ? 0.8f : 0f);
            _form.ShowState(step.State, step.Message, step.State == DictationState.Error ? "sample" : null);
            };
            _timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _form.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
