using System.Globalization;
using System.Text;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.ViewModels;

/// <summary>
/// Read-only view of the Oznámení tab/folder tree (2026-11-29): tabs are the top level, folders sit inside them, at most
/// <see cref="MaxDepth"/> levels. Siblings are ordered by their sort number, then by name. Rebuilt from every snapshot.
/// </summary>
public sealed class NoticeTree
{
    /// <summary>Tab → folder → sub-folder. The relay enforces the same limit.</summary>
    public const int MaxDepth = 3;

    private readonly Dictionary<Guid, NoticeSection> _byId;
    private readonly ILookup<Guid?, NoticeSection> _children;

    public NoticeTree(IEnumerable<NoticeSection> sections)
    {
        var all = sections.ToList();
        _byId = all.ToDictionary(s => s.Id);
        _children = all.ToLookup(s => s.ParentId);
    }

    public bool Contains(Guid id) => _byId.ContainsKey(id);

    public NoticeSection? Get(Guid id) => _byId.GetValueOrDefault(id);

    /// <summary>The sections directly under <paramref name="parentId"/> (null = the tabs), in display order.</summary>
    public IReadOnlyList<NoticeSection> Children(Guid? parentId)
        => _children[parentId].OrderBy(s => s.SortOrder).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>1 for a tab, 2 for a folder in it, …; 0 when unknown.</summary>
    public int Depth(Guid id)
    {
        var depth = 0;
        Guid? current = id;
        while (current is { } c && _byId.TryGetValue(c, out var s) && depth <= MaxDepth + 1)
        {
            depth++;
            current = s.ParentId;
        }
        return depth;
    }

    /// <summary>The tab that contains <paramref name="id"/> (itself when it is a tab).</summary>
    public Guid? RootOf(Guid id)
    {
        Guid? current = id;
        Guid? root = null;
        var guard = 0;
        while (current is { } c && _byId.TryGetValue(c, out var s) && guard++ <= MaxDepth + 1)
        {
            root = c;
            current = s.ParentId;
        }
        return root;
    }

    /// <summary>"Léky › Výpadky" — the names from the tab down to <paramref name="id"/>.</summary>
    public string PathText(Guid id)
    {
        var names = new List<string>();
        Guid? current = id;
        var guard = 0;
        while (current is { } c && _byId.TryGetValue(c, out var s) && guard++ <= MaxDepth + 1)
        {
            names.Add(s.Name);
            current = s.ParentId;
        }
        names.Reverse();
        return string.Join(" › ", names);
    }

    /// <summary><paramref name="id"/> and every section below it.</summary>
    public HashSet<Guid> SubtreeIds(Guid id)
    {
        var result = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!result.Add(current)) continue;
            foreach (var child in _children[current])
                stack.Push(child.Id);
        }
        return result;
    }

    /// <summary>How many levels the subtree under (and including) <paramref name="id"/> spans — 1 for a section without folders.</summary>
    public int SubtreeHeight(Guid id)
    {
        var children = _children[id].ToList();
        return 1 + (children.Count == 0 ? 0 : children.Max(c => SubtreeHeight(c.Id)));
    }

    /// <summary>The whole tree in display order with each section's depth (1 = tab) — one flat list the structure screen can indent.</summary>
    public IReadOnlyList<(NoticeSection Section, int Depth)> Flatten()
    {
        var result = new List<(NoticeSection, int)>();
        void Walk(Guid? parent, int depth)
        {
            foreach (var s in Children(parent))
            {
                result.Add((s, depth));
                if (depth < MaxDepth + 1) Walk(s.Id, depth + 1);
            }
        }
        Walk(null, 1);
        return result;
    }

    /// <summary>Lower-case without diacritics, so "vypadek leku" finds "Výpadek léku".</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
}
