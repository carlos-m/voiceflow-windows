using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;

namespace VoiceFlow.Windows;

/// <summary>
/// Clipboard access on a dedicated STA thread. OLE clipboard APIs require STA; running them on their
/// own thread keeps insertion independent of (and safe for) the UI thread.
/// </summary>
public sealed class StaClipboardService : IClipboardService, IDisposable
{
    private const int MaxFormatBytes = 20 * 1024 * 1024;

    private readonly IAppLogger _logger;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private bool _disposed;

    public StaClipboardService(IAppLogger? logger = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
        _thread = new Thread(Pump)
        {
            IsBackground = true,
            Name = "VoiceFlow clipboard (STA)",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<IClipboardSnapshot?> CaptureAsync(CancellationToken cancellationToken) =>
        RunAsync(CaptureCore, cancellationToken);

    public Task SetTextAsync(string text, CancellationToken cancellationToken) =>
        RunAsync(() => SetTextCore(text), cancellationToken);

    public Task RestoreAsync(IClipboardSnapshot snapshot, CancellationToken cancellationToken) =>
        RunAsync(() => RestoreCore(snapshot), cancellationToken);

    public Task<string?> GetTextAsync(CancellationToken cancellationToken) =>
        RunAsync(GetTextCore, cancellationToken);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.CompleteAdding();
    }

    private Task RunAsync(Action action, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            action();
            return true;
        }, cancellationToken);

    private Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(StaClipboardService));
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.TryAdd(() =>
            {
                try
                {
                    completion.TrySetResult(action());
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }))
        {
            throw new ObjectDisposedException(nameof(StaClipboardService));
        }

        return completion.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
    }

    private void Pump()
    {
        try
        {
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _logger.Error("Clipboard worker action failed.", ex);
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private IClipboardSnapshot? CaptureCore()
    {
        IDataObject? source = null;
        for (var attempt = 0; attempt < 6 && source is null; attempt++)
        {
            try
            {
                source = Clipboard.GetDataObject();
            }
            catch (ExternalException)
            {
                Thread.Sleep(40);
            }
        }

        if (source is null)
        {
            return null;
        }

        var copy = new DataObject();
        string? text = null;

        foreach (var format in source.GetFormats(autoConvert: false))
        {
            try
            {
                var value = source.GetData(format, autoConvert: false);
                if (value is null)
                {
                    continue;
                }

                if (value is Stream stream)
                {
                    using (stream)
                    {
                        if (stream.CanSeek && stream.Length > MaxFormatBytes)
                        {
                            continue;
                        }

                        var buffer = new MemoryStream();
                        stream.CopyTo(buffer);
                        if (buffer.Length > MaxFormatBytes)
                        {
                            continue;
                        }

                        buffer.Position = 0;
                        value = buffer;
                    }
                }

                copy.SetData(format, value);
            }
            catch (Exception ex)
            {
                _logger.Debug($"Clipboard format '{format}' could not be copied: {ex.GetType().Name}");
            }
        }

        try
        {
            if (copy.GetDataPresent(DataFormats.UnicodeText)
                && copy.TryGetData(DataFormats.UnicodeText, out string? clipboardText))
            {
                text = clipboardText;
            }
        }
        catch (Exception ex)
        {
            _logger.Debug($"Clipboard text could not be read: {ex.GetType().Name}");
        }

        return new StaClipboardSnapshot(copy, text);
    }

    private void SetTextCore(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            // DataObject.SetText rejects empty strings; clearing is the honest equivalent.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Clipboard.Clear();
                    return;
                }
                catch (ExternalException) when (attempt < 5)
                {
                    Thread.Sleep(50);
                }
            }
        }

        var data = new DataObject();
        data.SetText(text);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (ExternalException) when (attempt < 5)
            {
                Thread.Sleep(50);
            }
        }
    }

    private void RestoreCore(IClipboardSnapshot snapshot)
    {
        if (snapshot is not StaClipboardSnapshot { Data: { } data })
        {
            return;
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (ExternalException) when (attempt < 5)
            {
                Thread.Sleep(60);
            }
            catch (ExternalException)
            {
                // Some formats cannot be marshalled with copy:true. Fall back to a live data object
                // so the user still gets their content back for the remainder of this process.
                Clipboard.SetDataObject(data, copy: false);
                return;
            }
        }
    }

    private string? GetTextCore()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (ExternalException)
        {
            return null;
        }
    }

    private sealed class StaClipboardSnapshot(IDataObject? data, string? text) : IClipboardSnapshot
    {
        public IDataObject? Data { get; } = data;

        public string? Text { get; } = text;

        public void Dispose()
        {
        }
    }
}
