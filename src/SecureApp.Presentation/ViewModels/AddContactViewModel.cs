using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Add/edit form for one shared contact, company or "Soukromé kontakty ARIM" (see <see cref="SharedContact"/>'s own
/// remarks). Published straight to the relay so it's immediately visible to everyone, not just this
/// device.
/// </summary>
public sealed partial class AddContactViewModel : ObservableObject
{
    private readonly ISharedContactService _sharedContactService;

    [ObservableProperty]
    public partial string DisplayName { get; set; }

    [ObservableProperty]
    public partial string Phone { get; set; }

    [ObservableProperty]
    public partial string Note { get; set; }

    [ObservableProperty]
    public partial string Email { get; set; }

    /// <summary>An ARIM contact's note is its section marker, so the field is not offered for editing.</summary>
    [ObservableProperty]
    public partial bool ShowNote { get; set; }

    [ObservableProperty]
    public partial string PageTitleText { get; set; }

    [ObservableProperty]
    public partial string HintText { get; set; }

    private SharedContact? _editing;
    private Guid? _editId;
    private bool _arim;

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial bool CanSave { get; set; }

    /// <summary>Raised once the contact is actually persisted — the Page navigates back on this, not on the command simply completing (an error stays on the form).</summary>
    public event Action? Saved;

    public AddContactViewModel(ISharedContactService sharedContactService)
    {
        _sharedContactService = sharedContactService ?? throw new ArgumentNullException(nameof(sharedContactService));
        DisplayName = string.Empty;
        Phone = string.Empty;
        Note = string.Empty;
        Email = string.Empty;
        ShowNote = true;
        PageTitleText = "Přidat kontakt";
        HintText = string.Empty;
        CanSave = true;
    }

    public async Task InitializeAsync(Guid? editId, bool arim)
    {
        _editId = editId;
        _arim = arim;
        if (editId is { } id)
        {
            PageTitleText = "Upravit kontakt";
            CanSave = false;
            try
            {
                _editing = (await _sharedContactService.FetchAsync()).FirstOrDefault(c => c.Id == id);
                if (_editing is null)
                {
                    ErrorMessage = "Kontakt už v seznamu není.";
                    return;
                }
                _arim = string.Equals(_editing.Note, ContactsViewModel.ArimNoteTag, StringComparison.Ordinal);
                DisplayName = _editing.DisplayName;
                Phone = _editing.Phone ?? string.Empty;
                Note = _editing.Note ?? string.Empty;
                Email = _editing.Email ?? string.Empty;
                CanSave = true;
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Kontakt se nepodařilo načíst: {ex.Message}";
                return;
            }
        }
        ShowNote = !_arim;
        HintText = _arim
            ? "Soukromé kontakty ARIM (jméno ve tvaru Příjmení Jméno) — změnu uvidí celá komunita."
            : "Sdílený firemní seznam — změnu uvidí celá komunita.";
    }

    partial void OnErrorMessageChanged(string? value) => HasErrorMessage = !string.IsNullOrEmpty(value);
    partial void OnIsSavingChanged(bool value) => CanSave = !value;

    [RelayCommand]
    private async Task SaveAsync()
    {
        ErrorMessage = null;
        var name = DisplayName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorMessage = "Zadejte jméno.";
            return;
        }

        // Never save an edit that did not load: it would add a second contact instead.
        if (_editId is not null && _editing is null) return;

        IsSaving = true;
        try
        {
            var sortOrder = _editing?.SortOrder ?? 0;
            if (_editing is null)
            {
                var existing = await _sharedContactService.FetchAsync();
                sortOrder = existing.Count == 0 ? 0 : existing.Max(c => c.SortOrder) + 1;
            }
            // The relay's upsert overwrites every column, so every field travels, the e-mail included.
            var contact = new SharedContact(
                _editing?.Id ?? Guid.NewGuid(),
                name,
                string.IsNullOrWhiteSpace(Phone) ? null : Phone.Trim(),
                _arim ? ContactsViewModel.ArimNoteTag : string.IsNullOrWhiteSpace(Note) ? null : Note.Trim(),
                sortOrder,
                _editing?.CreatedAtUtc ?? DateTimeOffset.UtcNow,
                string.IsNullOrWhiteSpace(Email) ? null : Email.Trim());

            var ok = await _sharedContactService.PublishAsync(contact);
            if (!ok)
            {
                ErrorMessage = "Kontakt se nepodařilo uložit — zkuste to prosím znovu.";
                return;
            }
            Saved?.Invoke();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Kontakt se nepodařilo uložit: {ex.Message}";
        }
        finally
        {
            IsSaving = false;
        }
    }
}
