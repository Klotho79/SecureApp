using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.ViewModels;

/// <summary>One row of the structure screen: a tab or folder, indented by its depth.</summary>
public sealed record NoticeStructureItem(Guid Id, string Name, int Depth, string Detail, bool CanAddChild, bool CanMoveUp, bool CanMoveDown)
{
    /// <summary>Indent by depth (tab = 0), so the tree reads as a tree.</summary>
    public Thickness Indent => new((Depth - 1) * 22, 0, 0, 0);

    public string Prefix => Depth == 1 ? "🗂" : "📁";
}

/// <summary>A place a tab/folder can be moved to — <see cref="ParentId"/> null = the top level (it becomes a tab).</summary>
public sealed record NoticeMoveTarget(Guid? ParentId, string Label);

/// <summary>
/// Edit the structure of the Oznámení archive (2026-11-29; Admin/Modifier): create, rename, reorder, move and delete tabs and folders
/// (tab → folder → sub-folder). Dialogs live in the page (codebase convention); this class does the work and reloads.
/// Deleting never loses anything — what was inside moves up one level.
/// </summary>
public sealed partial class NoticeStructureViewModel : ObservableObject
{
    private readonly INoticeService _notices;
    private NoticeSnapshot _snapshot = new([], []);
    private NoticeTree _tree = new([]);

    public NoticeStructureViewModel(INoticeService notices)
        => _notices = notices ?? throw new ArgumentNullException(nameof(notices));

    public ObservableCollection<NoticeStructureItem> Rows { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool IsEmpty => Rows.Count == 0 && !IsLoading;

    partial void OnStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            _snapshot = await _notices.GetAsync();
            _tree = new NoticeTree(_snapshot.Sections);
            Rebuild();
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void Rebuild()
    {
        Rows.Clear();
        foreach (var (section, depth) in _tree.Flatten())
        {
            var siblings = _tree.Children(section.ParentId);
            var index = siblings.ToList().FindIndex(s => s.Id == section.Id);
            var own = _snapshot.Notices.Count(n => n.SectionId == section.Id);
            var folders = _tree.Children(section.Id).Count;
            var detail = (folders > 0 ? $"{folders} {Plural(folders, "složka", "složky", "složek")} · " : "") + $"{own} {Plural(own, "oznámení", "oznámení", "oznámení")}";
            Rows.Add(new NoticeStructureItem(section.Id, section.Name, depth, detail,
                CanAddChild: depth < NoticeTree.MaxDepth, CanMoveUp: index > 0, CanMoveDown: index >= 0 && index < siblings.Count - 1));
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static string Plural(int n, string one, string few, string many)
        => n == 1 ? one : n is >= 2 and <= 4 ? few : many;

    public async Task AddAsync(Guid? parentId, string name)
        => await RunAsync(() => _notices.CreateSectionAsync(parentId, name), "Přidáno.");

    public async Task RenameAsync(Guid id, string name)
        => await RunAsync(() => _notices.RenameSectionAsync(id, name), "Přejmenováno.");

    public async Task MoveUpDownAsync(Guid id, bool up)
        => await RunAsync(() => _notices.ReorderSectionAsync(id, up), null);

    public async Task MoveAsync(Guid id, Guid? newParentId)
        => await RunAsync(() => _notices.MoveSectionAsync(id, newParentId), "Přesunuto.");

    public async Task DeleteAsync(Guid id)
        => await RunAsync(() => _notices.DeleteSectionAsync(id), "Smazáno — obsah se přesunul o úroveň výš.");

    /// <summary>What deleting this section will move up one level — for the confirmation text.</summary>
    public (int Folders, int Notices) ContentOf(Guid id)
        => (_tree.Children(id).Count, _snapshot.Notices.Count(n => n.SectionId == id));

    /// <summary>The places <paramref name="id"/> may be moved to: the top level and every section that is not inside it and keeps the tree within 3 levels.</summary>
    public IReadOnlyList<NoticeMoveTarget> MoveTargets(Guid id)
    {
        var current = _tree.Get(id);
        if (current is null) return [];
        var height = _tree.SubtreeHeight(id);
        var inside = _tree.SubtreeIds(id);
        var result = new List<NoticeMoveTarget>();
        if (current.ParentId is not null && height <= NoticeTree.MaxDepth)
            result.Add(new NoticeMoveTarget(null, "Na nejvyšší úroveň (jako záložku)"));
        foreach (var (section, _) in _tree.Flatten())
        {
            if (inside.Contains(section.Id) || section.Id == current.ParentId) continue;
            if (_tree.Depth(section.Id) + height > NoticeTree.MaxDepth) continue;
            result.Add(new NoticeMoveTarget(section.Id, "do: " + _tree.PathText(section.Id)));
        }
        return result;
    }

    public string NameOf(Guid id) => _tree.Get(id)?.Name ?? string.Empty;

    private async Task RunAsync(Func<Task> action, string? doneText)
    {
        try
        {
            StatusText = null;
            await action();
            await LoadAsync();
            if (doneText is not null) StatusText = doneText;
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
    }
}
