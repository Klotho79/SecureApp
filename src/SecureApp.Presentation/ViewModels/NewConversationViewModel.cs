using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Presentation.Infrastructure;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// The single "+ Nový chat" screen (2026-11-21, user's own ask): one tick-box "Šifrovaný" and one list of people.
/// One person ticked = a chat of two, several = a group — the kind of chat (encrypted / unencrypted) only decides which
/// of the three existing flows does the work, so none of their pairing / relay logic is duplicated here:
/// <list type="bullet">
/// <item>encrypted + one person → <see cref="NewChatViewModel"/> (pairs and opens the 1:1 session),</item>
/// <item>encrypted + several → <see cref="NewGroupViewModel"/> (pairwise mesh + membership snapshot),</item>
/// <item>unencrypted (one or several) → <see cref="NewPlainChatViewModel"/> (the relay decides 1:1 vs group by the count).</item>
/// </list>
/// </summary>
public sealed partial class NewConversationViewModel : ObservableObject
{
    private readonly NewChatViewModel _chat;
    private readonly IRemoteConfigService _remoteConfig;
    private readonly IMessagingService _messaging;
    private readonly IPlainChatService _plainChats;

    public NewConversationViewModel(
        NewChatViewModel chat,
        NewGroupViewModel group,
        NewPlainChatViewModel plain,
        IRemoteConfigService remoteConfig,
        IMessagingService messaging,
        IPlainChatService plainChats)
    {
        _messaging = messaging ?? throw new ArgumentNullException(nameof(messaging));
        _plainChats = plainChats ?? throw new ArgumentNullException(nameof(plainChats));
        _chat = chat ?? throw new ArgumentNullException(nameof(chat));
        Group = group ?? throw new ArgumentNullException(nameof(group));
        Plain = plain ?? throw new ArgumentNullException(nameof(plain));
        _remoteConfig = remoteConfig ?? throw new ArgumentNullException(nameof(remoteConfig));

        // The inner view models own the busy/error state of the flow they run; surface whichever is relevant.
        _chat.PropertyChanged += OnInnerChanged;
        Group.PropertyChanged += OnInnerChanged;
        Plain.PropertyChanged += OnInnerChanged;

        // PC/Mac can only create unencrypted chats (no encrypted identity there — see ChatPlatform).
        IsEncrypted = IsEncryptedSupported;
    }

    public bool IsEncryptedSupported => ChatPlatform.IsEncryptedChatSupported;

    /// <summary>The "Šifrovaný" tick-box is shown only where there is a real choice: encrypted chat exists here and unencrypted is not switched off.</summary>
    public bool ShowEncryptionChoice => IsEncryptedSupported && IsPlainAvailable;

    /// <summary>Encrypted people list (the relay's member directory) — bound as <c>Group.Members</c>.</summary>
    public NewGroupViewModel Group { get; }

    /// <summary>Unencrypted people list (the relay's people) — bound as <c>Plain.People</c>.</summary>
    public NewPlainChatViewModel Plain { get; }

    /// <summary>Default on; the box is hidden (and stays on) when the relay's remote config switches unencrypted chat off.</summary>
    [ObservableProperty]
    public partial bool IsEncrypted { get; set; } = true;

    [ObservableProperty]
    public partial bool IsPlainAvailable { get; set; } = true;

    [ObservableProperty]
    public partial string TitleText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? LocalError { get; set; }

    public bool IsPlain => !IsEncrypted;

    public bool IsBusy => _chat.IsBusy || Group.IsBusy || Plain.IsBusy;

    public string? ErrorText => !string.IsNullOrEmpty(LocalError)
        ? LocalError
        : IsEncrypted
            ? FirstNonEmpty(Group.StatusErrorMessage, _chat.StatusErrorMessage)
            : Plain.StatusErrorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public string EncryptionHint => IsEncrypted
        ? "🔒 Zprávy jsou šifrované end-to-end — přečtou je jen zúčastnění."
        : "🔓 Zprávy NEJSOU šifrované end-to-end — vidí je i server. Chat uvidíte na všech svých zařízeních.";

    public int SelectedCount => IsEncrypted
        ? Group.Members.Count(m => m.IsSelected)
        : Plain.People.Count(p => p.IsSelected);

    /// <summary>Two or more people picked → it is a group, so the (optional) group name field appears.</summary>
    public bool IsGroupSelection => SelectedCount >= 2;

    public string SelectionSummary
    {
        get
        {
            var count = SelectedCount;
            if (count == 0) return "Vyberte jednoho člověka pro chat dvou, nebo víc lidí pro skupinu.";
            if (count == 1) return "Chat dvou lidí.";
            return $"Skupina — vybráno {count}.";
        }
    }

    public string CreateButtonText => SelectedCount switch
    {
        0 => "Založit",
        1 => "Založit chat",
        _ => "Založit skupinu",
    };

    partial void OnIsEncryptedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPlain));
        OnPropertyChanged(nameof(EncryptionHint));
        RefreshSelection();
        RaiseStatusChanged();
    }

    partial void OnIsPlainAvailableChanged(bool value) => OnPropertyChanged(nameof(ShowEncryptionChoice));

    partial void OnLocalErrorChanged(string? value) => RaiseStatusChanged();

    [RelayCommand]
    private void ToggleEncrypted() => IsEncrypted = !IsEncrypted;

    [RelayCommand]
    private async Task LoadAsync()
    {
        LocalError = null;
        var flag = LoadPlainFlagAsync();
        var encrypted = IsEncryptedSupported ? Group.LoadMembersCommand.ExecuteAsync(null) : Task.CompletedTask;
        var plain = Plain.LoadPeopleCommand.ExecuteAsync(null);
        await Task.WhenAll(flag, encrypted, plain);

        // The lists were just replaced — listen to the new items' ticks.
        foreach (var item in Group.Members) item.PropertyChanged += OnItemChanged;
        foreach (var item in Plain.People) item.PropertyChanged += OnItemChanged;
        RefreshSelection();
        RaiseStatusChanged();
    }

    private async Task LoadPlainFlagAsync()
    {
        try
        {
            IsPlainAvailable = await _remoteConfig.GetFlagAsync("plain_chat_enabled", defaultValue: true);
        }
        catch
        {
            // Best-effort — an unreachable relay keeps the default.
        }

        if (!IsPlainAvailable && IsEncryptedSupported) IsEncrypted = true;
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        LocalError = null;
        var count = SelectedCount;
        if (count == 0)
        {
            LocalError = "Vyberte alespoň jednoho člověka.";
            return;
        }

        var title = string.IsNullOrWhiteSpace(TitleText) ? null : TitleText.Trim();

        if (!IsEncrypted)
        {
            // One person on a phone: the encrypted/unencrypted pair rule may turn this into the other kind.
            if (count == 1 && IsEncryptedSupported)
            {
                await OpenOrCreateWithPersonAsync(null, Plain.People.First(p => p.IsSelected));
                return;
            }

            // A name only makes sense for a group; a chat of two is titled by the other person.
            Plain.TitleText = count >= 2 ? title ?? string.Empty : string.Empty;
            await Plain.CreateCommand.ExecuteAsync(null);
            return;
        }

        var selected = Group.Members.Where(m => m.IsSelected).ToList();
        if (selected.Count == 1)
        {
            await OpenOrCreateWithPersonAsync(selected[0], null);
            return;
        }

        // NewGroupViewModel insists on a name; an unnamed group gets its members' names.
        Group.GroupNameText = title ?? DefaultGroupName(selected);
        await Group.CreateGroupCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// The "one encrypted + one unencrypted chat per person, never two of a kind" rule (user's decision 2026-11-21): a
    /// request for a chat with someone who already has one kind creates the OTHER kind; when both exist the one asked
    /// for is simply opened. Each flow already reuses its own kind (the relay reuses a plain 1:1, MessagingService finds
    /// an existing session), so only the cross-kind decision lives here.
    /// The two lists identify a person differently (the directory by device + public key, the plain list by the device
    /// that represents the person); since 2026-11-28 the relay also names every device of a plain person, so they are
    /// matched by relay DEVICE id — two people with the same name no longer collide. Only an older relay (no device
    /// list) falls back to the display name.
    /// </summary>
    private async Task OpenOrCreateWithPersonAsync(SelectableMemberItem? pickedEncrypted, PlainPersonItem? pickedPlain)
    {
        // The list the person was ticked in is the one asked for; the other list is only needed for the cross-kind case.
        var name = pickedEncrypted?.DisplayName ?? pickedPlain?.DisplayName ?? string.Empty;
        var encrypted = pickedEncrypted;
        if (encrypted is null && IsEncryptedSupported && pickedPlain is not null)
            encrypted = pickedPlain.Person.PersonDeviceIds is { Count: > 0 }
                ? Group.Members.FirstOrDefault(m => pickedPlain.Person.HasDevice(m.RelayDeviceId))
                : Group.Members.FirstOrDefault(m => NameEquals(m.DisplayName, name));

        var plain = pickedPlain;
        if (plain is null && IsPlainAvailable && pickedEncrypted is not null)
            plain = Plain.People.Any(p => p.Person.PersonDeviceIds is { Count: > 0 })
                ? Plain.People.FirstOrDefault(p => p.Person.HasDevice(pickedEncrypted.RelayDeviceId))
                : Plain.People.FirstOrDefault(p => NameEquals(p.DisplayName, name));

        var hasEncrypted = false;
        var hasPlain = false;
        try
        {
            if (encrypted is not null)
                hasEncrypted = await _messaging.FindExistingSessionAsync(encrypted.PublicKey) is not null;
            if (plain is not null)
                hasPlain = (await _plainChats.ListChatsAsync()).Any(c => !c.IsGroup
                    && (c.KnowsOtherDevices ? plain.Person.PersonDeviceIds?.Any(c.HasOtherDevice) == true || c.HasOtherDevice(plain.Person.DeviceId)
                                           : NameEquals(c.DisplayTitle, name)));
        }
        catch
        {
            // Best-effort lookup — fall back to the kind that was asked for (each flow still reuses its own kind).
        }

        var wantEncrypted = IsEncrypted;
        if (hasEncrypted && !hasPlain && plain is not null) wantEncrypted = false;
        else if (hasPlain && !hasEncrypted && encrypted is not null) wantEncrypted = true;
        else if (hasEncrypted && hasPlain) wantEncrypted = IsEncrypted;
        else if (wantEncrypted && encrypted is null) wantEncrypted = false;
        else if (!wantEncrypted && plain is null && encrypted is not null) wantEncrypted = true;

        if (wantEncrypted && encrypted is not null)
        {
            await _chat.StartChatWithMemberCommand.ExecuteAsync(
                new DirectoryMemberItem(encrypted.RelayDeviceId, encrypted.DisplayName, encrypted.PublicKey, _chat.StartChatWithMemberCommand));
            return;
        }

        if (plain is null)
        {
            LocalError = "S tímhle člověkem se chat nepodařilo najít ani založit.";
            return;
        }

        // NewPlainChatViewModel works from the ticks — tick exactly this person (the relay reuses an existing 1:1).
        foreach (var p in Plain.People) p.IsSelected = ReferenceEquals(p, plain);
        Plain.TitleText = string.Empty;
        await Plain.CreateCommand.ExecuteAsync(null);
    }

    private static bool NameEquals(string? a, string? b)
        => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string DefaultGroupName(IReadOnlyList<SelectableMemberItem> members)
    {
        var name = string.Join(", ", members.Select(m => m.DisplayName));
        return name.Length <= 40 ? name : name[..39] + "…";
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "IsSelected") return;
        LocalError = null;
        RefreshSelection();
    }

    private void OnInnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "StatusErrorMessage" or "IsBusy") RaiseStatusChanged();
    }

    private void RefreshSelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(IsGroupSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CreateButtonText));
    }

    private void RaiseStatusChanged()
    {
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsBusy));
    }

    private static string? FirstNonEmpty(string? a, string? b) => !string.IsNullOrEmpty(a) ? a : b;
}
