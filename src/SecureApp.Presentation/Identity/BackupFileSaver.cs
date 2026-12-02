namespace SecureApp.Presentation.Identity;

/// <summary>
/// Puts a backup file where the person can actually find it: the public "Stažené" (Downloads) folder
/// (2026-11-23, user: the account backup "se nestáhla a chtěla se otevřít v nesmyslných programech").
/// The old flow wrote the file to the app's private cache and opened the Android share sheet, which lists every
/// app that accepts a JSON file but has no "save to device" target, and the cache path named in the status
/// text is unreachable for the user.
///
/// Android 10+ : MediaStore.Downloads (no storage permission needed; a same-named file gets "(1)" appended).
/// Windows     : the user's Downloads folder, de-duplicated by name.
/// Anything else (Android 7–9): returns null and the caller falls back to the share sheet.
/// </summary>
internal static class BackupFileSaver
{
    /// <returns>A short, human-readable location ("Stažené/name.json"), or null when saving here is not possible.</returns>
    public static async Task<string?> SaveToDownloadsAsync(string fileName, byte[] content, string mimeType, CancellationToken ct = default)
    {
#if ANDROID
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return null;
        return await Task.Run(() =>
        {
            var resolver = Android.App.Application.Context.ContentResolver;
            if (resolver is null) return null;

            var values = new Android.Content.ContentValues();
            values.Put(Android.Provider.MediaStore.IMediaColumns.DisplayName, fileName);
            values.Put(Android.Provider.MediaStore.IMediaColumns.MimeType, mimeType);
            values.Put(Android.Provider.MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryDownloads);
            values.Put(Android.Provider.MediaStore.IMediaColumns.IsPending, 1);

            var uri = resolver.Insert(Android.Provider.MediaStore.Downloads.ExternalContentUri!, values);
            if (uri is null) return null;
            try
            {
                using (var stream = resolver.OpenOutputStream(uri))
                {
                    if (stream is null) throw new IOException("Soubor se nepodařilo otevřít k zápisu.");
                    stream.Write(content, 0, content.Length);
                    stream.Flush();
                }
                var done = new Android.Content.ContentValues();
                done.Put(Android.Provider.MediaStore.IMediaColumns.IsPending, 0);
                resolver.Update(uri, done, null, null);
                return $"Stažené/{fileName}";
            }
            catch
            {
                try { resolver.Delete(uri, null, null); } catch { /* best-effort cleanup of the half-written entry */ }
                throw;
            }
        }, ct).ConfigureAwait(false);
#elif WINDOWS
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(dir);
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var path = Path.Combine(dir, fileName);
        for (var i = 1; File.Exists(path); i++) path = Path.Combine(dir, $"{name} ({i}){ext}");
        await File.WriteAllBytesAsync(path, content, ct).ConfigureAwait(false);
        return path;
#else
        await Task.CompletedTask;
        return null;
#endif
    }
}
