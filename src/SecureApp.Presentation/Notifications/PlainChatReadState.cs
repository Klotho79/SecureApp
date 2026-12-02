using Microsoft.Maui.Storage;
using SecureApp.Presentation.Profiles;

namespace SecureApp.Presentation.Notifications;

/// <summary>
/// Per-device "how far have I read / been notified" cursors for unencrypted chats (2026-11-21), kept as relay message
/// <c>Seq</c> numbers in Preferences (per profile on a shared PC) — an unencrypted chat has no local database row to hang
/// this on. <c>Read</c> drives the unread dot in the list and "what's new"; <c>Notified</c> makes sure a message raises
/// at most one notification even though the relay can push several times.
/// </summary>
public static class PlainChatReadState
{
    private static string ReadKey(Guid chatId) => ActiveProfile.PrefKey($"plainchat_read_{chatId:N}");
    private static string NotifiedKey(Guid chatId) => ActiveProfile.PrefKey($"plainchat_notified_{chatId:N}");

    public static long GetRead(Guid chatId) => Preferences.Default.Get(ReadKey(chatId), 0L);

    public static long GetNotified(Guid chatId) => Preferences.Default.Get(NotifiedKey(chatId), 0L);

    /// <summary>Only ever moves forward.</summary>
    public static void MarkRead(Guid chatId, long seq)
    {
        if (seq > GetRead(chatId)) Preferences.Default.Set(ReadKey(chatId), seq);
    }

    public static void MarkNotified(Guid chatId, long seq)
    {
        if (seq > GetNotified(chatId)) Preferences.Default.Set(NotifiedKey(chatId), seq);
    }
}
