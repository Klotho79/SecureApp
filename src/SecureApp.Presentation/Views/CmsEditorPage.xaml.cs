using System.Text;
using System.Text.Json;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.Policies;
using SecureApp.Domain.ValueObjects;
using SecureApp.Presentation.Cms;
using SecureApp.Presentation.Infrastructure;

namespace SecureApp.Presentation.Views;

/// <summary>
/// PC authoring screen for CMS documents (CMS_PLAN.md, phase 2a). The editing surface is a local HTML
/// page in a WebView (<c>Resources/Raw/cms-editor.html</c>); everything that needs the app — file pickers,
/// image variants, media upload, saving — lives here, driven by calling <c>editor.*</c> in the page.
/// Until per-document editor grants exist (phase 2c) anyone allowed to upload to the library may edit.
/// </summary>
public partial class CmsEditorPage : ContentPage, IQueryAttributable
{
    private static readonly (string Label, int Width)[] PreviewSizes =
        [("Plná šířka", 0), ("Telefon 360", 360), ("Telefon 390", 390), ("Telefon 430", 430), ("Tablet 768", 768)];

    private readonly IDocumentRepository _documents;
    private readonly ICryptoService _crypto;
    private readonly ICurrentUserService _currentUser;
    private readonly RolePreviewService _rolePreview;
    private readonly ICmsMediaProvider _mediaProvider;
    private readonly ICmsVideoProcessor _videoProcessor;
    private readonly CmsDocumentSaver _saver;
    private readonly ICmsAnnotationService _annotations;

    private readonly Dictionary<string, PendingCmsMedia> _pending = new();
    private Guid? _localDocumentId;
    private Guid? _assignedDocumentId;
    private string? _assignedTitle;
    private Guid? _pendingAnnotationId;
    private CmsDocument? _original;
    private bool _loaded;
    private bool _saving;
    /// <summary>"Uložit beze změny" was chosen once: do not ask about formatting again in this editor session.</summary>
    private bool _formatDeclined;

    private const string FormatAndSave = "✨ Sformátovat a uložit";
    private const string SaveAsIs = "Uložit beze změny";

    public CmsEditorPage(
        IDocumentRepository documents, ICryptoService crypto, ICurrentUserService currentUser,
        RolePreviewService rolePreview, ICmsMediaProvider mediaProvider, ICmsVideoProcessor videoProcessor, CmsDocumentSaver saver,
        ICmsAnnotationService annotations)
    {
        InitializeComponent();
        _documents = documents;
        _crypto = crypto;
        _currentUser = currentUser;
        _rolePreview = rolePreview;
        _mediaProvider = mediaProvider;
        _videoProcessor = videoProcessor;
        _saver = saver;
        _annotations = annotations;

        PreviewPicker.ItemsSource = PreviewSizes.Select(s => s.Label).ToList();
        PreviewPicker.SelectedIndex = 0;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("documentId", out var value) && Guid.TryParse(value?.ToString(), out var id))
            _localDocumentId = id;
        // "Moje zadání": the document id and title come from the editor grant (CMS_PLAN.md, phase 2c).
        if (query.TryGetValue("assignedDocumentId", out var assigned) && Guid.TryParse(assigned?.ToString(), out var assignedId))
        {
            _assignedDocumentId = assignedId;
            _assignedTitle = query.TryGetValue("assignedTitle", out var t) ? Uri.UnescapeDataString(t?.ToString() ?? "") : null;
        }
        // "Začlenit" z fronty ke schválení (CMS_PLAN.md, phase 5): banner s textem poznámky, žádné automatické promítnutí do textu.
        if (query.TryGetValue("pendingAnnotationId", out var pending) && Guid.TryParse(pending?.ToString(), out var pendingId))
        {
            _pendingAnnotationId = pendingId;
            var quote = query.TryGetValue("pendingAnnotationQuote", out var q) ? Uri.UnescapeDataString(q?.ToString() ?? "") : "";
            var text = query.TryGetValue("pendingAnnotationText", out var t2) ? Uri.UnescapeDataString(t2?.ToString() ?? "") : "";
            PendingAnnotationQuoteLabel.Text = string.IsNullOrEmpty(quote) ? "" : $"„{quote}“";
            PendingAnnotationTextLabel.Text = text;
            PendingAnnotationBanner.IsVisible = true;
        }
    }

    private void OnDismissPendingAnnotationClicked(object? sender, EventArgs e)
    {
        _pendingAnnotationId = null;
        PendingAnnotationBanner.IsVisible = false;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;

        await _currentUser.InitializeAsync();
        var role = _rolePreview.Resolve(_currentUser.Current.Role);
        // An assigned editor (even a Viewer) may open the editor; the relay enforces the actual grant.
        if (_assignedDocumentId is null && !RoleAccessPolicy.IsAllowed(role, RbacAction.AuthorCmsDocument))
        {
            await DisplayAlertAsync("Editor", "Vaše role nemůže vytvářet ani upravovat dokumenty.", "OK");
            await Shell.Current.GoToAsync("..");
            return;
        }

        try
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync("cms-editor.html");
            using var reader = new StreamReader(stream);
            Editor.Source = new HtmlWebViewSource { Html = ApplyThemeAccent(await reader.ReadToEndAsync()) };
        }
        catch (Exception ex)
        {
            SetStatus($"Editor se nepodařilo načíst: {ex.Message}", error: true);
        }
    }

    /// <summary>Overrides cms-editor.html's own hardcoded --acc/--soft CSS variables with the Admin's
    /// current live visual style/palette accent (2026-12-11, user's own ask: a document being written
    /// must not have its own look independent of the rest of the app). Appended as a later, unconditional
    /// &lt;style&gt; rule right before &lt;/head&gt; — CSS cascade order makes it win over both the base
    /// :root rule above it and the @media(prefers-color-scheme:dark) override, with no change to the
    /// file's own light/dark background handling. Only the two accent variables are touched; the editor's
    /// neutral canvas (bg/fg/line/mute) stays the file's own light/dark look, matching how CmsDocumentView
    /// only re-tints accent-coloured elements too.</summary>
    private static string ApplyThemeAccent(string html)
    {
        if (Application.Current is not { } app) return html;
        var accent = app.Resources.TryGetValue("ThemeAccent", out var a) && a is Color ac ? ac : Color.FromArgb("#2563eb");
        var soft = app.Resources.TryGetValue("ThemeAccentSoft", out var s) && s is Color sc ? sc : Color.FromArgb("#eff4ff");
        var overrideStyle = $"<style>:root{{--acc:{ToHex(accent)};--soft:{ToHex(soft)}}}</style>";
        return html.Replace("</head>", overrideStyle + "</head>");
    }

    private static string ToHex(Color c) =>
        $"#{(byte)Math.Round(c.Red * 255):X2}{(byte)Math.Round(c.Green * 255):X2}{(byte)Math.Round(c.Blue * 255):X2}";

    private async void OnEditorNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (_loaded || e.Result != WebNavigationResult.Success) return;
        _loaded = true;

        try
        {
            if (_assignedDocumentId is { } assigned)
                await LoadAssignmentAsync(assigned, _assignedTitle ?? "Nový dokument");
            else if (_localDocumentId is { } id)
                await LoadExistingAsync(id);
        }
        catch (Exception ex)
        {
            SetStatus($"Dokument se nepodařilo otevřít: {ex.Message}", error: true);
        }
    }

    private async Task LoadExistingAsync(Guid id)
    {
        SetStatus("Načítám dokument…");
        var document = await _documents.GetByIdAsync(id) ?? throw new InvalidOperationException("Dokument nenalezen.");
        var plaintext = await _crypto.DecryptAsync(document.EncryptedContent);
        _original = JsonSerializer.Deserialize<CmsDocument>(plaintext, CmsDocumentSaver.Json)
            ?? throw new InvalidOperationException("Dokument má neplatný obsah.");
        await ShowOriginalAsync();
    }

    /// <summary>Opens an assignment: continues the latest server draft when one exists, otherwise starts an empty document with the assigned title.</summary>
    private async Task LoadAssignmentAsync(Guid documentId, string title)
    {
        SetStatus("Načítám zadání…");
        _original = await _saver.LoadLatestAsync(documentId);
        if (_original is not null)
        {
            await ShowOriginalAsync();
            return;
        }

        await RunJsAsync($"editor.load({Js(JsonSerializer.Serialize(new { title, blocks = Array.Empty<object>() }, CmsDocumentSaver.Json))})");
        SetStatus(string.Empty);
    }

    private async Task ShowOriginalAsync()
    {
        if (_original is null) return;

        foreach (var (mediaId, media) in _original.Media.Where(m => m.Value.Kind == "image"))
        {
            try
            {
                var path = await _mediaProvider.GetImagePathAsync(media, 960);
                if (path is null) continue;
                var bytes = await File.ReadAllBytesAsync(path);
                await RunJsAsync($"editor.addPreview({Js(mediaId)}, {Js("data:image/jpeg;base64," + Convert.ToBase64String(bytes))})");
            }
            catch (Exception ex)
            {
                AppLog.Error("CmsEditor.Load", $"preview of {mediaId} failed", ex);
            }
        }

        var model = JsonSerializer.Serialize(new { title = _original.Title, blocks = _original.Blocks }, CmsDocumentSaver.Json);
        await RunJsAsync($"editor.load({Js(model)})");
        SetStatus(string.Empty);
    }

    private async void OnInsertImageClicked(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.PickAsync(new PickOptions { PickerTitle = "Vyberte obrázek", FileTypes = FilePickerFileType.Images });
            if (file is null) return;

            await using var source = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer);
            var bytes = buffer.ToArray();

            var prepared = await Task.Run(() => CmsImageProcessor.Prepare(bytes));
            var id = "m-" + Guid.NewGuid().ToString("N")[..8];
            _pending[id] = new PendingCmsMedia("image", file.FileName, "image/jpeg", Bytes: bytes);

            var url = "data:image/jpeg;base64," + Convert.ToBase64String(prepared.PreviewJpeg);
            await RunJsAsync($"editor.insertImage({Js(id)}, {Js(url)}, {prepared.AspectRatio.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
        }
        catch (Exception ex)
        {
            SetStatus($"Obrázek se nepodařilo vložit: {ex.Message}", error: true);
        }
    }

    private async void OnInsertVideoClicked(object? sender, EventArgs e)
    {
        try
        {
            var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                [DevicePlatform.WinUI] = [".mp4", ".m4v", ".mov", ".webm"],
                [DevicePlatform.Android] = ["video/*"],
                [DevicePlatform.iOS] = ["public.movie"],
                [DevicePlatform.MacCatalyst] = ["public.movie"],
            });
            var file = await FilePicker.PickAsync(new PickOptions { PickerTitle = "Vyberte video", FileTypes = types });
            if (file is null) return;

            var progress = new Progress<string>(m => SetStatus(m));
            var processed = await _videoProcessor.ProcessAsync(file.FullPath, progress);

            var id = "m-" + Guid.NewGuid().ToString("N")[..8];
            _pending[id] = new PendingCmsMedia("video", file.FileName, "video/mp4", FilePath: processed.OutputPath);

            var posterId = id + "-poster";
            _pending[posterId] = new PendingCmsMedia("image", Path.GetFileNameWithoutExtension(file.FileName) + "-poster.jpg", "image/jpeg", Bytes: processed.PosterJpeg);

            var posterUrl = "data:image/jpeg;base64," + Convert.ToBase64String(processed.PosterJpeg);
            var aspect = processed.AspectRatio.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await RunJsAsync($"editor.insertVideo({Js(id)}, {Js(file.FileName)}, {aspect}, {Js(posterId)}, {Js(posterUrl)}, {processed.DurationSec})");
            SetStatus("Video překódováno a vloženo.");
        }
        catch (Exception ex)
        {
            SetStatus($"Video se nepodařilo vložit: {ex.Message}", error: true);
        }
    }

    private async void OnPreviewChanged(object? sender, EventArgs e)
    {
        if (!_loaded || PreviewPicker.SelectedIndex < 0) return;
        await RunJsAsync($"editor.setPreview({PreviewSizes[PreviewPicker.SelectedIndex].Width})");
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if (_saving) return;
        _saving = true;
        SaveButton.IsEnabled = false;
        try
        {
            // User 2026-11-15: "dokument neni sformatovan, asi pred ulozenim dej tlacitko sformatovat". Text pasted
            // from Word before smart paste is one run-on paragraph and the toolbar button went unnoticed, so the
            // offer comes at the moment of saving. Uložit only stores a draft; the result is visible right away.
            if (!_formatDeclined
                && int.TryParse((await RunJsAsync("editor.structureCount()"))?.Trim('"'), out var unformatted)
                && unformatted > 0)
            {
                var choice = await DisplayActionSheetAsync(
                    "Část textu není rozdělená na nadpisy a odrážky (typicky text vložený z Wordu). Sformátovat ji před uložením?",
                    "Zpět", null, FormatAndSave, SaveAsIs);
                if (choice == FormatAndSave) await RunJsAsync("editor.restructure()");
                else if (choice == SaveAsIs) _formatDeclined = true;
                else return;
            }

            var encoded = (await Editor.EvaluateJavaScriptAsync("editor.getJson()"))?.Trim('"');
            if (string.IsNullOrEmpty(encoded)) throw new InvalidOperationException("Editor nevrátil žádná data.");
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));

            var progress = new Progress<string>(m => SetStatus(m));
            var saved = await _saver.SaveAsync(json, _original, _localDocumentId, _pending, progress, _assignedDocumentId);

            _localDocumentId = saved.Id;
            _pending.Clear();
            _original = JsonSerializer.Deserialize<CmsDocument>(await _crypto.DecryptAsync(saved.EncryptedContent), CmsDocumentSaver.Json);
            var stageOk = _saver.LastStageError is null;
            SetStatus(_saver.LastStageError is { } stageError
                ? $"Uloženo jen v tomto počítači ({DateTime.Now:HH:mm:ss}) — koncept na server se nepodařilo uložit: {stageError}"
                : $"Uloženo jako koncept ({DateTime.Now:HH:mm:ss}). Čtenáři ho uvidí po „Odeslat ke schválení“ a schválení.",
                error: !stageOk);
            SubmitButton.IsEnabled = stageOk && _original is not null;

            // Fáze 5: jen když se koncept opravdu uložil na server a redaktor přišel z fronty ke schválení.
            if (stageOk && _pendingAnnotationId is { } annotationId && _original is not null)
            {
                try
                {
                    await _annotations.ModerateAsync(annotationId, "incorporated", null, _original.VersionId);
                    _pendingAnnotationId = null;
                    PendingAnnotationBanner.IsVisible = false;
                    SetStatus("Uloženo a poznámka je označena jako začleněná.");
                }
                catch (Exception ex)
                {
                    SetStatus($"Dokument je uložen, ale poznámku se nepodařilo označit jako začleněnou: {ex.Message}", error: true);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("CmsEditor.Save", "save failed", ex);
            SetStatus($"Uložení se nezdařilo: {ex.Message}", error: true);
        }
        finally
        {
            _saving = false;
            SaveButton.IsEnabled = true;
        }
    }

    private async void OnSubmitClicked(object? sender, EventArgs e)
    {
        if (_original is null) return;
        if (!await DisplayAlertAsync("Odeslat ke schválení", "Dokument půjde ke schválení a po schválení ho uvidí ostatní. Pokračovat?", "Odeslat", "Zrušit")) return;
        SubmitButton.IsEnabled = false;
        try
        {
            await _saver.SubmitForReviewAsync(_original.DocumentId);
            SetStatus("Odesláno ke schválení.");
        }
        catch (Exception ex)
        {
            AppLog.Error("CmsEditor.Submit", "submit failed", ex);
            SetStatus($"Odeslání se nezdařilo: {ex.Message}", error: true);
            SubmitButton.IsEnabled = true;
        }
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        if (!await DisplayAlertAsync("Zavřít editor", "Neuložené změny budou ztraceny. Zavřít?", "Zavřít", "Zůstat")) return;
        await Shell.Current.GoToAsync("..");
    }

    private Task<string?> RunJsAsync(string script) => Editor.EvaluateJavaScriptAsync(script);

    /// <summary>
    /// A JS expression that evaluates to <paramref name="value"/>. On Windows, MAUI wraps every
    /// EvaluateJavaScriptAsync script in <c>eval('…')</c> and escapes only single quotes, so the
    /// backslashes of a JSON string literal (<c>\"</c>, <c>\n</c>) were consumed on the way and the
    /// inner call died with a swallowed SyntaxError. That is why "📝 Upravit" opened every existing
    /// document EMPTY on the PC (found 2026-11-14). Base64 has no quotes or backslashes, so it passes
    /// through intact; the page decodes it as UTF-8.
    /// </summary>
    private static string Js(string value) =>
        $"decodeURIComponent(escape(atob(\"{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}\")))";

    private void SetStatus(string message, bool error = false)
    {
        StatusLabel.Text = message;
        StatusLabel.TextColor = error ? Colors.IndianRed : Colors.Gray;
    }
}
