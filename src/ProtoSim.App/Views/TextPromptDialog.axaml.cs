using Avalonia.Controls;
using ProtoSim.App.Platform;

namespace ProtoSim.App.Views;

/// <summary>Asks for one line of text, e.g. a group name, or for several lines.</summary>
public partial class TextPromptDialog : Window
{
    public TextPromptDialog()
    {
        InitializeComponent();
        OkButton.Click += (_, _) => Close(true);
        CancelButton.Click += (_, _) => Close(false);
        Opened += (_, _) =>
        {
            InputBox.Focus();
            if (!InputBox.AcceptsReturn) InputBox.SelectAll();
        };
    }

    /// <summary>Shows the prompt and returns the trimmed text, or null when the user cancels.</summary>
    public static string? Ask(string title, string message, string initial = "")
    {
        var dialog = new TextPromptDialog { Title = title };
        dialog.Heading.Text = title;
        dialog.MessageText.Text = message;
        dialog.MessageText.IsVisible = message.Length > 0;
        dialog.InputBox.Text = initial;
        return Modal.ShowDialog(dialog) ? (dialog.InputBox.Text ?? string.Empty).Trim() : null;
    }

    /// <summary>Like <see cref="Ask"/> with a box for several lines (Enter starts a new line); the text isn't trimmed.</summary>
    public static string? AskLines(string title, string message, string initial)
    {
        var dialog = new TextPromptDialog { Title = title, Width = 560 };
        dialog.Heading.Text = title;
        dialog.MessageText.Text = message;
        dialog.InputBox.AcceptsReturn = true;
        dialog.InputBox.Height = 320;
        dialog.OkButton.IsDefault = false;
        dialog.InputBox.Text = initial;
        return Modal.ShowDialog(dialog) ? dialog.InputBox.Text ?? string.Empty : null;
    }
}
