using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Views;

/// <summary>
/// One admin announcement in a window over the whole app (2026-11-28). The presenter awaits <see cref="Completion"/>;
/// it completes when the person taps "Rozumím" (or presses back, except for a critical one) — the presenter then
/// acknowledges the announcement on the relay and shows the next one.
/// </summary>
public partial class AnnouncementPage : ContentPage
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _isCritical;

    public AnnouncementPage(Announcement announcement, int moreWaiting)
    {
        InitializeComponent();
        _isCritical = announcement.Level == AnnouncementLevel.Critical;

        var (label, color) = announcement.Level switch
        {
            AnnouncementLevel.Critical => ("⛔  DŮLEŽITÉ — VYŽADUJE POZORNOST", Color.FromArgb("#C62828")),
            AnnouncementLevel.Important => ("⚠️  DŮLEŽITÉ OZNÁMENÍ", Color.FromArgb("#B26A00")),
            _ => ("ℹ️  OZNÁMENÍ", Color.FromArgb("#14688A")),
        };
        HeaderBand.BackgroundColor = color;
        LevelLabel.Text = label;
        DateLabel.Text = announcement.CreatedAtUtc.ToLocalTime().ToString("d. M. yyyy H:mm");
        TitleLabel.Text = announcement.Title;
        BodyLabel.Text = announcement.Body;
        if (moreWaiting > 0)
        {
            MoreLabel.Text = $"Po potvrzení čeká ještě {moreWaiting} {(moreWaiting < 5 ? "další oznámení" : "dalších oznámení")}.";
            MoreLabel.IsVisible = true;
        }
        AcknowledgeButton.BackgroundColor = color;
        AcknowledgeButton.TextColor = Colors.White;
    }

    /// <summary>Completes when the person has read it and closed it.</summary>
    public Task Completion => _completion.Task;

    private void OnAcknowledgeClicked(object? sender, EventArgs e) => _completion.TrySetResult();

    // A critical announcement can only be closed with the button; any other one lets the back key do the same.
    protected override bool OnBackButtonPressed()
    {
        if (!_isCritical) _completion.TrySetResult();
        return true;
    }
}
