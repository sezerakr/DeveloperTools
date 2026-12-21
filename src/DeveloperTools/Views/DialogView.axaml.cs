using System;
using Avalonia.Controls;
using Avalonia.Input;

namespace DeveloperTools.Views;

public sealed record DialogOptions(
    string Title,
    string Message,
    string PrimaryText,
    string? SecondaryText = null,
    bool Danger = false,
    bool HasInput = false,
    string? InitialInput = null,
    Func<string, string?>? Validate = null,
    string[]? Choices = null,
    int DefaultChoice = 0);

public sealed record DialogResult(string Button, string? Input);

/// <summary>Confirm / prompt dialog content, shown in an OS window or as an in-app overlay.</summary>
public partial class DialogView : UserControl
{
    private DialogOptions _options = new("", "", "OK");
    private Action<DialogResult?> _close = _ => { };
    private readonly System.Collections.Generic.List<Button> _choiceButtons = new();

    public DialogView()
    {
        InitializeComponent();
        PrimaryButton.Click += (_, _) => Submit();
        SecondaryButton.Click += (_, _) => _close(new DialogResult("secondary", null));
        CancelButton.Click += (_, _) => _close(null);
        KeyDown += OnKeyDown;
    }

    public void Configure(DialogOptions options, Action<DialogResult?> close)
    {
        _options = options;
        _close = close;
        TitleText.Text = options.Title;
        MessageText.Text = options.Message;
        MessageText.IsVisible = !string.IsNullOrEmpty(options.Message);
        PrimaryButton.Content = options.PrimaryText;
        if (options.Danger)
        {
            PrimaryButton.Classes.Remove("primary");
            PrimaryButton.Classes.Add("danger");
        }

        if (options.Choices is { Length: > 0 } choices)
        {
            // N buttons: one is the default (the first unless the caller says otherwise) and gets the focus and the
            // accent colour, so Enter presses it; each reports its index ("choice:0", "choice:1", ...).
            PrimaryButton.IsVisible = false;
            var defaultIndex = options.DefaultChoice >= 0 && options.DefaultChoice < choices.Length ? options.DefaultChoice : 0;
            for (var i = 0; i < choices.Length; i++)
            {
                var index = i;
                var button = new Button { Content = choices[i] };
                button.Classes.Add("btn");
                if (i == defaultIndex)
                    button.Classes.Add("primary");
                button.Click += (_, _) => _close(new DialogResult("choice:" + index, null));
                ButtonRow.Children.Add(button);
                _choiceButtons.Add(button);
            }
        }

        if (options.SecondaryText is not null)
        {
            SecondaryButton.Content = options.SecondaryText;
            SecondaryButton.IsVisible = true;
        }

        if (options.HasInput)
        {
            InputPanel.IsVisible = true;
            InputBox.Text = options.InitialInput ?? "";
            InputBox.TextChanged += (_, _) => ErrorText.IsVisible = false;
        }
    }

    public void FocusFirst()
    {
        if (_options.HasInput)
        {
            InputBox.Focus();
            // Select the name part only, so typing replaces "untitled" but keeps ".md".
            var text = InputBox.Text ?? "";
            var dot = text.LastIndexOf('.');
            InputBox.SelectionStart = 0;
            InputBox.SelectionEnd = dot > 0 ? dot : text.Length;
        }
        else if (_choiceButtons.Count > 0)
        {
            _choiceButtons[Math.Min(Math.Max(_options.DefaultChoice, 0), _choiceButtons.Count - 1)].Focus();
        }
        else
        {
            PrimaryButton.Focus();
        }
    }

    private void Submit()
    {
        if (!_options.HasInput)
        {
            _close(new DialogResult("primary", null));
            return;
        }

        var input = (InputBox.Text ?? "").Trim();
        var error = _options.Validate?.Invoke(input);
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.IsVisible = true;
            return;
        }

        _close(new DialogResult("primary", input));
    }

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            _close(null);
            args.Handled = true;
        }
        else if (args.Key == Key.Enter && (_options.HasInput || PrimaryButton.IsFocused))
        {
            Submit();
            args.Handled = true;
        }
    }
}
