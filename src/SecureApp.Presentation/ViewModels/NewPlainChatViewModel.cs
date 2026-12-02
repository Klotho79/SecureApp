using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Presentation.ViewModels;

/// <summary>A person in the picker, with the tick the UI binds to.</summary>
public sealed partial class PlainPersonItem : ObservableObject
{
    public PlainPersonItem(PlainChatPerson person) => Person = person;

    public PlainChatPerson Person { get; }

    public string DisplayName => Person.DisplayName;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>Pick one person for a 1:1 or several (optionally with a title) for a group (2026-11-21).</summary>
public sealed partial class NewPlainChatViewModel : ObservableObject
{
    private readonly IPlainChatService _plainChatService;

    public NewPlainChatViewModel(IPlainChatService plainChatService)
        => _plainChatService = plainChatService ?? throw new ArgumentNullException(nameof(plainChatService));

    public ObservableCollection<PlainPersonItem> People { get; } = [];

    [ObservableProperty]
    public partial string TitleText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? StatusErrorMessage { get; set; }

    public bool HasStatusError => !string.IsNullOrEmpty(StatusErrorMessage);

    partial void OnStatusErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasStatusError));

    [RelayCommand]
    private async Task LoadPeopleAsync()
    {
        IsBusy = true;
        try
        {
            var people = await _plainChatService.ListPeopleAsync();
            People.Clear();
            foreach (var person in people) People.Add(new PlainPersonItem(person));
            StatusErrorMessage = people.Count == 0 ? "Zatím tu nikdo další není — ostatní se musí nejdřív připojit." : null;
        }
        catch (Exception ex)
        {
            StatusErrorMessage = $"Seznam lidí se nepodařilo načíst: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        var selected = People.Where(p => p.IsSelected).Select(p => p.Person.DeviceId).ToList();
        if (selected.Count == 0)
        {
            StatusErrorMessage = "Vyberte alespoň jednoho člověka.";
            return;
        }

        IsBusy = true;
        try
        {
            var title = string.IsNullOrWhiteSpace(TitleText) ? null : TitleText.Trim();
            var chat = await _plainChatService.CreateChatAsync(title, selected);
            // Replace this picker with the chat itself, so Back returns to the list.
            await Shell.Current.GoToAsync("..");
            await Shell.Current.GoToAsync($"{nameof(Views.PlainChatPage)}?chatId={chat.Id}&group={chat.IsGroup}&title={Uri.EscapeDataString(chat.DisplayTitle)}");
        }
        catch (Exception ex)
        {
            StatusErrorMessage = $"Chat se nepodařilo založit: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
