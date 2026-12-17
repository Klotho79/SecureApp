using SecureApp.Presentation.Duty;
using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class DutyCalendarPage : ContentPage, IQueryAttributable
{
    private string PageTitle => _viewModel.PageTitle;
    private readonly DutyCalendarViewModel _viewModel;

    public DutyCalendarPage(DutyCalendarViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Title = _viewModel.PageTitle;
    }

    /// <summary>"DutyCalendarPage?calendar=afternoon" opens Odpolední směny; no parameter is Robotická operativa.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.UseCalendar(query.TryGetValue("calendar", out var value) ? value as string : null);
        Title = _viewModel.PageTitle;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
        _viewModel.LoadCommand.Execute(null);
    }

    protected override void OnDisappearing()
    {
        _viewModel.Detach();
        base.OnDisappearing();
    }

    private static DutyDayItem? ItemOf(object? sender) => (sender as BindableObject)?.BindingContext as DutyDayItem;

    private async Task ShowAsync(string? message)
    {
        if (message is not null)
            await DisplayAlertAsync(PageTitle, message, "OK");
    }

    private async void OnClaimClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item)
            await ShowAsync(await _viewModel.ClaimAsync(item));
    }

    private async void OnReleaseClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        if (item.LeaveWarning.Length > 0
            && !await DisplayAlertAsync("Odepsat se", $"Odepsat se ze dne {item.Date:d. M.}? {item.LeaveWarning}", "Odepsat", "Zpět"))
            return;
        await ShowAsync(await _viewModel.ReleaseAsync(item));
    }

    private async void OnConfirmClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item)
            await ShowAsync(await _viewModel.ConfirmAsync(item));
    }

    private async void OnEndClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item)
            await ShowAsync(await _viewModel.EndNowAsync(item));
    }

    /// <summary>Corrects the recorded end of the operation; an empty answer clears it.</summary>
    private async void OnEditEndClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;

        var initial = item.HasEndedAt ? item.EndedAt : DateTime.Now.ToString("HH:mm");
        var answer = await DisplayPromptAsync($"{item.DayText} — konec poslední anestezie", "Čas ve tvaru HH:mm (prázdné pole čas smaže).", "Uložit", "Zrušit", initialValue: initial, maxLength: 5);
        if (answer is null) return;

        answer = answer.Trim();
        if (answer.Length > 0 && !TimeOnly.TryParseExact(answer, ["H:mm", "HH:mm"], null, System.Globalization.DateTimeStyles.None, out _))
        {
            await ShowAsync("Zadejte čas ve tvaru HH:mm, například 15:30.");
            return;
        }
        await ShowAsync(await _viewModel.SetEndAsync(item, answer));
    }

    private async void OnHeldClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item)
            await ShowAsync(await _viewModel.SetHeldAsync(item, !item.Held));
    }

    private async void OnReportClicked(object? sender, EventArgs e)
        => await Infrastructure.ShellNavigation.GoToAsync($"{nameof(DutyReportPage)}?month={_viewModel.CurrentMonthKey}");

    /// <summary>Admin/Modifier: choose any listed name for the day, or free it.</summary>
    private async void OnEditClicked(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;

        const string free = "Uvolnit den";
        var byLabel = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in _viewModel.People)
            byLabel.TryAdd(name.Trim(), name);

        var choice = await DisplayActionSheetAsync($"{item.DayText} — kdo má službu?", "Zrušit", free, byLabel.Keys.ToArray());
        if (choice is null or "Zrušit") return;
        await ShowAsync(await _viewModel.SetAsync(item, choice == free ? null : byLabel[choice]));
    }

    /// <summary>Admin/Modifier: tie a name from the list to a member (the automatic surname match covers most, this handles the rest).</summary>
    private async void OnPairingClicked(object? sender, EventArgs e)
    {
        DutyPairing? pairing;
        try
        {
            pairing = await _viewModel.GetPairingAsync();
        }
        catch (Exception ex)
        {
            await ShowAsync($"Párování se nepodařilo načíst: {ex.Message}");
            return;
        }
        if (pairing is null) return;

        const string back = "Hotovo";
        while (true)
        {
            var labels = pairing.People.ToDictionary(
                p => $"{(p.Paired ? "✓" : "✗")} {p.Name.Trim()}{(p.PairedTo is null ? string.Empty : " → " + p.PairedTo)}", p => p);
            var picked = await DisplayActionSheetAsync("Jména v kalendáři ↔ členové", back, null, labels.Keys.ToArray());
            if (picked is null or back || !labels.TryGetValue(picked, out var person)) return;

            var memberLabels = pairing.Members.ToDictionary(
                m => m.FormalName is { Length: > 0 } formal && formal != m.DisplayName ? $"{m.DisplayName} ({formal})" : m.DisplayName, m => m);
            const string unpair = "Zrušit spárování";
            var member = await DisplayActionSheetAsync($"„{person.Name.Trim()}“ je…", "Zpět", person.Paired ? unpair : null, memberLabels.Keys.ToArray());
            if (member is null or "Zpět") continue;

            var error = await _viewModel.PairAsync(person.Name, member == unpair ? null : memberLabels[member].DeviceId);
            await ShowAsync(error);
            pairing = await _viewModel.GetPairingAsync() ?? pairing;
        }
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        FileResult? picked;
        try
        {
            picked = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "Vyberte soubor Robotické operativy (.xlsx)",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.WinUI] = new[] { ".xlsx" },
                    [DevicePlatform.Android] = new[] { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
                    [DevicePlatform.iOS] = new[] { "org.openxmlformats.spreadsheetml.sheet" },
                    [DevicePlatform.MacCatalyst] = new[] { "org.openxmlformats.spreadsheetml.sheet" },
                })
            });
        }
        catch (Exception ex)
        {
            await ShowAsync($"Nepodařilo se otevřít výběr souborů: {ex.Message}");
            return;
        }
        if (picked is null) return;

        if (_viewModel.IsImported &&
            !await DisplayAlertAsync(PageTitle, "Obsah kalendáře se nahradí souborem. Potvrzené služby se přepíšou tím, co je v souboru; čekající žádosti o volné dny zůstanou. Pokračovat?", "Importovat", "Zrušit"))
            return;

        await using var stream = await picked.OpenReadAsync();
        var error = await _viewModel.ImportAsync(stream);
        await ShowAsync(error ?? "Kalendář byl nahrán.");
    }

    private async void OnOpenWorkbookClicked(object? sender, EventArgs e)
    {
        if (!await _viewModel.EnsureWorkbookAsync())
        {
            await ShowAsync("Soubor se zatím nepodařilo stáhnout. Zkuste to za chvíli (nebo ho zavřete v Excelu).");
            return;
        }
        try
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest("Robotická operativa", new ReadOnlyFile(DutyCalendarService.LocalWorkbookPath)));
        }
        catch (Exception ex)
        {
            await ShowAsync($"Soubor se nepodařilo otevřít: {ex.Message}");
        }
    }
}
