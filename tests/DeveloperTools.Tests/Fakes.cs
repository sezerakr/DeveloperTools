using System.Collections.Concurrent;
using Avalonia.Platform.Storage;
using DeveloperTools.Services;

namespace DeveloperTools.Tests;

/// <summary>App storage kept in memory, so tests never touch the user's settings.</summary>
sealed class MemoryStorage : IAppStorage
{
    public Dictionary<string, string> Items { get; } = new();

    public string? Read(string name) => Items.TryGetValue(name, out var v) ? v : null;
    public void Write(string name, string content) => Items[name] = content;
    public string Describe(string name) => "memory:" + name;
    public string? LocalPath(string name) => null;
}

/// <summary>Dialogs that answer with preset values and count how often they were asked.</summary>
sealed class ScriptedDialogs : IDialogService
{
    public UnsavedChoice UnsavedChoice { get; set; } = UnsavedChoice.Cancel;
    public bool ConfirmResult { get; set; } = true;
    public string? PromptResult { get; set; }
    public string? FolderResult { get; set; }
    public int UnsavedAsked { get; private set; }
    public Queue<int?> ChooseAnswers { get; } = new();
    public int ChooseAsked { get; private set; }

    public string? ChooseMessage { get; private set; }
    public int ChooseDefault { get; private set; }

    public Task<int?> ChooseAsync(string title, string message, string[] buttons, int defaultButton = 0)
    {
        ChooseAsked++;
        ChooseMessage = message;
        ChooseDefault = defaultButton;
        return Task.FromResult(ChooseAnswers.Count > 0 ? ChooseAnswers.Dequeue() : null);
    }

    public Task<UnsavedChoice> ConfirmUnsavedAsync(string fileName)
    {
        UnsavedAsked++;
        return Task.FromResult(UnsavedChoice);
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool danger = false) => Task.FromResult(ConfirmResult);

    public Task<string?> PromptAsync(string title, string message, string initialValue, string confirmText, Func<string, string?>? validate = null) =>
        Task.FromResult(PromptResult);

    public Task<string?> PickFolderAsync(string title) => Task.FromResult(FolderResult);
    public Task<IStorageFile?> OpenFileAsync(string title, string typeName, params string[] patterns) => Task.FromResult<IStorageFile?>(null);
    public Task<IStorageFile?> SaveFileAsync(string title, string suggestedName, string extension, string typeName) => Task.FromResult<IStorageFile?>(null);
    public Task CopyToClipboardAsync(string text) => Task.CompletedTask;
    public Task<string?> GetClipboardTextAsync() => Task.FromResult<string?>(null);
    public Task CopyImageAsync(Avalonia.Media.Imaging.Bitmap bitmap) => Task.CompletedTask;
    public Task OpenUrlAsync(string url) => Task.CompletedTask;
    public void RevealInExplorer(string path) { }
}

/// <summary>
/// Runs async test code on one thread, like the UI thread in the app: AvaloniaEdit's TextDocument may only be
/// touched from the thread that created it, and xUnit would otherwise resume awaits on any pool thread.
/// </summary>
static class SingleThread
{
    public static void Run(Func<Task> body)
    {
        var previous = SynchronizationContext.Current;
        var context = new QueueContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = body();
            task.ContinueWith(_ => context.Complete(), TaskScheduler.Default);
            context.RunUntilComplete();
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    sealed class QueueContext : SynchronizationContext
    {
        readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try { _queue.Add((d, state)); }
            catch (InvalidOperationException) { /* test finished; late continuations are dropped */ }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        public void Complete() => _queue.CompleteAdding();

        public void RunUntilComplete()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }
    }
}
