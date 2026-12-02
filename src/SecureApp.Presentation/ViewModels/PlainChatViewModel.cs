using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.ApplicationModel;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One bubble of an unencrypted chat (2026-11-21). <see cref="ShowSender"/> only for someone else's message in a group.</summary>
public sealed record PlainMessageItem(long Seq, string SenderName, string Text, string TimeLabel, bool IsOutbound, bool ShowSender, bool IsDeleted = false,
    Guid? AttachmentId = null, string? AttachmentName = null, long? AttachmentSize = null)
{
    public static PlainMessageItem From(PlainChatMessage message, bool isGroup) => new(
        message.Seq, message.SenderName, message.Body, message.CreatedAtUtc.ToLocalTime().ToString("HH:mm"), message.IsMine, isGroup && !message.IsMine, message.IsDeleted,
        message.AttachmentId, message.AttachmentName, message.AttachmentSize);

    /// <summary>Only your own, still-standing messages can be deleted.</summary>
    public bool CanDelete => IsOutbound && !IsDeleted;

    /// <summary>The same bubble after it was deleted (the relay's own wording) — the file goes with it.</summary>
    public PlainMessageItem AsDeleted() => this with { Text = PlainChatMessage.DeletedBody, IsDeleted = true, AttachmentId = null, AttachmentName = null, AttachmentSize = null };

    public bool HasAttachment => AttachmentId is not null && !IsDeleted;

    /// <summary>"photo.jpg · 2,4 MB" under the text of a message that carries a file.</summary>
    public string AttachmentLabel => AttachmentName is null ? string.Empty : $"{AttachmentName} · {FormatSize(AttachmentSize ?? 0)}";

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} kB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB",
    };
}

/// <summary>
/// One unencrypted chat thread (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone C). The relay pushes
/// "plain-chat-changed" for a new message; a slow poll is only the safety net for a missed push. Messages are tracked
/// by the relay's monotonic <c>Seq</c>, so a push, a poll and the send's own echo can never show a message twice.
/// </summary>
public sealed partial class PlainChatViewModel : ObservableObject, IQueryAttributable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);

    private readonly IPlainChatService _plainChatService;
    private readonly IMessageTransport _transport;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private Guid _chatId;
    private string _rawTitle = string.Empty;
    private long _lastSeq;
    private bool _isGroup;
    private Guid? _pendingClientMessageId;
    private IDispatcherTimer? _pollTimer;

    public PlainChatViewModel(IPlainChatService plainChatService, IMessageTransport transport)
    {
        _plainChatService = plainChatService ?? throw new ArgumentNullException(nameof(plainChatService));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public ObservableCollection<PlainMessageItem> Messages { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = "🔓 Nešifrovaný chat";

    [ObservableProperty]
    public partial string ComposeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSending { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string? StatusErrorMessage { get; set; }

    public bool HasStatusError => !string.IsNullOrEmpty(StatusErrorMessage);

    public bool CanSend => !IsSending && !string.IsNullOrWhiteSpace(ComposeText);

    partial void OnStatusErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasStatusError));

    partial void OnIsSendingChanged(bool value) => OnPropertyChanged(nameof(CanSend));

    partial void OnComposeTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanSend));
        // An edited text is a new message — it must not reuse the id of a failed earlier attempt.
        if (!IsSending) _pendingClientMessageId = null;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("chatId", out var id) && Guid.TryParse(id?.ToString(), out var chatId))
            _chatId = chatId;
        if (query.TryGetValue("title", out var title) && title?.ToString() is { Length: > 0 } text)
        {
            _rawTitle = Uri.UnescapeDataString(text);
            Title = "🔓 " + _rawTitle;
        }
        // The chat list / picker already know whether this is a group — sender names are only shown in one.
        _isGroup = query.TryGetValue("group", out var group) && string.Equals(group?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private Task OpenMembersAsync()
        => _chatId == Guid.Empty
            ? Task.CompletedTask
            : Shell.Current.GoToAsync($"{nameof(Views.PlainChatMembersPage)}?chatId={_chatId}&title={Uri.EscapeDataString(_rawTitle)}");

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (_chatId == Guid.Empty) return;
        IsLoading = true;
        try
        {
            if (_lastSeq == 0)
            {
                var messages = await _plainChatService.GetMessagesAsync(_chatId, 0);
                Messages.Clear();
                Append(messages);
            }
            else
            {
                await RefreshAsync();
            }
            StatusErrorMessage = null;
        }
        catch (Exception ex)
        {
            StatusErrorMessage = $"Zprávy se nepodařilo načíst: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task RefreshAsync()
    {
        if (_chatId == Guid.Empty || !await _refreshGate.WaitAsync(0)) return;
        try
        {
            // The newest messages again, not just those after the cursor: a message deleted since keeps its Seq, so only a
            // second look at what is already on screen shows that it changed (2026-11-22).
            var messages = await _plainChatService.GetMessagesAsync(_chatId, 0);
            foreach (var message in messages.Where(m => m.IsDeleted))
            {
                var index = IndexOfSeq(message.Seq);
                if (index >= 0 && !Messages[index].IsDeleted)
                    Messages[index] = Messages[index].AsDeleted();
            }
            Append(messages);
        }
        catch
        {
            // Best-effort — the next push or poll tick tries again; a banner for every blip would be noise.
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private int IndexOfSeq(long seq)
    {
        for (var i = Messages.Count - 1; i >= 0; i--)
            if (Messages[i].Seq == seq) return i;
        return -1;
    }

    /// <summary>Deletes one of your own messages for everyone (asked for by the page after a confirmation).</summary>
    public async Task DeleteMessageAsync(PlainMessageItem item)
    {
        if (_chatId == Guid.Empty || !item.CanDelete) return;
        try
        {
            await _plainChatService.DeleteMessageAsync(_chatId, item.Seq);
            var index = IndexOfSeq(item.Seq);
            if (index >= 0) Messages[index] = Messages[index].AsDeleted();
            StatusErrorMessage = null;
        }
        catch (Exception ex)
        {
            StatusErrorMessage = $"Zprávu se nepodařilo smazat: {ex.Message}";
        }
    }

    [ObservableProperty]
    public partial bool IsSendingFile { get; set; }

    /// <summary>Sends a picked file as a message (the page owns the picker, as it owns every native dialog).</summary>
    public async Task SendAttachmentAsync(string fileName, Stream content)
    {
        if (_chatId == Guid.Empty || IsSendingFile) return;
        IsSendingFile = true;
        try
        {
            var sent = await _plainChatService.SendAttachmentAsync(_chatId, fileName, content, Guid.NewGuid());
            StatusErrorMessage = null;
            Append([sent]);
        }
        catch (Exception ex)
        {
            StatusErrorMessage = $"Soubor se nepodařilo odeslat: {ex.Message}";
        }
        finally
        {
            IsSendingFile = false;
        }
    }

    /// <summary>Downloads the file of a message into the cache and returns its path, or null (the error is shown in the banner).</summary>
    public async Task<string?> DownloadAttachmentAsync(PlainMessageItem item)
    {
        if (_chatId == Guid.Empty || item.AttachmentId is not { } attachmentId) return null;
        try
        {
            var path = await _plainChatService.DownloadAttachmentAsync(_chatId, attachmentId, item.AttachmentName ?? "priloha");
            StatusErrorMessage = null;
            return path;
        }
        catch (Exception ex)
        {
            StatusErrorMessage = $"Přílohu se nepodařilo stáhnout: {ex.Message}";
            return null;
        }
    }

    private void Append(IEnumerable<PlainChatMessage> messages)
    {
        foreach (var message in messages.Where(m => m.Seq > _lastSeq).OrderBy(m => m.Seq))
        {
            Messages.Add(PlainMessageItem.From(message, _isGroup));
            _lastSeq = message.Seq;
        }

        // Append only runs while this thread is the one on screen — everything shown is read (drives the list's unread dot).
        if (_chatId != Guid.Empty && _lastSeq > 0)
            Notifications.PlainChatReadState.MarkRead(_chatId, _lastSeq);
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        var text = ComposeText.Trim();
        if (text.Length == 0 || IsSending || _chatId == Guid.Empty) return;

        IsSending = true;
        try
        {
            _pendingClientMessageId ??= Guid.NewGuid();
            var sent = await _plainChatService.SendMessageAsync(_chatId, text, _pendingClientMessageId.Value);
            _pendingClientMessageId = null;
            ComposeText = string.Empty;
            StatusErrorMessage = null;
            Append([sent]);
        }
        catch (Exception ex)
        {
            // The text stays in the box and the same client id is reused on retry, so a send that actually reached the relay is never duplicated.
            StatusErrorMessage = $"Zprávu se nepodařilo odeslat: {ex.Message}";
        }
        finally
        {
            IsSending = false;
        }
    }

    public void StartListening()
    {
        _transport.PlainChatChanged += OnPlainChatChanged;
        // On screen: clears this chat's notifications and keeps new ones from being raised (see ActiveChatThread).
        Notifications.ActiveChatThread.EnterPlain(_chatId);

        _pollTimer ??= Microsoft.Maui.Controls.Application.Current?.Dispatcher.CreateTimer();
        if (_pollTimer is null) return;
        _pollTimer.Interval = PollInterval;
        _pollTimer.Tick -= OnPollTick;
        _pollTimer.Tick += OnPollTick;
        _pollTimer.Start();
    }

    public void StopListening()
    {
        _transport.PlainChatChanged -= OnPlainChatChanged;
        Notifications.ActiveChatThread.LeavePlain(_chatId);
        _pollTimer?.Stop();
    }

    private void OnPollTick(object? sender, EventArgs e) => _ = RefreshAsync();

    private void OnPlainChatChanged(object? sender, Guid chatId)
    {
        if (chatId == _chatId)
            MainThread.BeginInvokeOnMainThread(() => _ = RefreshAsync());
    }
}
