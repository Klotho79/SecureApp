using System.Collections.Specialized;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class PlainChatPage : ContentPage
{
    private readonly PlainChatViewModel _viewModel;

    public PlainChatPage(PlainChatViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _viewModel.Messages.CollectionChanged += OnMessagesChanged;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.StartListening();
        _viewModel.LoadCommand.Execute(null);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.StopListening();
    }

    /// <summary>Tap a bubble: copy its text, and for your own message also delete it for everyone.</summary>
    private async void OnBubbleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not PlainMessageItem item || item.IsDeleted) return;

        var copy = "Zkopírovat text";
        var open = "📎 Otevřít přílohu";
        var delete = "🗑 Smazat zprávu";
        var options = new List<string>();
        if (item.HasAttachment) options.Add(open);
        options.Add(copy);
        if (item.CanDelete) options.Add(delete);
        var choice = await DisplayActionSheetAsync("Zpráva", "Zrušit", null, options.ToArray());
        if (choice == open)
        {
            await OpenAttachmentAsync(item);
        }
        else if (choice == copy)
        {
            await Clipboard.Default.SetTextAsync(item.Text);
        }
        else if (choice == delete
                 && await DisplayAlertAsync("Smazat zprávu?", "Zpráva zmizí pro všechny v tomto chatu.", "Smazat", "Zrušit"))
        {
            await _viewModel.DeleteMessageAsync(item);
        }
    }

    /// <summary>📎: pick a file of any type and send it as a message (the relay allows up to 50 MB).</summary>
    private async void OnAttachClicked(object? sender, EventArgs e)
    {
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Vyberte soubor k odeslání" });
            if (picked is null) return;
            await using var stream = await picked.OpenReadAsync();
            await _viewModel.SendAttachmentAsync(picked.FileName, stream);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Soubor", $"Soubor se nepodařilo vybrat nebo odeslat: {ex.Message}", "OK");
        }
    }

    /// <summary>Downloads the file and hands it to whatever app opens that type; falls back to the share sheet.</summary>
    private async Task OpenAttachmentAsync(PlainMessageItem item)
    {
        var path = await _viewModel.DownloadAttachmentAsync(item);
        if (path is null) return;
        try
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest(item.AttachmentName ?? "Příloha", new ReadOnlyFile(path)));
        }
        catch
        {
            try
            {
                await Share.Default.RequestAsync(new ShareFileRequest(item.AttachmentName ?? "Příloha", new ShareFile(path)));
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("Příloha", $"Soubor se nepodařilo otevřít: {ex.Message}", "OK");
            }
        }
    }

    /// <summary>Always land on the newest message — on open, on send, and when one arrives.</summary>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || _viewModel.Messages.Count == 0) return;
        Dispatcher.Dispatch(() => MessagesView.ScrollTo(_viewModel.Messages.Count - 1, position: ScrollToPosition.End, animate: false));
    }
}
