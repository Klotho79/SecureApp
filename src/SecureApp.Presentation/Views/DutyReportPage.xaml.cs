using SecureApp.Presentation.ViewModels;

namespace SecureApp.Presentation.Views;

public partial class DutyReportPage : ContentPage, IQueryAttributable
{
    private readonly DutyReportViewModel _viewModel;

    public DutyReportPage(DutyReportViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    /// <summary>"DutyReportPage?month=2026-12" opens on that month; no parameter is the current one.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
        => _viewModel.UseMonth(query.TryGetValue("month", out var value) ? value as string : null);

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.LoadCommand.Execute(null);
    }

    private async void OnPrintClicked(object? sender, EventArgs e)
    {
        string? path;
        try
        {
            path = _viewModel.CreatePdf();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(Title, $"PDF se nepodařilo vytvořit: {ex.Message}", "OK");
            return;
        }
        if (path is null) return;

        try
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest("Robotická operativa", new ReadOnlyFile(path)));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(Title, $"PDF se nepodařilo otevřít: {ex.Message}", "OK");
        }
    }
}
