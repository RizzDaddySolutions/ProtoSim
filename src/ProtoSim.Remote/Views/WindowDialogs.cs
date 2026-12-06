using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ProtoSim.Remote.ViewModels;

namespace ProtoSim.Remote.Views;

/// <summary>File pickers and confirmation boxes for the main window.</summary>
public sealed class WindowDialogs(Window owner) : IDialogs
{
    private static readonly FilePickerFileType ProjectType = new("ProtoSim project") { Patterns = ["*.psim", "*.json"] };

    public async Task<(string Name, byte[] Content)?> OpenProjectAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Upload project to server",
            AllowMultiple = false,
            FileTypeFilter = [ProjectType, FilePickerFileTypes.All],
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return (files[0].Name, memory.ToArray());
    }

    public async Task<bool> SaveProjectAsync(string suggestedName, byte[] content)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Download project from server",
            SuggestedFileName = suggestedName,
            DefaultExtension = "psim",
            FileTypeChoices = [ProjectType],
        });
        if (file == null) return false;
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(content);
        return true;
    }

    public async Task<bool> ConfirmAsync(string title, string message)
    {
        bool result = false;
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var ok = new Button { Content = "OK", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => { result = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        await dialog.ShowDialog(owner);
        return result;
    }
}
