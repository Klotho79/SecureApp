namespace SecureApp.Presentation.Infrastructure;

/// <summary>
/// Which kinds of chat this device offers (2026-11-21, user's own call). The Chaty tab exists everywhere, but only a phone
/// holds an end-to-end encrypted identity — PC/Mac (Windows, MacCatalyst) get the unencrypted chat only, which lives on the
/// relay and so works on every device of a person. Plain .NET checks on purpose (no MAUI types), so view models can use it.
/// </summary>
public static class ChatPlatform
{
    public static bool IsEncryptedChatSupported => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
}
