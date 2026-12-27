using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using SecureApp.Domain.Policies;
using SecureApp.Relay;
using WireFrame = SecureApp.Domain.ValueObjects.WireFrame;

var builder = WebApplication.CreateBuilder(args);

var adminSecret = builder.Configuration["SECUREAPP_RELAY_ADMIN_SECRET"]
    ?? throw new InvalidOperationException("SECUREAPP_RELAY_ADMIN_SECRET must be set (environment variable or configuration) — the relay refuses to start without it, rather than silently allow unauthenticated admin access.");

// Gap between two queued frames when a reconnecting device's outbox is flushed — see the /ws handler.
var outboxFlushPacing = TimeSpan.FromMilliseconds(75);

// New-member WireGuard onboarding (2026-09-23, user's own ask: a brand-new member has no network
// access at all yet, so SecureApp's own admin secret can gate the CALL to this endpoint, but the
// actual wg-easy credential stays Pi-internal — never sent to/stored on any phone. Both optional:
// this endpoint 404s if either is missing, rather than the whole relay refusing to start (unlike
// adminSecret above) — WireGuard onboarding is a nice-to-have on top of the relay's real job, not
// something every deployment of this relay necessarily has wg-easy for.
var wgEasyUrl = builder.Configuration["SECUREAPP_WGEASY_URL"];
var wgEasyPassword = builder.Configuration["SECUREAPP_WGEASY_PASSWORD"];

// Public-HTTPS security audit (2026-11-03) — see CreateActivationRequestRequest's own remarks. Optional:
// null/unset leaves /activation/request exactly as open as it always was, for an existing VPN-only
// deployment that never set this. Set it before putting the relay on the public internet.
var appBuildSecret = builder.Configuration["SECUREAPP_APP_BUILD_SECRET"];

// Same audit: /self-register only REQUIRES a recovery token when this is "true". Devices registered before
// the token existed have none until they fetch one (POST /me/recovery-token, done by the app on its next
// sweep) — enforcing earlier would stop exactly those devices from healing themselves. Turn it on only
// once every device has a token, and before the relay is reachable from the public internet.
var requireRecoveryToken = string.Equals(builder.Configuration["SECUREAPP_REQUIRE_RECOVERY_TOKEN"], "true", StringComparison.OrdinalIgnoreCase);

// 2026-11-22 (Verze B): a further device of an already-known e-mail is approved on the spot only when it proves it knows
// the account password (AccountProof, see POST /activation/request). ON by default — the 2026-11-21 "e-mail alone is
// enough" shortcut let anyone who learned a member's e-mail join as them. Set SECUREAPP_REQUIRE_ACCOUNT_PROOF=false to
// restore the old behaviour (an emergency switch, not a setting to live with).
var requireAccountProof = !string.Equals(builder.Configuration["SECUREAPP_REQUIRE_ACCOUNT_PROOF"], "false", StringComparison.OrdinalIgnoreCase);

// PILOT (2026-10-31, VPN_EMBED_PLAN.md) - vestavěný tunel (appka si sama vyžádá/zapne WireGuard,
// viz /device/wireguard/config níže) nikdy neběžel na reálném zařízení. Uživatelovo rozhodnutí:
// nejdřív jen "Zařízení S23+ uživatele Vilém" (6b4bf8e9-131b-4304-8368-c831a32c5a2b, zjištěno
// 2026-10-31 read-only dotazem na devices table), dokud se nepotvrdí stabilní. Smazat tuhle
// množinu (a dát endpoint všem autentizovaným zařízením) po ověření na S23+.
// 2026-11-01: + DESKTOP-F8AS2U6 (744abac3-8f75-4db9-8ac3-ceba65bdf0f5, vývojové PC) jako pilot Windows tunelu.
var wireGuardTunnelPilotDeviceIds = new HashSet<Guid>
{
    Guid.Parse("6b4bf8e9-131b-4304-8368-c831a32c5a2b"),
    Guid.Parse("744abac3-8f75-4db9-8ac3-ceba65bdf0f5"),
    // 2026-11-02, uživatel: "nový klient Machat i Faltus se nepropisuje tunel a mně jo" - Petr (S25) a Libor (nové zařízení).
    Guid.Parse("c1b2f0ab-b6c9-4b20-a86b-94cac376b13c"),
    Guid.Parse("9757f6bd-7c1e-4b71-808e-8fc03396d750"),
};

var port = builder.Configuration["SECUREAPP_RELAY_PORT"] ?? "8080";

// Public HTTPS (2026-11-03, see CHANGELOG.md): an optional second listener with a self-signed certificate
// for the relay's static public IP (no domain, so no Certificate Transparency entry); the app pins its
// public key. Only started when the pfx and its password exist, so a relay without them is unchanged.
// Setting Kestrel endpoints explicitly makes UseUrls ignored, hence the plain listener is declared below too.
var httpsPort = builder.Configuration["SECUREAPP_RELAY_HTTPS_PORT"] ?? "8443";
var tlsPfxPath = builder.Configuration["SECUREAPP_RELAY_TLS_PFX"] ?? "/data/tls/relay.pfx";
var tlsPassword = builder.Configuration["SECUREAPP_RELAY_TLS_PASSWORD"];
System.Security.Cryptography.X509Certificates.X509Certificate2? tlsCertificate = null;
if (!string.IsNullOrEmpty(tlsPassword) && File.Exists(tlsPfxPath))
    tlsCertificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(tlsPfxPath, tlsPassword);

// Kestrel's own default request-body cap (~28.6 MB) would silently reject a larger shared-library
// upload (a multi-page scanned PDF can easily exceed that) with no code on either side actually
// being wrong — this only ever showed up as a mysterious failure on a big file. Raised, not
// removed: an explicit cap still protects the Pi's own (limited, non-redundant) disk from an
// unbounded upload, it's just sized for a realistic clinical document rather than Kestrel's
// generic default. 200 MB comfortably covers even a large scanned/multi-page PDF.
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 200 * 1024 * 1024;
    options.ListenAnyIP(int.Parse(port));
    if (tlsCertificate is not null)
        options.ListenAnyIP(int.Parse(httpsPort), listen => listen.UseHttps(tlsCertificate));
});

// Same directory RelayDatabase resolves SECUREAPP_RELAY_DB_PATH into (the mounted /data volume in
// production) — reused here rather than introducing a second env var, since the marker just needs
// to land somewhere that survives a container restart and is visible to a host-side watcher.
// Public download page (2026-09-10) — deliberately the ONE unauthenticated, no-device-credential
// surface on this relay besides /health: a brand-new person has neither a device secret nor an
// admin secret yet, so anything gating this would be a chicken-and-egg problem. Bounded exposure
// the same way /health already is — this relay is never reachable outside the LAN/VPN in the first
// place (see docker-compose.yml's own remarks), so "public" here means "anyone already on the
// network", not the actual public internet. Files are read live from disk on every request (not
// baked into the container image), so publishing a new build is just overwriting the file on the
// Pi — no relay rebuild/redeploy needed for that alone.
var downloadsDir = builder.Configuration["SECUREAPP_RELAY_DOWNLOADS_DIR"]
    ?? Path.Combine(Path.GetDirectoryName(builder.Configuration["SECUREAPP_RELAY_DB_PATH"]) is { Length: > 0 } downloadsBaseDir ? downloadsBaseDir : AppContext.BaseDirectory, "downloads");
Directory.CreateDirectory(downloadsDir);

var deployMarkerPath = Path.Combine(
    Path.GetDirectoryName(builder.Configuration["SECUREAPP_RELAY_DB_PATH"]) is { Length: > 0 } dbDir ? dbDir : AppContext.BaseDirectory,
    "deploy-requested");

builder.Services.AddSingleton<RelayDatabase>();
builder.Services.AddSingleton<ConnectionRegistry>();
// Only does anything once wg-easy is actually configured (same tolerance as /admin/wireguard/clients
// itself) — see WireGuardOnboardingSweepService's own remarks.
builder.Services.AddHostedService(sp => new WireGuardOnboardingSweepService(sp.GetRequiredService<RelayDatabase>(), wgEasyUrl, wgEasyPassword));
// Every sál goes back to "Volno" after local midnight (user's ask 2026-11-10) — see the service's own remarks.
builder.Services.AddHostedService<RoomStatusMidnightResetService>();

// Rate limiting (2026-11-03, public-HTTPS security audit) — until now nothing here limited how often a
// caller could try an admin secret, an invite/pickup code or an identity-backup lookup key, because only
// someone already on the LAN/VPN could reach it. Per client IP, in three tiers, one partitioned limiter
// instead of a policy on each of the ~70 routes:
//   - private/loopback addresses (LAN, the wg-easy peers) are not limited at all — exactly as before;
//   - "strict" (20/min): the unauthenticated credential-minting and code-redeeming routes, where a
//     guess costs the attacker nothing;
//   - "admin" (30/min): every /admin/* route (the shared X-Admin-Secret is the only gate on those);
//   - everything else 1200/min — generous on purpose, many hospital devices can share one public NAT address.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var ip = context.Connection.RemoteIpAddress;
        if (ip is null || IsPrivateOrLoopback(ip))
            return RateLimitPartition.GetNoLimiter("trusted");

        var path = context.Request.Path.Value ?? string.Empty;
        var (tier, permits) =
            IsStrictRateLimitedPath(path) ? ("strict", 20) :
            path.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase) ? ("admin", 30) :
            ("general", 1200);

        return RateLimitPartition.GetFixedWindowLimiter($"{tier}:{ip}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });
});

var app = builder.Build();

app.UseRateLimiter();

app.Services.GetRequiredService<RelayDatabase>().Initialize();
// Frames queued for devices that no longer exist (2026-10-23): ~90 had collected since September.
app.Logger.LogInformation("Pruned {Count} outbox frames for unknown devices", app.Services.GetRequiredService<RelayDatabase>().PruneOutboxForUnknownDevices());
app.UseWebSockets();

app.MapGet("/health", () => Results.Ok());

// Admin's private "Domácí AI" (2026-11-10): the phone reaches the LM Studio on the home PC through here — see HomeAiProxy.
app.MapHomeAiProxy(builder.Configuration["SECUREAPP_HOMEAI_UPSTREAM"] ?? "http://192.168.50.8:11234");

// A new member is walked through this in person, out loud, while their WireGuard tunnel is being
// handed over — so the address has to be short enough to dictate and type without a QR code in the
// loop. Bare "192.168.50.8:8080" is about as short as this gets; without this redirect it returns
// a bare 404 and looks broken. Permanent (301) would be cached by the browser forever, which would
// make a future root page impossible to introduce, so this is a plain 302.
app.MapGet("/", () => Results.Redirect("/download", permanent: false));

app.MapGet("/download", () =>
{
    var androidPath = Path.Combine(downloadsDir, "secureapp-android.apk");
    var androidAvailable = File.Exists(androidPath);
    var androidSize = androidAvailable ? FormatMegabytes(androidPath) : null;

    var windowsPath = Path.Combine(downloadsDir, "secureapp-windows-portable.zip");
    var windowsAvailable = File.Exists(windowsPath);
    var windowsSize = windowsAvailable ? FormatMegabytes(windowsPath) : null;

    // New-PC onboarding (2026-10-07, user's own ask after fighting the WireGuard GUI's tunnel-name
    // validation on "PC v praci") — one .bat someone can download and double-click; it self-fetches
    // new-pc-onboarding.ps1 from /download/onboarding.ps1 every run, so re-uploading the .ps1 here
    // alone (same manual scp hand-off as the Windows zip, no redeploy needed) keeps every already-
    // distributed copy of the .bat current without re-sending it. See relay/ops/README.md.
    var onboardingBatPath = Path.Combine(downloadsDir, "new-pc-onboarding.bat");
    var onboardingAvailable = File.Exists(onboardingBatPath) && File.Exists(Path.Combine(downloadsDir, "new-pc-onboarding.ps1"));

    // No-admin install (2026-11-19, user's own ask after typing the URL by hand on a work PC) — same
    // manual-scp hand-off pattern as the two onboarding files above, just never elevates: no WireGuard,
    // no UAC, everything goes into %LOCALAPPDATA%\SecureApp. See relay/ops/install-no-admin.ps1.
    var noAdminBatPath = Path.Combine(downloadsDir, "install-no-admin.bat");
    var noAdminAvailable = File.Exists(noAdminBatPath) && File.Exists(Path.Combine(downloadsDir, "install-no-admin.ps1"));

    return Results.Content(DownloadPageHtml(androidAvailable, androidSize, windowsAvailable, windowsSize, onboardingAvailable, noAdminAvailable), "text/html; charset=utf-8");
});

app.MapGet("/download/android", (string? channel) =>
{
    var path = ChannelPathOrStable(downloadsDir, "secureapp-android", "apk", channel);
    if (!File.Exists(path))
        return Results.NotFound("Android verze zatím není nahraná.");

    // Suggested filename carries the version (2026-10-12, user's own ask) — without it every manual
    // download from /download lands as the same generic "SecureApp.apk", so a browser's download
    // history/folder can't tell two releases apart without opening the file.
    var versionName = ReadVersionName(ChannelPathOrStable(downloadsDir, "secureapp-android.version", "json", channel));
    var downloadName = versionName is null ? "SecureApp.apk" : $"SecureApp-{versionName}.apk";

    // enableRangeProcessing: the client's foreground-service downloader resumes an interrupted
    // download with a `Range: bytes=<already-have>-` request (2026-09-24, user's own ask: a failed
    // update must not re-download from scratch and waste mobile data). The physical-file overload
    // both honours that (206 Partial Content) and streams from disk instead of loading the whole
    // ~64 MB APK into memory per request, which the old byte[] overload did.
    return Results.File(path, "application/vnd.android.package-archive", downloadName, enableRangeProcessing: true);
});

// Windows portable build (2026-10-02, user's own ask: a second PC with no admin rights can't install
// the .NET Desktop Runtime / Windows App SDK Runtime a framework-dependent build needs — see the
// Presentation csproj's own remarks on the matching SelfContained switch). Also the file the in-app
// Windows updater itself downloads (2026-10-12, see /download/windows/version + INativeAppInstaller's
// Windows implementation) — not just a manual-install artifact anymore.
app.MapGet("/download/windows", (string? channel) =>
{
    var path = ChannelPathOrStable(downloadsDir, "secureapp-windows-portable", "zip", channel);
    if (!File.Exists(path))
        return Results.NotFound("Windows verze zatím není nahraná.");

    // Suggested filename carries the version, same reasoning as /download/android above.
    var versionName = ReadVersionName(ChannelPathOrStable(downloadsDir, "secureapp-windows.version", "json", channel));
    var downloadName = versionName is null ? "SecureApp-Windows-portable.zip" : $"SecureApp-Windows-{versionName}.zip";

    return Results.File(path, "application/zip", downloadName, enableRangeProcessing: true);
});

// New-PC onboarding (2026-10-07) — same manual-scp hand-off as /download/windows above, not a
// routine release channel. Two files: the .bat someone actually downloads/runs, and the .ps1 it
// self-fetches from the SIBLING route below every time it runs, so a single already-distributed
// copy of the .bat always picks up whatever's newest here without being re-sent.
app.MapGet("/download/onboarding", () =>
{
    var path = Path.Combine(downloadsDir, "new-pc-onboarding.bat");
    if (!File.Exists(path))
        return Results.NotFound("Onboarding skript zatím není nahraný.");

    return Results.File(path, "application/octet-stream", "new-pc-onboarding.bat");
});

app.MapGet("/download/onboarding.ps1", () =>
{
    var path = Path.Combine(downloadsDir, "new-pc-onboarding.ps1");
    if (!File.Exists(path))
        return Results.NotFound("Onboarding skript zatím není nahraný.");

    return Results.File(path, "application/octet-stream", "new-pc-onboarding.ps1");
});

// Code-prefilled onboarding .bat (2026-10-08, user's own ask: "to fakt nebude nikdo dělat opisovat
// 20 mistny kod do pocitace" — nobody will actually type a 20-char code into a PC). One link does
// everything the plain /download/onboarding + typed-code flow used to need two steps for: this
// serves the SAME .bat template with the pickup code already baked in as a default, so a
// double-click needs zero typing. Public, same exposure class as every other /download/* route —
// it doesn't expose anything a holder of the code couldn't already get via the typed-code path,
// since the code itself (not this route) is still the only thing that's one-time/expiring; this
// route only PEEKS validity (IsWireGuardPickupCodeValid, never consumes) so a stale/already-used
// link fails immediately with a clear message instead of silently handing out a .bat that would
// only fail later when new-pc-onboarding.ps1 actually tries to redeem the code.
app.MapGet("/download/onboarding/{code}", (string code, RelayDatabase db) =>
{
    if (!db.IsWireGuardPickupCodeValid(code))
        return Results.NotFound("Odkaz už není platný (kód byl použitý nebo mu vypršela platnost).");

    var path = Path.Combine(downloadsDir, "new-pc-onboarding.bat");
    if (!File.Exists(path))
        return Results.NotFound("Onboarding skript zatím není nahraný.");

    // Inject right after the existing `set "CODE=%~1"` line: a CLI-arg override (power-user/admin
    // use) still wins since it runs first; this only fills CODE when no arg was given, which also
    // means the existing interactive `set /p` prompt further down never fires (CODE is non-empty).
    var template = File.ReadAllText(path);
    const string anchor = "set \"CODE=%~1\"";
    if (!template.Contains(anchor))
        return Results.Problem("Onboarding .bat šablona neobsahuje očekávaný CODE marker — nelze vložit kód.", statusCode: 500);

    var customized = template.Replace(anchor, $"{anchor}\nif \"%CODE%\"==\"\" set \"CODE={code}\"");
    var bytes = System.Text.Encoding.UTF8.GetBytes(customized);
    return Results.File(bytes, "application/octet-stream", "new-pc-onboarding.bat");
});

// Generic ops-file upload (2026-10-07) — downloadsDir is root-owned (the container writes it, same
// as data/ generally), so a plain `scp` as dvorakv1 gets "Permission denied"; this lets the
// CONTAINER itself (running as root) write there instead, same admin-secret gate as every other
// /admin/* route. `name` is a bare filename only — never a path, no traversal — written directly
// under downloadsDir. Used for new-pc-onboarding.bat/.ps1 and anything similar in the future, so
// this doesn't need a dedicated endpoint per file the way Android/Windows already have.
app.MapPost("/admin/upload/ops", async (HttpRequest request, string name) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    if (!IsSafeFileName(name))
        return Results.BadRequest("Invalid 'name'.");

    var path = Path.Combine(downloadsDir, name);
    await WriteFileAtomicAsync(path, stream => request.Body.CopyToAsync(stream));

    return Results.Ok(new { uploaded = true, name, sizeBytes = new FileInfo(path).Length });
});

// Serves anything /admin/upload/ops put into downloadsDir (2026-10-12, user's own ask: "na relay
// potrebuji aby bylo k dispozici vse k fungovani apky na pc" — the .NET Desktop Runtime / Windows
// App SDK Runtime installers a framework-dependent Windows build needs, see this file's own remarks
// above /download/windows). Public, same exposure class as every other /download/* route — same
// `name` safety checks as the matching upload endpoint. Range-enabled since these installers run to
// tens of MB, same reasoning as /download/android's own enableRangeProcessing.
app.MapGet("/download/ops/{name}", (string name) =>
{
    if (!IsSafeFileName(name))
        return Results.BadRequest("Invalid 'name'.");

    var path = Path.Combine(downloadsDir, name);
    if (!File.Exists(path))
        return Results.NotFound($"'{name}' zatím není nahráno.");

    var contentType = Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase) ? "application/zip" : "application/octet-stream";
    return Results.File(path, contentType, name, enableRangeProcessing: true);
});

// Self-update (2026-09-23) — the in-app update check reads this; unauthenticated, same reasoning
// as /download itself (a device that's already this far along already has the app, but checking
// "is there something newer" shouldn't need a device credential either — it's the same "anyone
// already on the network" exposure /health and /download already accept).
app.MapGet("/download/android/version", (string? channel) => ServeJsonFile(ChannelPathOrStable(downloadsDir, "secureapp-android.version", "json", channel)));

// Self-update, Windows side (2026-10-12, mirrors /download/android/version above) — the in-app
// update check on a Windows device reads THIS, not the Android one; before this existed, UpdateService
// always queried the Android manifest regardless of platform, so a Windows device compared its own
// build number against the ANDROID release and, even when it detected a newer version, had no actual
// installer to hand off to (see INativeAppInstaller's Windows implementation for that other half).
app.MapGet("/download/windows/version", (string? channel) => ServeJsonFile(ChannelPathOrStable(downloadsDir, "secureapp-windows.version", "json", channel)));

// Delta updates (2026-10-14, user's own ask: avoid re-downloading the whole ~170MB portable build
// for a small change). Path→sha256 for every file in the CURRENT secureapp-windows-portable.zip,
// computed once at upload time (see /admin/upload/windows below) rather than per-request. Absent
// until the first post-feature upload (e.g. right after this itself ships) — the client treats a
// 404 here as "no delta support yet" and falls back to the unconditional full /download/windows,
// so an older zip with no matching manifest is never a hard failure.
app.MapGet("/download/windows/manifest", (string? channel) => ServeJsonFile(ChannelPathOrStable(downloadsDir, "secureapp-windows.manifest", "json", channel)));

// Returns a small zip containing only the requested files, read directly out of the already-stored
// full zip (ZipArchiveEntry.Open on a name match — never touches the filesystem with the client's
// own input, so there's no path-traversal surface here despite Paths being client-supplied).
// Deliberately intersected against the manifest's own known file list rather than trusted outright.
app.MapPost("/download/windows/delta", async (WindowsDeltaRequest body, string? channel) =>
{
    var zipPath = ChannelPathOrStable(downloadsDir, "secureapp-windows-portable", "zip", channel);
    var manifestPath = ChannelPathOrStable(downloadsDir, "secureapp-windows.manifest", "json", channel);
    if (!File.Exists(zipPath) || !File.Exists(manifestPath))
        return Results.NotFound();

    var manifest = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(manifestPath))
        ?? new Dictionary<string, string>();
    var requested = (body.Paths ?? Array.Empty<string>()).Where(manifest.ContainsKey).Distinct().ToList();
    if (requested.Count == 0)
        return Results.BadRequest("No matching paths.");

    using var ms = new MemoryStream();
    using (var sourceArchive = ZipFile.OpenRead(zipPath))
    {
        using var outArchive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var path in requested)
        {
            var sourceEntry = sourceArchive.GetEntry(path);
            if (sourceEntry is null)
                continue;

            var newEntry = outArchive.CreateEntry(path, CompressionLevel.Fastest);
            await using var src = sourceEntry.Open();
            await using var dst = newEntry.Open();
            await src.CopyToAsync(dst);
        }
    }

    return Results.Bytes(ms.ToArray(), "application/zip", "secureapp-windows-delta.zip");
});

// Lets a future release be published with one authenticated POST from the dev machine instead of
// manually scp-ing the APK onto the Pi — same admin-secret gate as /admin/deploy right above.
app.MapPost("/admin/upload/android", async (HttpRequest request, string? channel) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    if (!request.HasFormContentType)
        return Results.BadRequest("Expected multipart/form-data.");

    var form = await request.ReadFormAsync();
    var file = form.Files["apk"];
    if (file is null || file.Length == 0)
        return Results.BadRequest("Missing 'apk' file.");
    if (!int.TryParse(form["versionCode"].ToString(), out var versionCode))
        return Results.BadRequest("Missing/invalid 'versionCode'.");

    var versionName = form["versionName"].ToString();
    if (string.IsNullOrEmpty(versionName))
        versionName = versionCode.ToString();

    await WriteFileAtomicAsync(Path.Combine(downloadsDir, ChannelFileName("secureapp-android", "apk", channel)), stream => file.CopyToAsync(stream));
    await WriteVersionManifestAsync(Path.Combine(downloadsDir, ChannelFileName("secureapp-android.version", "json", channel)), versionCode, versionName);

    return Results.Ok(new { uploaded = true, sizeBytes = file.Length, versionCode, versionName, channel = SanitizeChannel(channel) ?? "stable" });
});

// Uploads the Windows portable build next to /download/windows above — same admin-secret gate as
// /admin/upload/android, needed for the same reason: the relay container (root) can write into the
// root-owned data/downloads volume where a plain scp as dvorakv1 cannot. Raw body, not multipart,
// unlike the APK upload above — ASP.NET Core's own default MultipartBodyLengthLimit (128MB) rejected
// this ~170MB zip even with Kestrel's MaxRequestBodySize already raised; a raw stream only answers to
// that larger Kestrel limit (200MB), already comfortably enough.
//
// versionCode/versionName are now OPTIONAL query params (2026-10-12, same self-update wiring the
// Android upload above always had) — a plain body-only POST still just updates the zip with no
// version bump, same as before this existed, but passing them also writes
// secureapp-windows.version.json so /download/windows/version (and therefore the in-app Windows
// update check) actually sees the new release. Omitted on purpose until now; this is why a Windows
// device could never detect/install its own update (it was comparing against the ANDROID manifest).
app.MapPost("/admin/upload/windows", async (HttpRequest request, int? versionCode, string? versionName, string? channel) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var zipPath = Path.Combine(downloadsDir, ChannelFileName("secureapp-windows-portable", "zip", channel));
    await WriteFileAtomicAsync(zipPath, stream => request.Body.CopyToAsync(stream));

    // Delta-update manifest (2026-10-14) — recomputed on every upload so /download/windows/manifest
    // and /download/windows/delta above always reflect exactly what's in THIS zip. Best-effort: a
    // corrupt/unreadable zip here just means delta support is unavailable for this release (manifest
    // file is left stale or missing), never a reason to fail the upload itself — the plain
    // /download/windows full-file path is unaffected either way.
    try
    {
        var manifest = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.Name.Length == 0) continue; // directory entry
                using var entryStream = entry.Open();
                manifest[entry.FullName] = Convert.ToHexStringLower(SHA256.HashData(entryStream));
            }
        }

        var manifestPath = Path.Combine(downloadsDir, ChannelFileName("secureapp-windows.manifest", "json", channel));
        await File.WriteAllTextAsync(manifestPath, System.Text.Json.JsonSerializer.Serialize(manifest));
    }
    catch { /* see remarks above — delta support only, never blocks the upload */ }

    if (versionCode is { } code)
        await WriteVersionManifestAsync(Path.Combine(downloadsDir, ChannelFileName("secureapp-windows.version", "json", channel)), code, string.IsNullOrEmpty(versionName) ? code.ToString() : versionName);

    return Results.Ok(new { uploaded = true, sizeBytes = new FileInfo(zipPath).Length, versionCode, versionName, channel = SanitizeChannel(channel) ?? "stable" });
});

// Promotes an already-uploaded channel's build to a wider one by copying the files server-side —
// releasing to "early"/"stable" is the SAME bytes a dev build already proved out, never a fresh
// upload over the network (2026-12-23, user's own staged-rollout ask: dev -> early -> stable). Missing
// optional files (e.g. no Windows delta manifest yet) are skipped rather than failing the whole call.
app.MapPost("/admin/promote/{platform}", (HttpRequest request, string platform, string from, string to) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();
    if (platform is not ("android" or "windows"))
        return Results.BadRequest("platform must be 'android' or 'windows'.");

    (string BaseName, string Ext)[] parts = platform == "android"
        ?
        [
            ("secureapp-android", "apk"),
            ("secureapp-android.version", "json"),
        ]
        :
        [
            ("secureapp-windows-portable", "zip"),
            ("secureapp-windows.version", "json"),
            ("secureapp-windows.manifest", "json"),
        ];

    var copied = new List<string>();
    foreach (var (baseName, ext) in parts)
    {
        var sourcePath = Path.Combine(downloadsDir, ChannelFileName(baseName, ext, from));
        if (!File.Exists(sourcePath)) continue;
        var destPath = Path.Combine(downloadsDir, ChannelFileName(baseName, ext, to));
        File.Copy(sourcePath, destPath, overwrite: true);
        copied.Add(Path.GetFileName(destPath));
    }

    if (copied.Count == 0)
        return Results.NotFound($"Nothing to promote: '{platform}' has no uploaded build on channel '{SanitizeChannel(from) ?? "stable"}'.");

    return Results.Ok(new { promoted = true, platform, from = SanitizeChannel(from) ?? "stable", to = SanitizeChannel(to) ?? "stable", files = copied });
});

app.MapPost("/admin/invites", (HttpRequest request, CreateInviteRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var code = db.CreateInvite(body.DisplayNameHint, TimeSpan.FromMinutes(body.ValidForMinutes), out var expiresAtUtc);
    return Results.Ok(new CreateInviteResponse(code, expiresAtUtc));
});

// New-member onboarding (2026-09-23) — creates a WireGuard peer via wg-easy's own API (session-less:
// wg-easy's own middleware also accepts the password directly as a plain Authorization header, see
// its Server.js, so no cookie/session juggling needed here) and returns the raw .conf text so the app
// can render its own QR from it (ZXing, already used for the SecureApp-download QR) — never proxying
// through wg-easy's own SVG QR endpoint, one fewer format to round-trip.
app.MapPost("/admin/wireguard/clients", async (HttpRequest request, CreateWireGuardClientRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();
    if (string.IsNullOrEmpty(wgEasyUrl) || string.IsNullOrEmpty(wgEasyPassword))
        return Results.NotFound("WireGuard onboarding not configured on this relay (SECUREAPP_WGEASY_URL/SECUREAPP_WGEASY_PASSWORD).");
    if (string.IsNullOrWhiteSpace(body.Name))
        return Results.BadRequest("Missing 'name'.");

    using var wg = new HttpClient { BaseAddress = new Uri(wgEasyUrl) };
    wg.DefaultRequestHeaders.Add("Authorization", wgEasyPassword);

    var createResponse = await wg.PostAsJsonAsync("api/wireguard/client", new { name = body.Name });
    if (!createResponse.IsSuccessStatusCode)
        return Results.Problem($"wg-easy rejected client creation: {createResponse.StatusCode}", statusCode: 502);

    // camelCase JSON from wg-easy (its own JS field names, e.g. "createdAt") needs Web defaults —
    // same real bug this relay's own client code already hit once before (see MessagingService/
    // WebSocketMessageTransport's own remarks), not repeating it here.
    var clients = await wg.GetFromJsonAsync<List<WgEasyClient>>("api/wireguard/client", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    var newest = clients?.OrderByDescending(c => c.CreatedAt).FirstOrDefault();
    if (newest is null)
        return Results.Problem("wg-easy created the client but it couldn't be found afterward.", statusCode: 502);

    var configText = TuneWireGuardClientConfig(await wg.GetStringAsync($"api/wireguard/client/{newest.Id}/configuration"));

    // 2026-10-05, user's own ask — see pending_wireguard_peers' own schema remarks: this peer is
    // real network access as of right now, tracked here so WireGuardOnboardingSweepService can
    // revoke it if nobody ever actually finishes onboarding with it.
    db.AddPendingWireGuardPeer(newest.Id, body.Name);

    // 2026-10-07, user's own ask: let a non-admin colleague self-onboard with new-pc-onboarding.bat
    // and ONLY this short code, never the admin secret or a .conf file handed over directly. 24h is
    // generous for "hand someone a code today or tomorrow" without leaving it valid indefinitely —
    // see wireguard_pickup_codes' own schema remarks for why this is a separate table from `invites`.
    var pickupCode = db.CreateWireGuardPickupCode(configText, body.Name, TimeSpan.FromHours(24));

    // 2026-10-14, user's own ask: the admin picks this new member's role right here, not in a
    // separate later visit to "Správa členů" — see pending_member_roles' own schema remarks for why
    // this can only be PARKED now rather than applied immediately (the device itself doesn't exist
    // yet) and ApproveActivationRequest's caller below for where it actually gets applied.
    if (body.Role is { } role)
        db.SetPendingMemberRole(body.Name, role);

    return Results.Ok(new WireGuardClientResponse(configText, pickupCode));
});

// A device that registered before recovery tokens existed has none; this hands it one while its own
// credentials still work (the app calls it only when its vault holds no token). Device-authenticated, so a
// stranger cannot mint one.
app.MapPost("/me/recovery-token", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return Results.Ok(new RecoveryTokenResponse(db.IssueRecoveryToken(deviceId)));
});

// Vestavěný tunel (2026-10-31, VPN_EMBED_PLAN.md) — appka si sama vyžádá svůj WireGuard config,
// authentizovaně vlastním device tokenem (TryGetDeviceAuth), žádný admin secret ani pickup kód
// (na rozdíl od /admin/wireguard/clients výše, co je pro lidmi zprostředkovaný onboarding). První
// zavolání appce vytvoří nový peer a napořád ho s ní propojí (device_wireguard_peers); každé další
// zavolání vrátí AKTUÁLNÍ config téhož peera, takže admin může AllowedIPs/keepalive změnit centrálně
// (TuneWireGuardClientConfig) a appka si to sama vyzvedne. Pokud admin peer v wg-easy zruší, config
// fetch 404ne a appka NEDOSTANE nový náhradní — zrušení administrátorem musí doopravdy zrušit přístup,
// ne se samo tiše obnovit.
app.MapPost("/device/wireguard/config", async (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    // PILOT (2026-10-31, uživatelovo rozhodnutí "nejdřív jen S23+") - vestavěný tunel nikdy neběžel
    // na reálném zařízení, appka ukazuje systémový VPN dialog podle TOHO, jestli tahle výzva uspěje,
    // takže tahle kontrola je i gate pro ten dialog, ne jen pro samotný tunel. Smazat, až se potvrdí
    // stabilní na S23+ - viz VPN_EMBED_PLAN.md "Pilot".
    if (!wireGuardTunnelPilotDeviceIds.Contains(deviceId))
        return Results.NotFound("WireGuard tunnel pilot not enabled for this device yet.");
    if (string.IsNullOrEmpty(wgEasyUrl) || string.IsNullOrEmpty(wgEasyPassword))
        return Results.NotFound("WireGuard onboarding not configured on this relay (SECUREAPP_WGEASY_URL/SECUREAPP_WGEASY_PASSWORD).");

    using var wg = new HttpClient { BaseAddress = new Uri(wgEasyUrl) };
    wg.DefaultRequestHeaders.Add("Authorization", wgEasyPassword);

    var clientId = db.GetDeviceWireGuardClientId(deviceId);
    if (clientId is null)
    {
        var name = $"device-{deviceId:N}";
        var createResponse = await wg.PostAsJsonAsync("api/wireguard/client", new { name });
        if (!createResponse.IsSuccessStatusCode)
            return Results.Problem($"wg-easy rejected client creation: {createResponse.StatusCode}", statusCode: 502);

        var clients = await wg.GetFromJsonAsync<List<WgEasyClient>>("api/wireguard/client", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var newest = clients?.OrderByDescending(c => c.CreatedAt).FirstOrDefault();
        if (newest is null)
            return Results.Problem("wg-easy created the client but it couldn't be found afterward.", statusCode: 502);

        clientId = newest.Id;
        db.SetDeviceWireGuardClientId(deviceId, clientId);
    }

    var configResponse = await wg.GetAsync($"api/wireguard/client/{clientId}/configuration");
    if (!configResponse.IsSuccessStatusCode)
        return Results.NotFound("Tunel pro tohle zařízení na relay už neexistuje (pravděpodobně zrušen administrátorem).");

    var configText = TuneWireGuardClientConfig(await configResponse.Content.ReadAsStringAsync());
    return Results.Ok(new DeviceWireGuardConfigResponse(configText));
});

// Public, deliberately unauthenticated (2026-10-07) — the ENTIRE POINT is that a non-admin colleague
// redeems this with nothing but the short code an admin told them, never the admin secret. Same
// "anyone already on the network" exposure class as /download/* already accept (this relay is never
// reachable outside the LAN/VPN at all — see docker-compose.yml). A wrong/expired/already-used code
// just 404s; TryConsumeWireGuardPickupCode is the one place that actually enforces one-time-use,
// race-safe via its own atomic UPDATE.
app.MapGet("/onboarding/pickup/{code}", (string code, RelayDatabase db) =>
{
    var result = db.TryConsumeWireGuardPickupCode(code);
    if (result is null)
        return Results.NotFound("Kód je neplatný, již použitý nebo vypršel.");

    // JSON, not plain .conf text - new-pc-onboarding.ps1 needs MemberName too, to name the tunnel
    // the same way an admin-handed .conf file's own filename would (see
    // SettingsViewModel.Updates.cs's DownloadWireGuardConfigAsync for the matching sanitizer).
    return Results.Ok(new { configText = result.Value.ConfigText, memberName = result.Value.MemberName });
});

app.MapPost("/admin/devices", (HttpRequest request, CreateDeviceRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var (deviceId, secret, recoveryToken) = db.CreateDevice(body.DisplayName);
    return Results.Ok(new DeviceCredentialResponse(deviceId, secret, recoveryToken));
});

// The relay only ever REQUESTS a redeploy — it never runs `docker compose` on itself. Doing that
// from inside the very container being rebuilt would need the host's Docker socket mounted in
// (root-equivalent host access from inside a container — the kind of privilege this app's whole
// threat model tries to avoid granting anywhere). Instead this just drops a marker file into the
// already-mounted /data volume; a host-side systemd watcher (see relay/ops/) does the actual
// `docker compose build && up -d`, with real Docker access but no HTTP surface of its own.
app.MapPost("/admin/deploy", (HttpRequest request) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    File.WriteAllText(deployMarkerPath, DateTimeOffset.UtcNow.ToString("O"));
    return Results.Accepted(value: new { queued = true, message = "Redeploy requested — the host watcher picks this up within a few seconds." });
});

app.MapPost("/register", (RegisterRequest body, RelayDatabase db) =>
{
    if (!db.TryConsumeInvite(body.InviteCode))
        return Results.BadRequest("Invite code is invalid, already used, or expired.");

    var (deviceId, secret, recoveryToken) = db.CreateDevice(body.DisplayName);
    return Results.Ok(new DeviceCredentialResponse(deviceId, secret, recoveryToken));
});

// 2026-11-03, public-HTTPS security audit: this used to need no credential at all — "reachable on
// the VPN/LAN" WAS the credential ("you're on the network"), which stops meaning anything once the
// relay is reachable over the public internet. Now gated on a one-time RecoveryToken the device
// itself was handed alongside its PREVIOUS device secret (see device_recovery_tokens' own schema
// remarks) — a stranger with no prior relationship to this relay has no token to present and gets
// 401, exactly like today's VPN gate meant to exclude them. Used by the app's silent self-
// re-registration path when a device's stored credentials are rejected (registration was deleted,
// or the relay's own DB was reset) — the device recovers on the next supervisor tick with no
// user-visible error or confirmation step, same as before this existed.
app.MapPost("/self-register", (SelfRegisterRequest body, HttpContext http, RelayDatabase db, ILogger<Program> logger) =>
{
    var tokenValid = !string.IsNullOrWhiteSpace(body.RecoveryToken) && db.TryConsumeRecoveryToken(body.RecoveryToken);
    // Enforced only for callers from the public internet: LAN/VPN callers stay trusted by network position,
    // exactly as before, so devices that have not updated (and have no token yet) keep healing themselves.
    if (requireRecoveryToken && !tokenValid && !IsTrustedCaller(http))
        return Results.Unauthorized();

    var displayName = string.IsNullOrWhiteSpace(body.DisplayName) ? "Unknown" : body.DisplayName;
    var (deviceId, secret, recoveryToken) = db.CreateDevice(displayName);
    logger.LogInformation("Self-registered device {DeviceId} ({DisplayName})", deviceId, displayName);
    return Results.Ok(new DeviceCredentialResponse(deviceId, secret, recoveryToken));
});

// --- Activation requests (2026-09-06) — see Contracts.cs's own remarks for why this exists
// alongside (not instead of, at the relay's own storage level) the invite-code endpoints above.

app.MapPost("/activation/request", (CreateActivationRequestRequest body, HttpContext http, RelayDatabase db) =>
{
    // 2026-11-03, public-HTTPS security audit — see CreateActivationRequestRequest's own remarks.
    // Only enforced when the relay operator actually set SECUREAPP_APP_BUILD_SECRET, and only for callers
    // from the public internet; an existing VPN-only deployment behaves exactly as before.
    if (!string.IsNullOrEmpty(appBuildSecret) && !IsTrustedCaller(http))
    {
        var providedBytes = Encoding.UTF8.GetBytes(body.AppBuildSecret ?? string.Empty);
        var expectedBytes = Encoding.UTF8.GetBytes(appBuildSecret);
        if (providedBytes.Length != expectedBytes.Length || !CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes))
            return Results.Unauthorized();
    }
    if (string.IsNullOrWhiteSpace(body.DisplayName) || string.IsNullOrWhiteSpace(body.Email) || string.IsNullOrWhiteSpace(body.KeyFingerprint))
        return Results.BadRequest("DisplayName, Email, and KeyFingerprint are all required.");

    var requestId = db.CreateActivationRequest(body.DisplayName, body.Email, body.KeyFingerprint);

    // 2026-11-18 (user: "uživatel vytvoří účet a já ho schválím, vše ostatní udělá appka" — chosen together with
    // dropping the library's encryption, which leaves device auth as the only gate): a genuinely NEW e-mail still
    // WAITS for an admin (POST /admin/activation-requests/{id}/approve), instead of the 2026-09-19 auto-approval
    // that let anyone holding the APK in.
    //
    // 2026-11-21 (user's own explicit choice, plans/ACCOUNTS_MULTIDEVICE_PLAN.md — "shared account across
    // platforms" should feel instant): a SECOND (or third...) device for an e-mail that already has at least one
    // Approved device auto-approves itself right here, no admin click needed — this is the actual "log in
    // elsewhere" moment the plan calls for. Security tradeoff stated plainly, not glossed over: this trusts a
    // matching e-mail ALONE (no proof of possessing the identity-backup passphrase) — anyone who learns a real
    // member's e-mail could self-activate a device under their name and inherit their role (never Admin, see
    // InheritPolicyFromSibling's own remarks) without further proof. Accepted deliberately for this small,
    // admin-curated community; the admin's device-management list still shows every device that joins this way.
    //
    // 2026-11-21 (user's own ask: "jednoduche predani apky a vytvoreni uctu"): an ADMIN-issued invitation link is the
    // other way in. A valid, unused, unexpired token issued for exactly THIS e-mail approves a genuinely new e-mail on
    // the spot, with the role the admin picked when inviting — the admin already decided when they created the invite,
    // so there is nothing left to wait for. A known e-mail keeps inheriting its sibling's role instead (the invite is
    // still consumed so a link cannot be replayed).
    //
    // 2026-11-22 (Verze B) closes that hole: for a known e-mail the on-the-spot approval now needs PROOF of the account
    // password — the AccountProof (the lookup key of the person's identity backup) must match a backup that a device of
    // THIS e-mail uploaded — or an admin-issued invitation for it. Anything else (a stranger who only knows the e-mail,
    // an older app version that sends no proof, an account whose backup predates owner tracking) stays Pending and is
    // decided by an admin, exactly like a new e-mail.
    var inviteRole = string.IsNullOrWhiteSpace(body.InviteToken) ? null : db.TryConsumePersonInvite(body.InviteToken, body.Email);
    if (db.HasApprovedDeviceForEmail(body.Email))
    {
        var proven = !requireAccountProof || inviteRole is not null || db.IsIdentityBackupOwnedBy(body.AccountProof ?? string.Empty, body.Email);
        if (proven && db.ApproveActivationRequest(requestId) is { } autoApproved)
            db.InheritPolicyFromSibling(autoApproved.DeviceId);
    }
    else if (inviteRole is { } invitedRole && db.ApproveActivationRequest(requestId) is { } invited)
    {
        db.SetDevicePolicy(invited.DeviceId, invitedRole is 1 or 2 or 3 ? invitedRole : 1, new List<string>());
    }

    // The client's PollActivationAsync loop already handles both Pending and (now, possibly instantly) Approved;
    // an admin device is told about a genuinely-new-e-mail Pending request by its own background sweep.
    return Results.Ok(new CreateActivationRequestResponse(requestId));
});

// --- Person invitations (2026-11-21) — see RelayDatabase's person_invites remarks.
// Admin-only (an Admin device or the admin secret, same gate as /admin/activation-requests): names the person +
// e-mail + role and gets back the token the app turns into a link/QR. Role may never be Admin (same rule as approve).
app.MapPost("/invitations", (HttpRequest request, CreatePersonInviteRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.DisplayName) || string.IsNullOrWhiteSpace(body.Email) || !body.Email.Contains('@'))
        return Results.BadRequest("DisplayName and a valid Email are required.");
    if (body.Role is not (1 or 2 or 3))
        return Results.BadRequest("Role must be Modifier (1), Viewer (2) or Redaktor (3) — a new member is never Admin.");

    Guid? createdBy = TryGetDeviceAuth(request, db, out var creatorId) ? creatorId : null;
    var hours = Math.Clamp(body.ValidForHours, 1, 24 * 14);
    var token = db.CreatePersonInvite(body.DisplayName, body.Email, body.Role, createdBy, TimeSpan.FromHours(hours), out var expiresAtUtc);
    return Results.Ok(new PersonInviteResponse(token, expiresAtUtc));
});

// Open invitations (2026-11-23, Verze B): an admin sees what is still waiting and may withdraw one (its link dies at once).
app.MapGet("/invitations", (HttpRequest request, RelayDatabase db) =>
    IsAdminAuthorizedOrAdminDevice(request, adminSecret, db)
        ? Results.Ok(db.ListOpenPersonInvites())
        : Results.Unauthorized());

app.MapDelete("/invitations/{id}", (string id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    return db.RevokePersonInvite(id) ? Results.NoContent() : Results.NotFound();
});

// What the app reads after the invited person opens the link: name + e-mail to prefill, so they type nothing but a
// password. Public (the person has no credential yet); the token itself is the unguessable secret and the route is
// strictly rate-limited like every other redeem-a-code route. Never consumes the invitation.
app.MapGet("/invitations/{token}", (string token, RelayDatabase db) =>
    db.PeekPersonInvite(token) is { } invite
        ? Results.Ok(new PersonInvitePeekResponse(invite.DisplayName, invite.Email, invite.ExpiresAtUtc))
        : Results.NotFound());

// The page behind the link / QR code a person receives: one screen with the right download for their device and
// the way to hand the invitation to the app. Public + read-only (peeks, never consumes).
app.MapGet("/join/{token}", (string token, HttpRequest request, RelayDatabase db) =>
{
    var invite = db.PeekPersonInvite(token);
    var userAgent = request.Headers.UserAgent.ToString();
    var androidAvailable = File.Exists(Path.Combine(downloadsDir, "secureapp-android.apk"));
    var windowsAvailable = File.Exists(Path.Combine(downloadsDir, "secureapp-windows-portable.zip"));
    var noAdminAvailable = File.Exists(Path.Combine(downloadsDir, "install-no-admin.bat")) && File.Exists(Path.Combine(downloadsDir, "install-no-admin.ps1"));
    return Results.Content(JoinPageHtml(invite, token, userAgent, androidAvailable, windowsAvailable, noAdminAvailable), "text/html; charset=utf-8", statusCode: invite is null ? 410 : 200);
});

// Deliberately unauthenticated (like /register) — the request id itself is an unguessable GUID the
// requesting device alone holds, same bearer-token-by-possession reasoning an invite code already
// relied on. Idempotent: polling again after Approved keeps returning the same credential rather
// than a one-shot reveal, so a device that misses the response once (killed mid-poll, network
// blip) doesn't get stuck needing the admin to approve a second time.
app.MapGet("/activation/status/{id:guid}", (Guid id, RelayDatabase db) =>
{
    var record = db.GetActivationRequest(id);
    if (record is null)
        return Results.NotFound();

    if (record.Status != "Approved" || record.AssignedDeviceId is not { } deviceId)
        return Results.Ok(new ActivationStatusResponse(record.Status, null, null));

    // Approved: the device row already exists (ApproveActivationRequest created it), but its
    // bearer secret (and recovery token) were only ever returned once from that call, at approval
    // time — RelayDatabase doesn't store secrets in recoverable form (see its own remarks: salted +
    // HMAC-hashed only). So both are cached at approval time onto the activation request row's own
    // (unauthenticated-but-unguessable) storage, not re-derived. See ApproveActivationRequest's
    // caller below for where these values actually come from.
    var cached = db.GetActivationRequestSecret(id);
    return Results.Ok(new ActivationStatusResponse(record.Status, deviceId, cached?.Secret, cached?.RecoveryToken));
});

app.MapGet("/admin/activation-requests", (HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();

    var pending = db.GetPendingActivationRequests();
    return Results.Ok(pending.Select(r => new ActivationRequestSummary(r.Id, r.DisplayName, r.Email, r.KeyFingerprint, r.CreatedAtUtc)).ToList());
});

// 2026-11-18: the admin's own device may decide (no admin secret to type), and the new member gets a role right away
// — Modifier, Viewer or Redaktor, never Admin (the user's rule "nový člen nebude nikdy admin"). No role given: the one
// parked for this name when the admin created the member's WireGuard access, else Modifier.
app.MapPost("/admin/activation-requests/{id:guid}/approve", (Guid id, HttpRequest request, ApproveActivationRequestBody? body, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    if (body?.Role is { } requestedRole && requestedRole is not (1 or 2 or 3))
        return Results.BadRequest("Role must be Modifier (1), Viewer (2) or Redaktor (3) — a new member is never Admin.");

    var pending = db.GetActivationRequest(id);
    var approved = db.ApproveActivationRequest(id);
    if (approved is not { } device)
        return Results.Conflict("This request no longer exists or was already decided.");

    var parked = pending is not null ? db.TryConsumePendingMemberRole(pending.DisplayName) : null;
    var role = body?.Role ?? (parked is 1 or 2 or 3 ? parked.Value : 1);
    db.SetDevicePolicy(device.DeviceId, role, new List<string>());
    return Results.Ok();
});

// Identity backup/restore (2026-09-29, disaster recovery — see IIdentityBackupService's own remarks
// and RelayDatabase's identity_backups table). Unauthenticated by necessity, same reasoning as
// /activation/request right above: a device that just lost its local data has no device credential
// left. {lookupKey} is SHA-256(email+passphrase) computed CLIENT-SIDE — this relay never sees either
// raw value, only this derived key and an envelope it cannot decrypt without the passphrase.
app.MapPut("/identity-backup/{lookupKey}", (string lookupKey, IdentityBackupDto body, HttpRequest request, RelayDatabase db) =>
{
    if (string.IsNullOrWhiteSpace(body.EnvelopeJson))
        return Results.BadRequest("EnvelopeJson is required.");

    // Still open to a device with no credentials (disaster recovery), but when the uploader IS an authenticated device the
    // backup is tied to that device's approved e-mail (2026-11-22) — that tie is what an activation AccountProof checks.
    var ownerEmail = TryGetDeviceAuth(request, db, out var uploaderId) ? db.GetMemberEmail(uploaderId) : null;
    db.UpsertIdentityBackup(lookupKey, body.EnvelopeJson, ownerEmail);
    return Results.Ok();
});

app.MapGet("/identity-backup/{lookupKey}", (string lookupKey, RelayDatabase db) =>
{
    var envelopeJson = db.GetIdentityBackup(lookupKey);
    return envelopeJson is null ? Results.NotFound() : Results.Ok(new IdentityBackupDto(envelopeJson));
});

// Encrypted-chat history backup (2026-11-22, Verze B). The blob is sealed on the device (AES-GCM, key = Argon2id over
// e-mail + account password), so the relay stores bytes it cannot read. {lookupId} is a second, independent half of that
// Argon2id output: knowing it requires the password. A device must be authenticated to WRITE (and is tied to its approved
// e-mail); reading needs only the id, like /identity-backup, because a freshly restored device has no credentials yet.
const int MaxChatHistoryBytes = 64 * 1024 * 1024;
app.MapPut("/chat-history/{lookupId}", async (string lookupId, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (lookupId.Length != 64 || !lookupId.All(Uri.IsHexDigit))
        return Results.BadRequest("Invalid lookup id.");
    var email = db.GetMemberEmail(deviceId);
    if (string.IsNullOrWhiteSpace(email))
        return Results.Conflict("This device has no approved e-mail.");

    using var buffer = new MemoryStream();
    var chunk = new byte[81920];
    int read;
    while ((read = await request.Body.ReadAsync(chunk)) > 0)
    {
        if (buffer.Length + read > MaxChatHistoryBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        buffer.Write(chunk, 0, read);
    }
    if (buffer.Length == 0)
        return Results.BadRequest("Empty backup.");

    return db.UpsertChatHistoryBackup(lookupId.ToLowerInvariant(), email, buffer.ToArray()) ? Results.Ok() : Results.StatusCode(StatusCodes.Status403Forbidden);
});

app.MapGet("/chat-history/{lookupId}", (string lookupId, RelayDatabase db) =>
{
    if (lookupId.Length != 64 || !lookupId.All(Uri.IsHexDigit))
        return Results.BadRequest("Invalid lookup id.");
    var blob = db.GetChatHistoryBackup(lookupId.ToLowerInvariant());
    return blob is null ? Results.NotFound() : Results.File(blob, "application/octet-stream");
});

// --- Forgotten password (2026-12-20). Public like /activation/request (the person has no credentials on a login page), so
// the same app-build gate applies to callers from the internet. The request endpoint answers identically for an unknown
// e-mail or a throttled caller, so it cannot be used to discover members.
bool PasswordResetCallerAllowed(HttpContext http, string? providedSecret)
{
    if (string.IsNullOrEmpty(appBuildSecret) || IsTrustedCaller(http)) return true;
    var providedBytes = Encoding.UTF8.GetBytes(providedSecret ?? string.Empty);
    var expectedBytes = Encoding.UTF8.GetBytes(appBuildSecret);
    return providedBytes.Length == expectedBytes.Length && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
}

// 2026-12-26: self-service — the code is minted right away and pushed over the websocket to every device the relay
// already has on file for this e-mail (the same device, another of the person's own, or both), instead of waiting
// on an admin to read it out by phone. db.MarkPasswordResetPushDelivered only records that there was somewhere to
// send it; it is not a delivery receipt (the recipient device may still be offline — DeliverOrQueueAsync queues for
// that, same as every other frame kind it carries). The admin's manual "Vydat kód" (below) stays as the fallback,
// and SyncPasswordResetsAsync on the client only still bothers the admin when PushDelivered is false.
Task DeliverPasswordResetCodeAsync(Guid recipientId, string profileName, string code, DateTimeOffset expiresAtUtc, RelayDatabase db, ConnectionRegistry registry) =>
    DeliverOrQueueAsync(recipientId, new WireFrame
    {
        Type = "password-reset-code",
        PasswordResetProfileName = profileName,
        PasswordResetCode = code,
        PasswordResetExpiresAtUtc = expiresAtUtc,
    }, db, registry, "password-reset push");

app.MapPost("/password-reset/request", (PasswordResetRequestBody body, HttpContext http, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!PasswordResetCallerAllowed(http, body.AppBuildSecret)) return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.Email) || string.IsNullOrWhiteSpace(body.ProfileName))
        return Results.BadRequest("Email and ProfileName are required.");

    var id = db.CreatePasswordResetRequest(body.Email, body.ProfileName);
    if (id is { } requestId && db.IssuePasswordResetCode(requestId) is { } issued)
    {
        var targets = db.GetDeviceIdsForEmail(body.Email);
        if (targets.Count > 0)
        {
            db.MarkPasswordResetPushDelivered(requestId);
            var profileName = body.ProfileName.Trim();
            _ = Task.Run(async () =>
            {
                foreach (var target in targets)
                    await DeliverPasswordResetCodeAsync(target, profileName, issued.Code, issued.ExpiresAtUtc, db, registry);
            });
        }
    }
    return Results.Ok(new PasswordResetRequestResponse(id ?? Guid.NewGuid()));
});

app.MapPost("/password-reset/verify", (PasswordResetVerifyBody body, HttpContext http, RelayDatabase db) =>
{
    if (!PasswordResetCallerAllowed(http, body.AppBuildSecret)) return Results.Unauthorized();
    return db.VerifyPasswordResetCode(body.RequestId, body.Code ?? string.Empty) switch
    {
        RelayDatabase.PasswordResetVerifyResult.Ok => Results.Ok(),
        RelayDatabase.PasswordResetVerifyResult.Wrong => Results.Json(new { reason = "wrong" }, statusCode: StatusCodes.Status403Forbidden),
        RelayDatabase.PasswordResetVerifyResult.Locked => Results.Json(new { reason = "locked" }, statusCode: StatusCodes.Status429TooManyRequests),
        _ => Results.Json(new { reason = "expired" }, statusCode: StatusCodes.Status410Gone),
    };
});

app.MapGet("/admin/password-resets", (HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    return Results.Ok(db.GetOpenPasswordResets().Select(r => new PasswordResetSummary(r.Id, r.Email, r.ProfileName, r.CreatedAtUtc, r.CodeIssued, r.PushDelivered)).ToList());
});

app.MapPost("/admin/password-resets/{id:guid}/issue", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    return db.IssuePasswordResetCode(id) is { } issued
        ? Results.Ok(new PasswordResetCodeResponse(issued.Code, issued.ExpiresAtUtc))
        : Results.Conflict("This request no longer exists or is no longer open.");
});

app.MapPost("/admin/password-resets/{id:guid}/reject", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    return db.RejectPasswordReset(id) ? Results.Ok() : Results.Conflict("This request no longer exists or is no longer open.");
});

app.MapPost("/admin/activation-requests/{id:guid}/reject",(Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();

    if (!db.RejectActivationRequest(id))
        return Results.Conflict("This request no longer exists or was already decided.");

    return Results.Ok();
});

// --- Device management (2.1, 2026-09-17) — see RelayDatabase.GetAllDevicesWithStatus/DeregisterDevice's own remarks.

app.MapGet("/admin/devices", (HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();

    var devices = db.GetAllDevicesWithStatus();
    return Results.Ok(devices.Select(d => new RegisteredDeviceSummary(
        d.Id, d.DisplayName, d.CreatedAtUtc, d.DirectoryDisplayName, d.LastActiveAtUtc, d.PendingOutboxCount, d.Platform, d.ArimContactId, d.ArimContactName)).ToList());
});

// Links a device to the ARIM contact it successfully reconciled against (2026-10-08) — device-
// authenticated like /directory/publish, not admin-gated, since it's the device reporting its OWN
// reconciliation result, not an admin assigning anything.
app.MapPost("/directory/link-arim-contact", (HttpRequest request, LinkArimContactRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    db.SetDirectoryArimLink(deviceId, body.ArimContactId);
    return Results.Ok();
});

app.MapPost("/admin/devices/{id:guid}/deregister", async (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var wgClients = db.DeregisterDevice(id);

    // 2026-11-18: the device's own VPN tunnel stops too — disabled, not deleted, so wg-easy can switch it back on.
    // Best-effort: wg-easy unreachable must not undo the deregistration itself.
    var disabled = 0;
    if (wgClients.Count > 0 && !string.IsNullOrEmpty(wgEasyUrl) && !string.IsNullOrEmpty(wgEasyPassword))
    {
        try
        {
            using var wg = new HttpClient { BaseAddress = new Uri(wgEasyUrl), Timeout = TimeSpan.FromSeconds(10) };
            wg.DefaultRequestHeaders.Add("Authorization", wgEasyPassword);
            foreach (var client in wgClients)
            {
                using var response = await wg.PostAsync($"api/wireguard/client/{client}/disable", null);
                if (response.IsSuccessStatusCode) disabled++;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            app.Logger.LogWarning(ex, "Deregister {DeviceId}: disabling its WireGuard peer failed", id);
        }
    }
    return Results.Ok(new { WireGuardPeersDisabled = disabled });
});

// Removed members (2026-11-23, Verze B): who was deregistered, so an admin can invite them back with one tap, and a reset of an
// account's password-protected backups for a member who lost the password.
app.MapGet("/admin/removed-members", (HttpRequest request, RelayDatabase db) =>
    IsAdminAuthorizedOrAdminDevice(request, adminSecret, db) ? Results.Ok(db.ListRemovedMembers()) : Results.Unauthorized());

app.MapDelete("/admin/removed-members/{id:long}", (long id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    return db.ForgetRemovedMember(id) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/admin/accounts/reset", (HttpRequest request, ResetAccountRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.Email) || !body.Email.Contains('@'))
        return Results.BadRequest("A valid Email is required.");
    return Results.Ok(new ResetAccountResponse(db.ResetAccountBackups(body.Email)));
});

// Admin announcements (2026-11-28): one-way notices an admin writes; every device shows each one until it acknowledges it.
// The app polls GET /announcements (start, resume, push) — the "announcements-changed" frame is only a nudge to re-fetch.
app.MapPost("/admin/announcements", (HttpRequest request, CreateAnnouncementRequest body, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    var title = body.Title?.Trim() ?? "";
    var text = body.Body?.Trim() ?? "";
    if (title.Length is 0 or > 120) return Results.BadRequest("Title is required (at most 120 characters).");
    if (text.Length is 0 or > 4000) return Results.BadRequest("Body is required (at most 4000 characters).");
    if (body.Level is < 0 or > 2) return Results.BadRequest("Level must be 0 (info), 1 (important) or 2 (critical).");
    TimeSpan? validFor = body.ValidForDays > 0 ? TimeSpan.FromDays(Math.Min(body.ValidForDays, 365)) : null;
    var created = db.CreateAnnouncement(title, text, body.Level, validFor);

    var frameJson = RelayProtocol.Serialize(new WireFrame { Type = "announcements-changed" });
    BroadcastFireAndForget(registry, frameJson, db.ListAllDeviceIds());
    return Results.Ok(new AnnouncementDto(created.Id, created.Title, created.Body, created.Level, created.CreatedAtUtc));
});

app.MapGet("/admin/announcements", (HttpRequest request, RelayDatabase db) =>
    IsAdminAuthorizedOrAdminDevice(request, adminSecret, db) ? Results.Ok(db.ListAnnouncementsForAdmin()) : Results.Unauthorized());

app.MapDelete("/admin/announcements/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();
    return db.DeleteAnnouncement(id) ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/announcements", (HttpRequest request, RelayDatabase db) =>
    TryGetDeviceAuth(request, db, out var deviceId)
        ? Results.Ok(db.ListPendingAnnouncements(deviceId).Select(a => new AnnouncementDto(a.Id, a.Title, a.Body, a.Level, a.CreatedAtUtc)))
        : Results.Unauthorized());

app.MapGet("/announcements/all", (HttpRequest request, RelayDatabase db) =>
    TryGetDeviceAuth(request, db, out var deviceId)
        ? Results.Ok(db.ListAnnouncementHistory(deviceId).Select(h => new AnnouncementHistoryDto(h.Announcement.Id, h.Announcement.Title, h.Announcement.Body, h.Announcement.Level, h.Announcement.CreatedAtUtc, h.Acknowledged)))
        : Results.Unauthorized());

app.MapPost("/announcements/{id:guid}/ack",(Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    return db.AcknowledgeAnnouncement(id, deviceId) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/library/files", async (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var folderPath = request.Query["folderPath"].ToString();
    var fileName = request.Query["fileName"].ToString();
    var tagsRaw = request.Query["tags"].ToString();
    var expectedHash = request.Query["contentHash"].ToString();
    // listed=false marks a PRIVATE chat attachment: same encrypted storage, but hidden from the
    // library browser and reachable only by id from the E2EE message (2026-09-14). Default listed.
    var listed = !string.Equals(request.Query["listed"].ToString(), "false", StringComparison.OrdinalIgnoreCase);

    if (string.IsNullOrWhiteSpace(fileName))
        return Results.BadRequest("fileName is required.");

    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer);
    var contentBytes = buffer.ToArray();

    if (contentBytes.Length == 0)
        return Results.BadRequest("Request body (ciphertext) was empty.");

    var actualHash = Convert.ToHexStringLower(SHA256.HashData(contentBytes));
    if (!string.IsNullOrEmpty(expectedHash) && !string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest("contentHash did not match the uploaded bytes.");

    var tags = tagsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var record = db.InsertLibraryFileMetadata(folderPath, fileName, tags, contentBytes.LongLength, actualHash, deviceId, listed);

    await File.WriteAllBytesAsync(db.GetLibraryFilePath(record.Id), contentBytes);

    return Results.Ok(ToLibraryFileDto(record));
});

app.MapGet("/library/files", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var query = request.Query["query"].ToString();
    var folderPath = request.Query["folderPath"].ToString();
    var tag = request.Query["tag"].ToString();

    var results = db.SearchLibraryFiles(
        string.IsNullOrEmpty(query) ? null : query,
        string.IsNullOrEmpty(folderPath) ? null : folderPath,
        string.IsNullOrEmpty(tag) ? null : tag);

    return Results.Ok(results.Select(ToLibraryFileDto).ToList());
});

app.MapGet("/library/files/{id:guid}", (Guid id, HttpRequest request, HttpResponse response, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var record = db.GetLibraryFile(id);
    var path = db.GetLibraryFilePath(id);
    if (record is null || !File.Exists(path))
        return Results.NotFound();

    // Carried as headers (URL-encoded — header values must be ASCII-safe) so the client can
    // import the file under its original name in one round trip, no separate metadata fetch.
    response.Headers["X-File-Name"] = Uri.EscapeDataString(record.FileName);
    response.Headers["X-Folder-Path"] = Uri.EscapeDataString(record.FolderPath);

    // Streamed from disk, not ReadAllBytes: a large (up to 200 MB) library file no longer gets
    // loaded whole into the Pi's memory for every download.
    return Results.File(path, "application/octet-stream");
});

app.MapDelete("/library/files/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetAdminOrDevice(request, adminSecret, db, out var callerDeviceId, out var isAdmin))
        return Results.Unauthorized();

    // 2026-11-18 (user: deleting teaching materials — "Admin i Modifier"): Admin and Modifier delete any material,
    // everyone else only what they uploaded.
    var mayDeleteAny = isAdmin || IsAdminOrModifier(db, callerDeviceId);

    // A teaching document's approved version is withdrawn, not destroyed: back to its author, versions kept.
    if (db.GetLibraryDocumentByCurrentFile(id) is { } document)
    {
        if (!mayDeleteAny && document.CreatedByDeviceId != callerDeviceId)
            return Results.NotFound();
        return db.WithdrawLibraryDocument(document.Id, callerDeviceId) ? Results.NoContent() : Results.NotFound();
    }

    if (!db.TryDeleteLibraryFile(id, callerDeviceId, mayDeleteAny))
        return Results.NotFound();
    db.AddRemovedLibraryFile(id);

    var path = db.GetLibraryFilePath(id);
    if (File.Exists(path))
        File.Delete(path);

    return Results.NoContent();
});

// Library files taken out of the library (2026-11-18) — devices drop their local copies of exactly these.
app.MapGet("/library/removed", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();
    return Results.Ok(db.GetRemovedLibraryFiles());
});

// Promote a private chat attachment to the community library (2026-09-14, 2.3 "move from local archive
// to global") — flips is_listed to 1 so it appears in the browser. Uploader or admin only, mirroring
// the delete endpoint's cooperative-role trust.
app.MapPost("/library/files/{id:guid}/publish", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetAdminOrDevice(request, adminSecret, db, out var callerDeviceId, out var isAdmin))
        return Results.Unauthorized();

    var folderPath = request.Query["folderPath"].ToString();
    if (!db.TryPublishLibraryFile(id, callerDeviceId, isAdmin, folderPath))
        return Results.NotFound();

    return Results.NoContent();
});

// --- Library sub-categories + links (2026-10-02) — see RelayDatabase's own schema remarks. A
// sub-category groups the files/links for one clinical topic under a top-level category (the client
// has a fixed 5, not stored here). Create/delete follow the same uploader-or-admin trust as
// /library/files above; listing is open to any device, same as browsing the library itself.

app.MapPost("/library/subcategories", (HttpRequest request, CreateLibrarySubcategoryRequest body, RelayDatabase db) =>
{
    // 2026-11-18: also the admin secret (setting up the structure without an open app), owned by OwnerDeviceId; a
    // device needs a role that manages the library structure (Admin, Modifier, Redaktor).
    if (!TryGetAdminOrDevice(request, adminSecret, db, out var callerDeviceId, out var isAdmin))
        return Results.Unauthorized();
    if (!isAdmin && !CanManageLibraryStructure(db, callerDeviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.ParentCategory) || string.IsNullOrWhiteSpace(body.Name) || body.Name.Contains('/'))
        return Results.BadRequest("ParentCategory and Name are both required; Name may not contain '/'.");
    if (NormalizeLibraryFolder($"{body.ParentCategory}/{body.Name}") is null)
        return Results.BadRequest("A branch may sit at most three levels below its category.");

    var owner = callerDeviceId != Guid.Empty ? callerDeviceId : isAdmin ? body.OwnerDeviceId ?? Guid.Empty : Guid.Empty;
    var record = db.CreateLibrarySubcategory(NormalizeLibraryFolder(body.ParentCategory)!, body.Name.Trim(), owner);
    return Results.Ok(ToLibrarySubcategoryDto(record));
});

// Move a teaching material to another branch (2026-11-18, user: "přesouvat výukové materiály" — Admin, Modifier, Redaktor).
app.MapPost("/library/files/{id:guid}/move", (Guid id, HttpRequest request, MoveLibraryFileRequest body, RelayDatabase db) =>
{
    if (!TryGetAdminOrDevice(request, adminSecret, db, out var callerDeviceId, out var isAdmin))
        return Results.Unauthorized();
    if (!isAdmin && !CanManageLibraryStructure(db, callerDeviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (NormalizeLibraryFolder(body.FolderPath) is not { } folderPath)
        return Results.BadRequest("FolderPath must be 'Category' plus at most three '/Subcategory' levels.");

    return db.MoveLibraryFile(id, folderPath) ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/library/subcategories", (HttpRequest request, RelayDatabase db, string? parent) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(parent))
        return Results.Ok(new List<LibrarySubcategoryDto>());

    return Results.Ok(db.GetLibrarySubcategories(parent).Select(ToLibrarySubcategoryDto).ToList());
});

app.MapDelete("/library/subcategories/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetAdminOrDevice(request, adminSecret, db, out var callerDeviceId, out var isAdmin))
        return Results.Unauthorized();

    // 2026-11-18: Admin, Modifier and Redaktor delete any branch (not only their own) — but only an empty one, so no
    // file, link or deeper branch is ever left unreachable.
    if (db.GetLibrarySubcategory(id) is not { } branch)
        return Results.NotFound();
    if (db.IsLibraryBranchInUse(id, $"{branch.ParentCategory}/{branch.Name}"))
        return Results.Conflict("The branch is not empty.");
    var mayDeleteAny = isAdmin || CanManageLibraryStructure(db, callerDeviceId);
    return db.TryDeleteLibrarySubcategory(id, callerDeviceId, mayDeleteAny) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/library/links", (HttpRequest request, CreateLibraryLinkRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.Title) || string.IsNullOrWhiteSpace(body.Url))
        return Results.BadRequest("Title and Url are both required.");
    if (!Uri.TryCreate(body.Url, UriKind.Absolute, out _))
        return Results.BadRequest("Url is not a valid absolute URL.");

    var record = db.CreateLibraryLink(body.SubcategoryId, body.Title.Trim(), body.Url.Trim(), deviceId);
    return Results.Ok(ToLibraryLinkDto(record));
});

app.MapGet("/library/links", (HttpRequest request, RelayDatabase db, Guid subcategoryId) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    return Results.Ok(db.GetLibraryLinks(subcategoryId).Select(ToLibraryLinkDto).ToList());
});

app.MapDelete("/library/links/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetAdminOrDevice(request, adminSecret, db, out var callerDeviceId, out var isAdmin))
        return Results.Unauthorized();

    return db.TryDeleteLibraryLink(id, callerDeviceId, isAdmin) ? Results.NoContent() : Results.NotFound();
});

// --- Document Library content-approval workflow (2026-10-01) — layered alongside /library/files/*
// above; every version's actual encrypted content is uploaded via THAT endpoint (listed=false) before
// being staged here, so none of this family touches crypto/storage directly. Review capability is the
// per-device document_reviewer policy flag, separate from Role — see device_policy's own remarks and
// LibraryReviewPolicy.CanReview (self-review is never allowed, regardless of capability).

// --- CMS per-document editor grants (phase 2c). An explicit Viewer (device_policy role 2) may only
// stage/submit a document while holding an active grant on it; Admin/Modifier/unset keep today's behaviour, and a
// Redaktor (role 3, 2026-11-18) edits any teaching document like a Modifier.
// Granting and revoking is Admin or Modifier only; a grant ends on its own when the document is approved.

static bool CanEditCmsDocument(RelayDatabase db, Guid deviceId, Guid documentId) =>
    db.GetDevicePolicy(deviceId)?.Role != 2 || (db.IsPcDevice(deviceId) && db.HasActiveCmsGrant(documentId, deviceId));

// The grant belongs to the member (same e-mail on any of their devices); editing itself is PC-only.
app.MapGet("/cms/members", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(db.GetCmsAssignableMembers().Select(m => new CmsMemberDto(m.DeviceId, m.DisplayName, m.Email)).ToList());
});

CmsEditorGrantDto ToCmsGrantDto(CmsEditorGrantRecord g, RelayDatabase db) =>
    new(g.DocumentId, g.EditorDeviceId, db.GetDeviceDisplayName(g.EditorDeviceId), g.Title, g.FolderPath, g.GrantedBy, g.GrantedAtUtc, g.DocumentStatus);

app.MapPost("/cms/editors", (HttpRequest request, AssignCmsEditorRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.Title))
        return Results.BadRequest("Title is required.");

    var grant = db.GrantCmsEditor(body.DocumentId ?? Guid.NewGuid(), body.EditorDeviceId, body.Title.Trim(), body.FolderPath ?? "", deviceId);
    return Results.Ok(ToCmsGrantDto(grant, db));
});

app.MapDelete("/cms/editors/{documentId:guid}/{editorDeviceId:guid}", (Guid documentId, Guid editorDeviceId, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return db.RevokeCmsEditor(documentId, editorDeviceId) ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/cms/editors/mine", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return Results.Ok(db.GetActiveCmsGrants(deviceId).Select(g => ToCmsGrantDto(g, db)).ToList());
});

app.MapGet("/cms/editors", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(db.GetActiveCmsGrants(null).Select(g => ToCmsGrantDto(g, db)).ToList());
});

// --- CMS annotations (phase 4): the relay stores opaque bodies and enforces who may see them. Any
// registered member may annotate; audience private = author only, selected = author + recipients, all =
// everyone; Admin sees everything. "Ignore" (hide) is per member and never changes the annotation.

static CmsAnnotationDto ToAnnotationDto(CmsAnnotationRecord a) => new(
    a.Id, a.DocumentId, a.AuthorDeviceId, a.AuthorName, a.Audience, a.BodyBlob, a.Moderation, a.CreatedAtUtc, a.UpdatedAtUtc, a.HiddenByMe, a.IsMine,
    a.Replies.Select(r => new CmsAnnotationReplyDto(r.Id, r.AuthorDeviceId, r.AuthorName, r.BodyBlob, r.CreatedAtUtc)).ToList(), a.CanModerate,
    a.IncorporatedInVersionId);

// Shared moderation queue (phase 5): Admin/Modifier only, same right as assigning CMS editors.
app.MapGet("/cms/annotations/pending", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(db.GetPendingCmsAnnotations()
        .Select(a => new CmsPendingAnnotationDto(a.Id, a.DocumentId, a.DocumentTitle, a.AuthorName, a.BodyBlob, a.CreatedAtUtc))
        .ToList());
});

// Lets a device notice, on its own, that one of ITS OWN annotations was moderated (no cross-device push exists).
app.MapGet("/cms/my-annotations", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return Results.Ok(db.GetMyCmsAnnotations(deviceId)
        .Select(a => new CmsMyAnnotationDto(a.Id, a.DocumentTitle, a.Moderation, a.UpdatedAtUtc))
        .ToList());
});

app.MapPost("/cms/annotations/{id:guid}/propose", (Guid id, HttpRequest request, ProposeCmsAnnotationRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var record = db.ProposeCmsAnnotation(id, deviceId, body.Note);
    return record is null ? Results.NotFound() : Results.Ok(ToAnnotationDto(record));
});

app.MapPost("/cms/annotations/{id:guid}/moderate", (Guid id, HttpRequest request, ModerateCmsAnnotationRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (body.Decision is not ("incorporated" or "declined" or "kept"))
        return Results.BadRequest("Decision must be incorporated, declined or kept.");
    // "incorporated" must always point at the version the moderator actually saved — otherwise the
    // state flips with nothing to show for it, the exact phase-5 gap this field exists to close.
    if (body.Decision == "incorporated" && string.IsNullOrWhiteSpace(body.IncorporatedInVersionId))
        return Results.BadRequest("IncorporatedInVersionId is required when decision is incorporated.");

    var record = db.ModerateCmsAnnotation(id, deviceId, body.Decision, body.Note, body.IncorporatedInVersionId);
    return record is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(ToAnnotationDto(record));
});

app.MapGet("/cms/documents/{documentId:guid}/annotations", (Guid documentId, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return Results.Ok(db.GetCmsAnnotations(documentId, deviceId).Select(ToAnnotationDto).ToList());
});

app.MapPost("/cms/documents/{documentId:guid}/annotations", (Guid documentId, HttpRequest request, CreateCmsAnnotationRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (body.Audience is not ("private" or "selected" or "all"))
        return Results.BadRequest("Audience must be private, selected or all.");
    if (string.IsNullOrWhiteSpace(body.BodyBlob) || body.BodyBlob.Length > 64 * 1024)
        return Results.BadRequest("BodyBlob is required (max 64 KB).");
    if (body.Audience == "selected" && (body.RecipientDeviceIds is null || body.RecipientDeviceIds.Count == 0))
        return Results.BadRequest("Select at least one recipient.");

    var record = db.CreateCmsAnnotation(body.Id ?? Guid.NewGuid(), documentId, deviceId, body.Audience, body.RecipientDeviceIds ?? [], body.BodyBlob);
    return Results.Ok(ToAnnotationDto(record));
});

app.MapPost("/cms/annotations/{id:guid}/replies", (Guid id, HttpRequest request, AddCmsAnnotationReplyRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.BodyBlob) || body.BodyBlob.Length > 64 * 1024)
        return Results.BadRequest("BodyBlob is required (max 64 KB).");

    var record = db.AddCmsAnnotationReply(id, deviceId, body.BodyBlob);
    return record is null ? Results.NotFound() : Results.Ok(ToAnnotationDto(record));
});

app.MapDelete("/cms/annotations/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return db.DeleteCmsAnnotation(id, deviceId) ? Results.NoContent() : Results.NotFound();
});

app.MapPut("/cms/annotations/{id:guid}/hide", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return db.SetCmsAnnotationHidden(id, deviceId, true) ? Results.NoContent() : Results.NotFound();
});

app.MapDelete("/cms/annotations/{id:guid}/hide", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return db.SetCmsAnnotationHidden(id, deviceId, false) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/library-documents", (HttpRequest request, CreateLibraryDocumentRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.Title))
        return Results.BadRequest("Title is required.");
    if (!CanEditCmsDocument(db, deviceId, body.Id ?? Guid.Empty))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (db.GetLibraryFile(body.LibraryFileId) is null)
        return Results.BadRequest("LibraryFileId does not refer to an uploaded file.");

    if (body.Id is { } requestedId && db.GetLibraryDocument(requestedId) is not null)
        return Results.Conflict("A document with this id already exists.");

    var record = db.CreateLibraryDocument(body.Title, body.FolderPath, body.LibraryFileId, deviceId, body.ChangeNote, body.Id);
    return Results.Ok(ToLibraryDocumentDto(record));
});

app.MapPost("/library-documents/{id:guid}/versions", (Guid id, HttpRequest request, AddLibraryDocumentVersionRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!CanEditCmsDocument(db, deviceId, id))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (db.GetLibraryFile(body.LibraryFileId) is null)
        return Results.BadRequest("LibraryFileId does not refer to an uploaded file.");

    var record = db.AddLibraryDocumentVersion(id, body.LibraryFileId, deviceId, body.ChangeNote);
    return record is null ? Results.NotFound() : Results.Ok(ToLibraryDocumentDto(record));
});

app.MapPost("/library-documents/{id:guid}/submit", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!CanEditCmsDocument(db, deviceId, id))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var record = db.SubmitLibraryDocumentForReview(id, deviceId);
    return record is null ? Results.NotFound() : Results.Ok(ToLibraryDocumentDto(record));
});

app.MapGet("/library-documents/mine", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return Results.Ok(db.SearchLibraryDocumentsByOwner(deviceId).Select(ToLibraryDocumentDto).ToList());
});

app.MapGet("/library-documents/pending", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var policy = db.GetDevicePolicy(deviceId);
    if (policy is not { } p || !LibraryReviewPolicy.MayReview(ToRole(p.Role), p.DocumentReviewer))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(db.SearchPendingLibraryDocuments().Select(ToLibraryDocumentDto).ToList());
});

// Overview of everything still being written (2026-10-26, "seznam a náhled tvořených dokumentů"): Admin/Modifier
// or a document reviewer. Reading is safe — the content itself stays an encrypted library file, opened client-side.
app.MapGet("/library-documents/in-progress", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var policy = db.GetDevicePolicy(deviceId);
    if (policy is not { } p || (!p.DocumentReviewer && p.Role is not (0 or 1 or 3))) // 3 = Redaktor (2026-11-18)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(db.SearchInProgressLibraryDocuments()
        .Select(d => new LibraryDocumentInProgressDto(ToLibraryDocumentDto(d), db.GetDeviceDisplayName(d.CreatedByDeviceId)))
        .ToList());
});

app.MapGet("/library-documents/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var doc = db.GetLibraryDocument(id);
    if (doc is null)
        return Results.NotFound();

    var versions = db.GetLibraryDocumentVersions(id).Select(ToLibraryDocumentVersionDto).ToList();
    var reviews = db.GetLibraryDocumentReviews(id).Select(ToLibraryDocumentReviewDto).ToList();
    return Results.Ok(new LibraryDocumentDetailDto(ToLibraryDocumentDto(doc), versions, reviews));
});

app.MapPost("/library-documents/{id:guid}/review", (Guid id, HttpRequest request, ReviewLibraryDocumentRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var reviewerDeviceId))
        return Results.Unauthorized();

    var doc = db.GetLibraryDocument(id);
    if (doc is null)
        return Results.NotFound();

    var policy = db.GetDevicePolicy(reviewerDeviceId);
    var submitterId = doc.SubmittedByDeviceId ?? doc.CreatedByDeviceId;
    if (!LibraryReviewPolicy.CanReview(ToRole(policy?.Role), policy?.DocumentReviewer ?? false, reviewerDeviceId.ToString(), submitterId.ToString()))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var approve = string.Equals(body.Decision, "Approved", StringComparison.OrdinalIgnoreCase);
    var reject = string.Equals(body.Decision, "Rejected", StringComparison.OrdinalIgnoreCase);
    if (!approve && !reject)
        return Results.BadRequest("Decision must be 'Approved' or 'Rejected'.");
    if (reject && string.IsNullOrWhiteSpace(body.Comment))
        return Results.BadRequest("Comment is required when rejecting.");

    // Placement on approval (2026-11-18): "{Kategorie}" plus up to three sub-category levels (e.g. "Výuka/Anestezie/Regionální").
    string? folderPath = null;
    if (approve && body.FolderPath is not null && (folderPath = NormalizeLibraryFolder(body.FolderPath)) is null)
        return Results.BadRequest("FolderPath must be 'Category' plus at most three '/Subcategory' levels.");

    var result = approve
        ? db.ApproveLibraryDocumentVersion(id, reviewerDeviceId, body.Comment, folderPath)
        : db.RejectLibraryDocumentVersion(id, reviewerDeviceId, body.Comment!);

    return result is null ? Results.Conflict("Document is not currently awaiting review.") : Results.NoContent();
});

app.MapGet("/admin/library-documents/audit", (HttpRequest request, RelayDatabase db, string? query) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var entries = db.SearchLibraryDocumentReviews(query);
    return Results.Ok(entries.Select(e => new LibraryDocumentReviewEntryDto(e.Id, e.LibraryDocumentId, e.VersionId, e.ReviewerDeviceId, e.Decision, e.Comment, e.DecidedAtUtc)).ToList());
});

// --- Member directory (2026-09-06) — see Contracts.cs's own remarks. Device-authenticated
// (X-Device-Id/X-Device-Secret), same as /library/files — not admin-gated, since any already
// admin-approved device is exactly who this is meant to be visible to.

app.MapPost("/directory/publish", (HttpRequest request, PublishDirectoryEntryRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.DisplayName) || string.IsNullOrWhiteSpace(body.PublicKeyBase64))
        return Results.BadRequest("DisplayName and PublicKeyBase64 are both required.");

    byte[] publicKey;
    try
    {
        publicKey = Convert.FromBase64String(body.PublicKeyBase64);
    }
    catch (FormatException)
    {
        return Results.BadRequest("PublicKeyBase64 is not valid base64.");
    }

    db.UpsertDirectoryEntry(deviceId, body.DisplayName, publicKey, body.AppVersion, body.FormalName, body.Platform, body.HasSharedLibraryKey);
    return Results.Ok();
});

app.MapGet("/directory/members", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var members = db.GetDirectoryMembers(deviceId);
    return Results.Ok(members.Select(m => new DirectoryMemberSummary(m.DeviceId, m.DisplayName, Convert.ToBase64String(m.PublicKey), m.FormalName)).ToList());
});

// 2026-11-02: when each published identity last connected, inactive ones included — the chat list says
// "nepřipojen 3 dny" from this instead of an unexplained "nedostupný". Same device-auth as /directory/members.
app.MapGet("/directory/last-seen", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    return Results.Ok(db.GetDirectoryLastSeen(deviceId).Select(e => new DirectoryLastSeen(Convert.ToBase64String(e.PublicKey), e.LastActiveAtUtc)).ToList());
});

// --- Admin-assigned device policy + notice board (2026-09-24) — see the device_policy/board_posts
// tables' own remarks. Roles and tab visibility used to be decided purely on-device; these make the
// relay the source of truth, with the admin (X-Admin-Secret) setting policy for anyone.

// This device's own policy — device-authenticated, so a member's app can fetch its own role/hidden
// tabs on connect and apply them. Absent row => Unmanaged (role null, no tabs hidden).
app.MapGet("/me/policy", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var policy = db.GetDevicePolicy(deviceId);
    return Results.Ok(new DevicePolicyResponse(policy?.Role, policy?.HiddenTabs ?? Array.Empty<string>(), policy?.DocumentReviewer ?? false, policy?.PiccTeam ?? false));
});

// The e-mail this device's person goes by (2026-10-26): devices with the same e-mail are one person — a fresh device
// inherits the person's policy (never Admin, see InheritPolicyFromSibling) and an admin's later policy change reaches all.
app.MapPost("/me/email", (HttpRequest request, SetDeviceEmailRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var email = body.Email?.Trim() ?? string.Empty;
    var at = email.IndexOf('@');
    if (at <= 0 || email.IndexOf('.', at) <= at + 1 || email.Length > 200 || email.Contains(' '))
        return Results.BadRequest("A valid e-mail is required.");

    db.SetDeviceEmail(deviceId, email);
    db.InheritPolicyFromSibling(deviceId);
    return Results.NoContent();
});

app.MapGet("/admin/users", (HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorizedOrAdminDevice(request, adminSecret, db))
        return Results.Unauthorized();

    var devices = db.GetManagedDevices()
        .Select(d => new ManagedDeviceDto(d.DeviceId, d.DisplayName, d.Role, d.HiddenTabs, d.LastSeenUtc, d.DocumentReviewer, d.AppVersion, d.PiccTeam, d.HasSharedLibraryKey, d.ArimContactId, d.ArimContactName, d.ArimContactEmail))
        .ToList();
    return Results.Ok(devices);
});

app.MapPost("/admin/users/{id:guid}/policy", (HttpRequest request, Guid id, SetDevicePolicyRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    db.SetDevicePolicy(id, body.Role, body.HiddenTabs ?? new List<string>(), body.DocumentReviewer, body.PiccTeam);
    db.ApplyPolicyToSiblings(id, body.Role, body.DocumentReviewer, body.PiccTeam);
    return Results.NoContent();
});

// --- PICC roster (2026-10-12) — see RelayDatabase's picc_status/picc_roster_pointer tables for the
// split access model this mirrors exactly: today's on-call DOCTOR's name is open to any device (same
// trust level as /board below), while the pointer to the full roster file (doctors AND nurses) is
// gated to picc_team/Admin, same check shape as /library-documents/pending above.

app.MapPost("/picc/status", (HttpRequest request, SetPiccStatusRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (!IsPiccTeamOrAdmin(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    db.SetPiccStatus(deviceId, body.ContentBlob);
    return Results.NoContent();
});

app.MapGet("/picc/status", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var status = db.GetPiccStatus();
    return status is null ? Results.NotFound() : Results.Ok(new PiccStatusResponse(status.Value.ContentBlob, status.Value.UpdatedAtUtc));
});

app.MapPost("/picc/roster-pointer", (HttpRequest request, SetPiccRosterPointerRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (!IsPiccTeamOrAdmin(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    db.SetPiccRosterPointer(deviceId, body.LibraryFileId);
    return Results.NoContent();
});

app.MapGet("/picc/roster-pointer", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (!IsPiccTeamOrAdmin(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var pointer = db.GetPiccRosterPointer();
    return pointer is null ? Results.NotFound() : Results.Ok(new PiccRosterPointerResponse(pointer.Value.LibraryFileId, pointer.Value.UpdatedAtUtc));
});

// Opicentrum roster/volno board cache (2026-10-21) — unlike /picc/status above, BOTH verbs are
// Admin/Modifier-gated: the user's own explicit scope decision for this board was "Admin + Modifier"
// access, not open read. Same singleton-blob contract otherwise.

void MapOpicentrumBoard(
    string route,
    string board,
    Action<RelayDatabase, Guid, string> set,
    Func<RelayDatabase, (string ContentBlob, DateTimeOffset UpdatedAtUtc)?> get,
    bool adminOnlyWrite = false)
{
    app.MapPost(route, (HttpRequest request, SetOpicentrumBoardRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    {
        if (!TryGetDeviceAuth(request, db, out var deviceId))
            return Results.Unauthorized();

        var canWrite = adminOnlyWrite ? db.GetDevicePolicy(deviceId)?.Role == 0 : IsAdminOrModifier(db, deviceId);
        if (!canWrite) // Admin or Modifier (Admin only for the staffing config)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        set(db, deviceId, body.ContentBlob);

        // 2026-10-24: tell every other connected Admin/Modifier device the snapshot changed, so their
        // local copy is refreshed in the background and opening the board never waits on a round trip.
        // Fire-and-forget: a failed/missed notification only means that device re-fetches on its next open.
        var frameJson = RelayProtocol.Serialize(new WireFrame { Type = "board-changed", Board = board });
        BroadcastFireAndForget(registry, frameJson, registry.ConnectedDeviceIds().Where(id => id != deviceId && IsAdminOrModifier(db, id)));
        return Results.NoContent();
    });

    app.MapGet(route, (HttpRequest request, RelayDatabase db) =>
    {
        if (!TryGetDeviceAuth(request, db, out var deviceId))
            return Results.Unauthorized();

        if (!IsAdminOrModifier(db, deviceId))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var status = get(db);
        return status is null ? Results.NotFound() : Results.Ok(new OpicentrumBoardResponse(status.Value.ContentBlob, status.Value.UpdatedAtUtc));
    });
}

MapOpicentrumBoard("/opicentrum-roster-board", "roster", (db, id, blob) => db.SetOpicentrumRosterBoard(id, blob), db => db.GetOpicentrumRosterBoard());
MapOpicentrumBoard("/opicentrum-volno-board", "volno", (db, id, blob) => db.SetOpicentrumVolnoBoard(id, blob), db => db.GetOpicentrumVolnoBoard());
// Position-suggestion staffing config (2026-10-25, POZICE_NAVRH_PLAN.md) — older clients ignore its "board-changed" push.
MapOpicentrumBoard("/opicentrum-staffing-config", "staffing", (db, id, blob) => db.SetOpicentrumStaffingConfig(id, blob), db => db.GetOpicentrumStaffingConfig());

// --- Duty roster (Kalendář služeb). Every member sees the calendar live and may sign up for a free day under their own
// name (pending); Admin/Modifier confirm, release and edit anything. First write wins (409 for the second). The workbook is
// regenerated from the uploaded template on demand, so the Admin/Modifier devices keep a current xlsx.

static bool TryParseDutyDate(string? text, out DateOnly date)
    => DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date);

static IResult DutyResultToHttp(DutyResult result) => result switch
{
    DutyResult.Ok => Results.NoContent(),
    DutyResult.NotFound => Results.NotFound(),
    DutyResult.Conflict => Results.Conflict("Tento den už je obsazený nebo čeká na schválení."),
    DutyResult.NotPaired => Results.UnprocessableEntity("Nejste spárováni se jménem v kalendáři."),
    DutyResult.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
    _ => Results.BadRequest("Neplatný požadavek."),
};

void PushDutyChanged(RelayDatabase db, ConnectionRegistry registry, Guid exceptDeviceId)
{
    var frameJson = RelayProtocol.Serialize(new WireFrame { Type = "duty-changed" });
    BroadcastFireAndForget(registry, frameJson, registry.ConnectedDeviceIds().Where(id => id != exceptDeviceId));
}

app.MapGet("/duty/calendar", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    // ?calendar=afternoon selects Odpolední směny; no parameter (every client before it) is the robot calendar.
    if (RelayDatabase.NormalizeDutyCalendar(request.Query["calendar"]) is not { } calendar)
        return Results.BadRequest("Neznámý kalendář.");
    return Results.Ok(db.GetDutyCalendar(deviceId, IsAdminOrModifier(db, deviceId), calendar));
});

IResult RunDutyWrite(HttpRequest request, RelayDatabase db, ConnectionRegistry registry, bool managerOnly, Func<Guid, bool, DutyResult> write)
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    var manager = IsAdminOrModifier(db, deviceId);
    if (managerOnly && !manager)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var result = write(deviceId, manager);
    if (result == DutyResult.Ok)
        PushDutyChanged(db, registry, deviceId);
    return DutyResultToHttp(result);
}

app.MapPost("/duty/claim", (HttpRequest request, DutyDateRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    !TryParseDutyDate(body.Date, out var date) || RelayDatabase.NormalizeDutyCalendar(body.Calendar) is not { } calendar ? Results.BadRequest("Neplatný požadavek.")
        : RunDutyWrite(request, db, registry, false, (id, manager) => db.ClaimDuty(id, date, manager, calendar)));

app.MapPost("/duty/release", (HttpRequest request, DutyDateRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    !TryParseDutyDate(body.Date, out var date) || RelayDatabase.NormalizeDutyCalendar(body.Calendar) is not { } calendar ? Results.BadRequest("Neplatný požadavek.")
        : RunDutyWrite(request, db, registry, false, (id, manager) => db.ReleaseDuty(id, date, manager, calendar)));

app.MapPost("/duty/confirm", (HttpRequest request, DutyDateRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    !TryParseDutyDate(body.Date, out var date) || RelayDatabase.NormalizeDutyCalendar(body.Calendar) is not { } calendar ? Results.BadRequest("Neplatný požadavek.")
        : RunDutyWrite(request, db, registry, true, (id, _) => db.ConfirmDuty(id, date, calendar)));

app.MapPost("/duty/set", (HttpRequest request, DutySetRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    !TryParseDutyDate(body.Date, out var date) || RelayDatabase.NormalizeDutyCalendar(body.Calendar) is not { } calendar ? Results.BadRequest("Neplatný požadavek.")
        : RunDutyWrite(request, db, registry, true, (id, _) => db.SetDuty(id, date, body.Person, calendar)));

// Robotická operativa only: the person on duty records when it ended (today), Admin/Modifier can do it for any day; only Admin/Modifier mark a day as really held.
app.MapPost("/duty/end", (HttpRequest request, DutyEndRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    !TryParseDutyDate(body.Date, out var date) ? Results.BadRequest("Neplatný požadavek.")
        : RunDutyWrite(request, db, registry, false, (id, manager) => db.SetDutyEnd(id, manager, date, body.Time)));

app.MapPost("/duty/held", (HttpRequest request, DutyHeldRequest body, RelayDatabase db, ConnectionRegistry registry) =>
    !TryParseDutyDate(body.Date, out var date) ? Results.BadRequest("Neplatný požadavek.")
        : RunDutyWrite(request, db, registry, true, (_, _) => db.SetDutyHeld(date, body.Held)));

// An Admin/Modifier device posts what it read from Opicentrum (staff names now and then, the month's afternoon column every time); the relay
// stores the names, completes the list's surnames and makes the afternoon calendar say what Opicentrum says. Idempotent: no change, no push.
app.MapPost("/duty/opicentrum", (HttpRequest request, DutyOpicentrumRequest body, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if ((body.Names?.Count ?? 0) > 5000 || (body.Afternoon?.Count ?? 0) > 100 || (body.Robot?.Count ?? 0) > 100)
        return Results.BadRequest("Neplatný požadavek.");

    var result = db.ApplyDutyOpicentrum(deviceId, body.Names, body.Afternoon, body.Robot);
    if (result.Changed)
        PushDutyChanged(db, registry, deviceId);
    return Results.Ok(result);
});

app.MapGet("/duty/pairing", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    return Results.Ok(db.GetDutyPairing());
});

app.MapPost("/duty/pair", (HttpRequest request, DutyPairRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    return DutyResultToHttp(db.PairDuty(body.Name, body.DeviceId));
});

// Raw xlsx as the request body. Used for the first import and for "Znovu importovat" after the file was edited in Excel.
app.MapPost("/duty/import", async (HttpRequest request, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer);
    if (buffer.Length is 0 or > 20 * 1024 * 1024)
        return Results.BadRequest("Soubor je prázdný nebo příliš velký.");

    DutyParsedWorkbook parsed;
    try
    {
        buffer.Position = 0;
        parsed = DutyWorkbook.Parse(buffer);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Results.BadRequest($"Soubor se nepodařilo přečíst: {ex.Message}");
    }

    db.ImportDuty(buffer.ToArray(), parsed, db.GetDeviceDisplayName(deviceId));
    PushDutyChanged(db, registry, deviceId);
    return Results.Ok(db.GetDutyCalendar(deviceId, true));
});

app.MapGet("/duty/xlsx", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    if (long.TryParse(request.Query["since"], out var since) && since == db.GetDutyRevision())
        return Results.StatusCode(StatusCodes.Status304NotModified);

    var workbook = db.GetDutyWorkbook();
    if (workbook is null)
        return Results.NotFound();
    request.HttpContext.Response.Headers["X-Duty-Revision"] = workbook.Value.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
    return Results.File(workbook.Value.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Robotická operativa.xlsx");
});

// Notice board. Posting is gated on the caller's assigned role (Admin=0/Modifier=1) — reading is
// open to any member. content_blob is opaque ciphertext (encrypted client-side with the shared
// community key), so the relay never sees the message text.
app.MapPost("/board", (HttpRequest request, CreateBoardPostRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (!IsAdminOrModifier(db, deviceId)) // Admin or Modifier only
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.ContentBlob))
        return Results.BadRequest("Empty post.");

    var postId = db.InsertBoardPost(deviceId, body.ContentBlob);
    return Results.Ok(new { id = postId });
});

app.MapGet("/board", (HttpRequest request, RelayDatabase db, int? limit) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var posts = db.GetBoardPosts(Math.Clamp(limit ?? 50, 1, 200))
        .Select(p => new BoardPostDto(p.Id, p.AuthorDeviceId, p.AuthorDisplayName, p.ContentBlob, p.CreatedAtUtc))
        .ToList();
    return Results.Ok(posts);
});

app.MapDelete("/board/{id:guid}", (HttpRequest request, Guid id, RelayDatabase db) =>
{
    // Admin-secret holder, or a device whose role is Admin/Modifier (2026-11-06), may delete anyone's post;
    // any other device only its own.
    if (IsAdminAuthorized(request, adminSecret))
        return db.DeleteBoardPost(id, null) ? Results.NoContent() : Results.NotFound();

    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (IsAdminOrModifier(db, deviceId))
        return db.DeleteBoardPost(id, null) ? Results.NoContent() : Results.NotFound();
    return db.DeleteBoardPost(id, deviceId) ? Results.NoContent() : Results.NotFound();
});

// Edit a post (2026-11-06): Admin/Modifier may rewrite any post. The new text is encrypted client-side
// with the shared community key exactly like a new post, so the relay still never sees plaintext.
app.MapPut("/board/{id:guid}", (HttpRequest request, Guid id, CreateBoardPostRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.ContentBlob))
        return Results.BadRequest("Empty post.");

    return db.UpdateBoardPost(id, body.ContentBlob) ? Results.NoContent() : Results.NotFound();
});

// --- Oznámení archive in Chaty (2026-11-29): a tree of tabs/folders with notices in it. Everyone reads (one snapshot call);
// Admin/Modifier devices write. Notice text is ciphertext (shared community key), exactly like the board above.
app.MapGet("/notices", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();
    var sections = db.ListNoticeSections().Select(s => new NoticeSectionDto(s.Id, s.ParentId, s.Name, s.SortOrder)).ToList();
    var notices = db.ListNotices(1000)
        .Select(n => new NoticeDto(n.Id, n.SectionId, n.ContentBlob, n.Important, n.CreatedAtUtc, n.UpdatedAtUtc, n.ExpiresAtUtc, n.AuthorDeviceId, n.AuthorDisplayName))
        .ToList();
    return Results.Ok(new NoticesSnapshotDto(sections, notices));
});

app.MapPost("/notices/sections", (HttpRequest request, CreateNoticeSectionRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var name = body.Name?.Trim() ?? "";
    if (name.Length is 0 or > 60) return Results.BadRequest("Name is required (at most 60 characters).");
    var created = db.CreateNoticeSection(body.ParentId, name);
    return created is null
        ? Results.BadRequest("Parent does not exist or the structure would be deeper than 3 levels.")
        : Results.Ok(new NoticeSectionDto(created.Id, created.ParentId, created.Name, created.SortOrder));
});

app.MapPut("/notices/sections/{id:guid}", (HttpRequest request, Guid id, RenameNoticeSectionRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var name = body.Name?.Trim() ?? "";
    if (name.Length is 0 or > 60) return Results.BadRequest("Name is required (at most 60 characters).");
    return db.RenameNoticeSection(id, name) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/notices/sections/{id:guid}/move", (HttpRequest request, Guid id, MoveNoticeSectionRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return db.MoveNoticeSection(id, body.ParentId) ? Results.NoContent() : Results.BadRequest("Cannot move there (missing, inside itself, or deeper than 3 levels).");
});

app.MapPost("/notices/sections/{id:guid}/reorder", (HttpRequest request, Guid id, bool up, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return db.ReorderNoticeSection(id, up) ? Results.NoContent() : Results.NotFound();
});

app.MapDelete("/notices/sections/{id:guid}", (HttpRequest request, Guid id, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return db.DeleteNoticeSection(id) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/notices", (HttpRequest request, SaveNoticeRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.ContentBlob) || body.ContentBlob.Length > 40_000) return Results.BadRequest("Content is required (at most ~40 kB).");
    if (body.SectionId is { } section && !db.NoticeSectionExists(section)) return Results.BadRequest("Unknown section.");
    var id = db.CreateNotice(body.SectionId, body.ContentBlob, body.Important, body.ExpiresAtUtc, deviceId);
    return Results.Ok(new { id });
});

app.MapPut("/notices/{id:guid}", (HttpRequest request, Guid id, SaveNoticeRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.ContentBlob) || body.ContentBlob.Length > 40_000) return Results.BadRequest("Content is required (at most ~40 kB).");
    if (body.SectionId is { } section && !db.NoticeSectionExists(section)) return Results.BadRequest("Unknown section.");
    return db.UpdateNotice(id, body.SectionId, body.ContentBlob, body.Important, body.ExpiresAtUtc) ? Results.NoContent() : Results.NotFound();
});

app.MapDelete("/notices/{id:guid}", (HttpRequest request, Guid id, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId)) return Results.Unauthorized();
    if (!IsAdminOrModifier(db, deviceId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return db.DeleteNotice(id) ? Results.NoContent() : Results.NotFound();
});

// --- Shared-library-key escrow (2026-09-11) — see the wrapped_library_keys table's own remarks.
// Device-authenticated, not admin-gated: the same "any already-approved device" trust as the
// directory and library. The relay only stores/serves opaque ML-KEM ciphertext it cannot read.

app.MapPost("/library/wrapped-keys", (HttpRequest request, PublishWrappedKeyRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    if (body.RecipientDeviceId == Guid.Empty || string.IsNullOrWhiteSpace(body.WrappedBlob))
        return Results.BadRequest("RecipientDeviceId and WrappedBlob are both required.");

    db.UpsertWrappedLibraryKey(body.RecipientDeviceId, body.WrappedBlob);
    return Results.Ok();
});

app.MapGet("/library/wrapped-key", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var blob = db.GetWrappedLibraryKey(deviceId);
    return blob is null ? Results.NotFound() : Results.Ok(new WrappedKeyResponse(blob));
});

// --- Shared diagnostics log (2026-09-10) — see Contracts.cs's own remarks.

app.MapPost("/diagnostics/logs", (HttpRequest request, ReportDiagnosticLogRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.Level) || string.IsNullOrWhiteSpace(body.Message))
        return Results.BadRequest("Level and Message are both required.");

    db.InsertDiagnosticLog(deviceId, body.Level, body.Message, body.Context, body.ExceptionDetails);
    return Results.Ok();
});

app.MapGet("/diagnostics/logs", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var limitRaw = request.Query["limit"].ToString();
    var limit = int.TryParse(limitRaw, out var parsed) ? Math.Clamp(parsed, 1, 500) : 100;

    var entries = db.GetRecentDiagnosticLogs(limit);
    return Results.Ok(entries.Select(e => new DiagnosticLogEntryDto(e.Id, e.DeviceDisplayName, e.Level, e.Message, e.Context, e.ExceptionDetails, e.CreatedAtUtc)).ToList());
});

// --- Per-device app log (2026-09-26): every device uploads its own AppLog lines; only the admin reads them.

app.MapPost("/diagnostics/applog", (HttpRequest request, AppLogUploadRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (body.Kind is not ("errors" or "metrics") || body.Lines is null || body.Lines.Count > 2000)
        return Results.BadRequest("Kind must be 'errors' or 'metrics', at most 2000 lines per request.");

    var lines = body.Lines.Select(l => l.Length > 4000 ? l[..4000] : l).ToList();
    if (lines.Count > 0)
        db.AppendAppLogLines(deviceId, body.Kind, lines, body.AppVersion);
    return Results.Ok();
});

app.MapGet("/admin/applog/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var kind = request.Query["kind"].ToString() is "metrics" ? "metrics" : "errors";
    var limit = int.TryParse(request.Query["limit"].ToString(), out var parsed) ? Math.Clamp(parsed, 1, 5000) : 300;
    return Results.Ok(db.GetAppLogLines(id, kind, limit));
});

// --- Logbook catalog sync (2026-09-10) — see Contracts.cs's own remarks.

app.MapPost("/logbook/checklists", (HttpRequest request, LogbookChecklistDto body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.Name))
        return Results.BadRequest("Name is required.");

    db.UpsertLogbookChecklist(body.Id, body.Name, System.Text.Json.JsonSerializer.Serialize(body.Items), body.CreatedAtUtc);
    return Results.Ok();
});

app.MapGet("/logbook/checklists", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var entries = db.GetLogbookChecklists();
    return Results.Ok(entries.Select(e => new LogbookChecklistDto(e.Id, e.Name, System.Text.Json.JsonSerializer.Deserialize<List<string>>(e.ItemsJson) ?? [], e.CreatedAtUtc)).ToList());
});

app.MapPost("/logbook/procedure-types", (HttpRequest request, LogbookProcedureTypeDto body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.Name) || string.IsNullOrWhiteSpace(body.Abbreviation) || string.IsNullOrWhiteSpace(body.Category))
        return Results.BadRequest("Name, Abbreviation, and Category are all required.");

    db.UpsertLogbookProcedureType(body.Id, body.Name, body.Abbreviation, body.Category, body.CreatedAtUtc);
    return Results.Ok();
});

app.MapGet("/logbook/procedure-types", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var entries = db.GetLogbookProcedureTypes();
    return Results.Ok(entries.Select(e => new LogbookProcedureTypeDto(e.Id, e.Name, e.Abbreviation, e.Category, e.CreatedAtUtc)).ToList());
});

// Deletion (2026-09-10) — device-authenticated same as everything else here, not restricted to
// the uploader/creator: the app's own RoleAccessPolicy (Modifier/Admin for either catalog) is what
// actually gates who gets to press the button, same trust model this whole sync feature already
// has (the relay trusts any already-activated device, RBAC is enforced client-side throughout).
app.MapDelete("/logbook/checklists/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    db.DeleteLogbookChecklist(id);
    return Results.NoContent();
});

app.MapDelete("/logbook/procedure-types/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    db.DeleteLogbookProcedureType(id);
    return Results.NoContent();
});

// --- Shared company phone/extension directory (2026-09-20) — see Contracts.cs's own remarks.

app.MapPost("/contacts", (HttpRequest request, SharedContactDto body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.DisplayName))
        return Results.BadRequest("DisplayName is required.");

    db.UpsertSharedContact(body.Id, body.DisplayName, body.Phone, body.Note, body.SortOrder, body.CreatedAtUtc, body.Email);
    return Results.Ok();
});

app.MapGet("/contacts", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var entries = db.GetSharedContacts();
    return Results.Ok(entries.Select(e => new SharedContactDto(e.Id, e.DisplayName, e.Phone, e.Note, e.SortOrder, e.CreatedAtUtc, e.Email)).ToList());
});

app.MapDelete("/contacts/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    db.DeleteSharedContact(id);
    return Results.NoContent();
});

// --- Document download audit log (2026-09-30, user's own ask: "bude log kdo co kdy stahl podle
// dokumentu vyhledatelny") — WRITE is device-authed (any already-activated device, same as /contacts
// above), SEARCH is admin-only (see RelayDatabase's document_downloads table for why).
app.MapPost("/document-downloads", (HttpRequest request, DocumentDownloadLogRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.DocumentTitle))
        return Results.BadRequest("DocumentTitle is required.");

    db.LogDocumentDownload(Guid.NewGuid(), deviceId, body.DisplayName, body.DocumentTitle, body.SourceLibraryFileId, DateTimeOffset.UtcNow);
    return Results.Ok();
});

app.MapGet("/admin/document-downloads", (HttpRequest request, RelayDatabase db, string? query) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var entries = db.SearchDocumentDownloads(query);
    return Results.Ok(entries.Select(e => new DocumentDownloadEntryDto(e.Id, e.DeviceId, e.DisplayName, e.DocumentTitle, e.SourceLibraryFileId, e.DownloadedAtUtc)).ToList());
});

// Admin-only bulk import (2026-09-29, one-off: "Telefonní seznam ARIM.xlsx") — admin-secret-authed
// rather than device-authed like the three endpoints above, since this call never comes from the
// app itself, only from a one-time operator script that has no device identity of its own. Appends
// after whatever SortOrder already exists so it never clobbers the manually-ordered entries above it.
app.MapPost("/admin/contacts/bulk-import", (HttpRequest request, List<SharedContactImportRow> rows, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    var nextSortOrder = db.GetSharedContacts().Select(c => c.SortOrder).DefaultIfEmpty(-1).Max() + 1;
    var now = DateTimeOffset.UtcNow;
    foreach (var row in rows)
    {
        if (string.IsNullOrWhiteSpace(row.DisplayName)) continue;
        db.UpsertSharedContact(Guid.NewGuid(), row.DisplayName, row.Phone, row.Note, nextSortOrder, now);
        nextSortOrder++;
    }
    return Results.Ok(new { imported = rows.Count });
});

// Admin-only bulk rename (2026-09-30, "- služební" relabeling of two ARIM-imported entries) — same
// admin-secret-authed shape as bulk-import right above, for the same reason (an operator script, not
// the app itself, is the caller).
app.MapPost("/admin/contacts/rename", (HttpRequest request, List<SharedContactRenameRow> rows, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.Unauthorized();

    foreach (var row in rows)
    {
        if (string.IsNullOrWhiteSpace(row.DisplayName)) continue;
        db.RenameSharedContact(row.Id, row.DisplayName);
    }
    return Results.Ok(new { renamed = rows.Count });
});

// --- Shared company workplace catalog (2026-09-20, NOTIFICATION_HUB_SPEC.md Phase 5) — mirrors
// the /contacts endpoints right above exactly; see Contracts.cs's own remarks.

app.MapPost("/workplaces", (HttpRequest request, WorkplaceDto body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(body.Name))
        return Results.BadRequest("Name is required.");

    db.UpsertWorkplace(body.Id, body.Name, body.Description, body.CreatedAtUtc);
    return Results.Ok();
});

app.MapGet("/workplaces", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var entries = db.GetWorkplaces();
    return Results.Ok(entries.Select(e => new WorkplaceDto(e.Id, e.Name, e.Description, e.CreatedAtUtc)).ToList());
});

app.MapDelete("/workplaces/{id:guid}", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    db.DeleteWorkplace(id);
    return Results.NoContent();
});

// Live sál status board (2026-10-13, user's own ask on Nástěnka). Any authenticated device may set
// ANY sál's status — the relay has no way to verify "this device really is on that sál" (the rozpis/
// WorkAssignment is local-only, never uploaded); the own-sál-only restriction for a plain Viewer is
// enforced client-side only. The curated list of possible status VALUES is Admin/Modifier-gated here,
// same role check as the notice board above.
app.MapGet("/room-status", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    var statuses = db.GetRoomStatuses()
        .Select(s => new RoomStatusDto(s.WorkplaceId, s.WorkplaceName, s.StatusText, s.UpdatedByDisplayName, s.UpdatedAtUtc, s.NoteText))
        .ToList();
    return Results.Ok(statuses);
});

app.MapPost("/room-status", (HttpRequest request, SetRoomStatusRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(body.WorkplaceName))
        return Results.BadRequest("WorkplaceName is required.");
    // 2026-10-22 bugfix: StatusText used to be mandatory on every save, which silently blocked
    // saving JUST a note (e.g. a sál with no status chosen yet) — now either field alone is enough.
    if (string.IsNullOrWhiteSpace(body.StatusText) && string.IsNullOrWhiteSpace(body.NoteText))
        return Results.BadRequest("StatusText or NoteText is required.");

    db.UpsertRoomStatus(body.WorkplaceId, body.WorkplaceName, body.StatusText, body.NoteText, deviceId);
    return Results.Ok();
});

app.MapGet("/room-status/options", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    return Results.Ok(db.GetRoomStatusOptions());
});

app.MapPost("/room-status/options", (HttpRequest request, SetRoomStatusOptionsRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (!IsAdminOrModifier(db, deviceId)) // Admin or Modifier only — same gate as the notice board
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    db.ReplaceRoomStatusOptions(body.Options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList());
    return Results.Ok();
});

// Curated note list (2026-10-14, user's own ask) — same shape and same Admin/Modifier-only write as
// /room-status/options above, see room_status_notes' own schema remarks for why it's a separate list.
app.MapGet("/room-status/notes", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    return Results.Ok(db.GetRoomStatusNoteOptions());
});

app.MapPost("/room-status/notes", (HttpRequest request, SetRoomStatusNoteOptionsRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    if (!IsAdminOrModifier(db, deviceId)) // Admin or Modifier only — same gate as the notice board
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    db.ReplaceRoomStatusNoteOptions(body.Options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList());
    return Results.Ok();
});

// Remote config / feature flags (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone F) — any
// already-activated device may READ the whole set (same device-authenticated tier as
// /room-status/options above); only the admin secret may WRITE, same gate as every other /admin/*
// route (see IsAdminAuthorized's own remarks) — deliberately not Admin-role-gated like
// /room-status/options, since a flag here can gate things an Admin DEVICE's own build might not
// agree with yet (e.g. rolling a new feature back for everyone except the person physically holding
// the admin secret).
app.MapGet("/config", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out _))
        return Results.Unauthorized();

    return Results.Ok(new RemoteConfigResponse(db.GetRemoteConfig()));
});

app.MapPost("/admin/config", (HttpRequest request, SetRemoteConfigRequest body, RelayDatabase db) =>
{
    if (!IsAdminAuthorized(request, adminSecret))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(body.Key))
        return Results.BadRequest("Key is required.");

    if (body.Value is null)
        db.DeleteRemoteConfigValue(body.Key);
    else
        db.SetRemoteConfigValue(body.Key, body.Value);
    return Results.Ok();
});

// Unencrypted chat (2026-11-21, plans/ACCOUNTS_MULTIDEVICE_PLAN.md Milestone C) — a classic server-stored chat for
// every device of a person (devices sharing an e-mail), deliberately NOT end-to-end encrypted (see the plain_chats
// tables' schema remarks). All device-authenticated; a chat the caller isn't part of answers 404, not 403.
app.MapGet("/plain-chats/people", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    var seen = new HashSet<Guid>();
    var people = new List<PlainChatPersonDto>();
    foreach (var member in db.GetDirectoryMembers(deviceId))
    {
        if (mine.Contains(member.DeviceId) || seen.Contains(member.DeviceId)) continue;
        var personDevices = db.GetPersonDevices(member.DeviceId);
        foreach (var sibling in personDevices) seen.Add(sibling); // one entry per person
        people.Add(new PlainChatPersonDto(member.DeviceId, member.DisplayName, personDevices.ToList()));
    }
    return Results.Ok(people);
});

app.MapGet("/plain-chats", (HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    var chats = db.GetPlainChatsForDevices(mine)
        .Select(chat => BuildPlainChatDto(db, chat, mine))
        .OrderByDescending(chat => chat.LastMessageAtUtc ?? DateTimeOffset.MinValue)
        .ToList();
    return Results.Ok(chats);
});

app.MapPost("/plain-chats", (HttpRequest request, CreatePlainChatRequest body, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    var requested = (body.MemberDeviceIds ?? []).Where(id => id != Guid.Empty && !mine.Contains(id)).Distinct().ToList();
    if (requested.Count == 0)
        return Results.BadRequest("Choose at least one other person.");
    if (requested.Count > 50)
        return Results.BadRequest("A chat can have at most 50 people.");

    var known = db.GetDeviceDisplayNames(requested);
    if (requested.Any(id => !known.ContainsKey(id)))
        return Results.BadRequest("Unknown member.");

    // Two chosen devices of the same person are one member.
    var people = new List<Guid>();
    var covered = new HashSet<Guid>();
    foreach (var id in requested)
    {
        if (covered.Contains(id)) continue;
        foreach (var sibling in db.GetPersonDevices(id)) covered.Add(sibling);
        people.Add(id);
    }

    var title = body.Title?.Trim();
    if (title is { Length: > 80 })
        return Results.BadRequest("Title is too long.");
    var isGroup = people.Count > 1 || !string.IsNullOrEmpty(title);

    if (!isGroup)
    {
        // A 1:1 with the same person is reused, never duplicated.
        var other = db.GetPersonDevices(people[0]);
        var existing = db.GetPlainChatsForDevices(mine).FirstOrDefault(chat =>
            !chat.IsGroup && chat.MemberDeviceIds.All(m => mine.Contains(m) || other.Contains(m)) && chat.MemberDeviceIds.Any(other.Contains));
        if (existing is not null)
            return Results.Ok(BuildPlainChatDto(db, existing, mine));
    }

    var chatId = db.CreatePlainChat(deviceId, string.IsNullOrEmpty(title) ? null : title, isGroup, people.Append(deviceId));
    return Results.Ok(BuildPlainChatDto(db, db.GetPlainChat(chatId)!, mine));
});

app.MapGet("/plain-chats/{id:guid}/messages", (Guid id, long? after, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    var messages = db.GetPlainMessages(id, after ?? 0, 200);
    var names = db.GetDeviceDisplayNames(messages.Select(m => m.SenderDeviceId));
    return Results.Ok(messages.Select(m => ToPlainMessageDto(m, names, mine)).ToList());
});

app.MapPost("/plain-chats/{id:guid}/messages", (Guid id, HttpRequest request, SendPlainMessageRequest body, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    var text = body.Body?.Trim();
    if (string.IsNullOrEmpty(text))
        return Results.BadRequest("Message is empty.");
    if (text.Length > 4000)
        return Results.BadRequest("Message is too long.");

    var message = db.AppendPlainMessage(id, deviceId, text, body.Id);
    PushPlainChatChanged(db, registry, id, chat.MemberDeviceIds, except: deviceId);
    return Results.Ok(ToPlainMessageDto(message, db.GetDeviceDisplayNames([deviceId]), mine));
});

// A file of any type as a message (2026-11-23, Verze B). Raw body, ?fileName= and an optional ?clientId= (same retry idempotency as a
// text message). The text part says "📎 name" so an app that predates attachments still shows something sensible.
const long MaxPlainAttachmentBytes = 50L * 1024 * 1024;
app.MapPost("/plain-chats/{id:guid}/attachments", async (Guid id, HttpRequest request, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    var fileName = Path.GetFileName(request.Query["fileName"].ToString().Trim());
    if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 200)
        return Results.BadRequest("fileName is required (at most 200 characters).");
    Guid? clientId = Guid.TryParse(request.Query["clientId"].ToString(), out var parsedClientId) ? parsedClientId : null;

    // A retry of a send that already went through must not store the file a second time.
    var attachmentId = Guid.NewGuid();
    var path = db.GetPlainAttachmentPath(attachmentId);
    long size;
    try
    {
        await using (var file = File.Create(path))
        {
            var chunk = new byte[81920];
            int read;
            size = 0;
            while ((read = await request.Body.ReadAsync(chunk)) > 0)
            {
                size += read;
                if (size > MaxPlainAttachmentBytes)
                {
                    file.Close();
                    File.Delete(path);
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }
                await file.WriteAsync(chunk.AsMemory(0, read));
            }
        }
    }
    catch
    {
        try { File.Delete(path); } catch { }
        throw;
    }
    if (size == 0)
    {
        File.Delete(path);
        return Results.BadRequest("The file is empty.");
    }

    var message = db.AppendPlainMessage(id, deviceId, $"📎 {fileName}", clientId, attachmentId, fileName, size);
    if (message.AttachmentId != attachmentId)
        File.Delete(path); // the client id was already used — the earlier message (and its file) stands
    PushPlainChatChanged(db, registry, id, chat.MemberDeviceIds, except: deviceId);
    return Results.Ok(ToPlainMessageDto(message, db.GetDeviceDisplayNames([deviceId]), mine));
});

app.MapGet("/plain-chats/{id:guid}/attachments/{attachmentId:guid}", (Guid id, Guid attachmentId, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();
    if (db.FindPlainAttachmentMessage(id, attachmentId) is not { } message)
        return Results.NotFound();

    var path = db.GetPlainAttachmentPath(attachmentId);
    return File.Exists(path) ? Results.File(path, "application/octet-stream") : Results.NotFound();
});

// Delete one of the caller's OWN messages (any device of the same person may), 2026-11-22. The row stays with a "deleted" text so
// the other members' cursors and the chat list's last-message line stay consistent; members are told via the usual push.
app.MapDelete("/plain-chats/{id:guid}/messages/{seq:long}", (Guid id, long seq, HttpRequest request, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    if (!db.DeletePlainMessage(id, seq, mine.ToList()))
        return Results.NotFound();

    PushPlainChatChanged(db, registry, id, chat.MemberDeviceIds, except: deviceId);
    return Results.NoContent();
});

app.MapGet("/plain-chats/{id:guid}/members", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    var canManage = chat.IsGroup && CanManagePlainChat(db, chat, deviceId, mine);
    var names = db.GetDeviceDisplayNames(chat.MemberDeviceIds);
    return Results.Ok(chat.MemberDeviceIds
        .Select(m => new PlainChatMemberDto(m, names.GetValueOrDefault(m, "?"), mine.Contains(m), canManage && !mine.Contains(m), canManage))
        .OrderByDescending(m => m.IsMe).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList());
});

// People who could still be added to a group: everyone published in the directory whose person isn't a member yet.
app.MapGet("/plain-chats/{id:guid}/addable", (Guid id, HttpRequest request, RelayDatabase db) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    return Results.Ok(AddablePlainChatPeople(db, chat, deviceId));
});

app.MapPost("/plain-chats/{id:guid}/members", (Guid id, HttpRequest request, AddPlainChatMemberRequest body, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();
    if (!chat.IsGroup)
        return Results.BadRequest("Only a group can get more people — start a new group instead.");
    if (!CanManagePlainChat(db, chat, deviceId, mine))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (chat.MemberDeviceIds.Count >= 50)
        return Results.BadRequest("A chat can have at most 50 people.");
    if (!AddablePlainChatPeople(db, chat, deviceId).Any(p => p.DeviceId == body.MemberDeviceId))
        return Results.BadRequest("That person can't be added (unknown, or already in the chat).");

    db.AddPlainChatMember(id, body.MemberDeviceId);
    PushPlainChatChanged(db, registry, id, chat.MemberDeviceIds.Append(body.MemberDeviceId), except: deviceId);
    return Results.NoContent();
});

// Renaming a group (2026-11-23, Verze B): founder or an Admin/Modifier, like adding/removing people. Everyone in it refreshes.
app.MapPut("/plain-chats/{id:guid}/title", (Guid id, HttpRequest request, RenamePlainChatRequest body, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();
    if (!chat.IsGroup)
        return Results.BadRequest("Only a group has a name.");
    if (!CanManagePlainChat(db, chat, deviceId, mine))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var title = body.Title?.Trim();
    if (title is { Length: > 100 })
        return Results.BadRequest("The name can have at most 100 characters.");
    db.RenamePlainChat(id, string.IsNullOrEmpty(title) ? null : title);
    PushPlainChatChanged(db, registry, id, chat.MemberDeviceIds, except: deviceId);
    return Results.NoContent();
});

// Leaving (the target is one of the caller's own devices) is always allowed; removing someone else needs the founder or an Admin/Modifier.
app.MapDelete("/plain-chats/{id:guid}/members/{memberDeviceId:guid}", (Guid id, Guid memberDeviceId, HttpRequest request, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!TryGetDeviceAuth(request, db, out var deviceId))
        return Results.Unauthorized();

    var mine = db.GetPersonDevices(deviceId);
    if (db.GetPlainChat(id) is not { } chat || !chat.MemberDeviceIds.Any(mine.Contains))
        return Results.NotFound();

    var target = db.GetPersonDevices(memberDeviceId);
    var removing = chat.MemberDeviceIds.Where(target.Contains).ToList();
    if (removing.Count == 0)
        return Results.NotFound();
    if (!target.Overlaps(mine) && (!chat.IsGroup || !CanManagePlainChat(db, chat, deviceId, mine)))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    db.RemovePlainChatMembers(id, removing);
    // Everyone who was in the chat (the removed person included) refreshes their list.
    PushPlainChatChanged(db, registry, id, chat.MemberDeviceIds, except: deviceId);
    return Results.NoContent();
});

app.Map("/ws", async (HttpContext context, RelayDatabase db, ConnectionRegistry registry) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var ct = context.RequestAborted;

    var authFrame = await RelayProtocol.ReceiveFrameAsync(socket, ct);
    if (authFrame is not { Type: "auth", DeviceId: { } deviceId, Secret: { } secret } || !db.TryAuthenticate(deviceId, secret))
    {
        if (socket.State == WebSocketState.Open)
        {
            await RelayProtocol.SendFrameAsync(socket, new WireFrame { Type = "authResult", Success = false }, ct);
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Authentication failed", CancellationToken.None);
        }
        return;
    }

    await RelayProtocol.SendFrameAsync(socket, new WireFrame { Type = "authResult", Success = true }, ct);
    registry.Add(deviceId, socket);

    try
    {
        // Flush anything queued while this device was offline, oldest first. A frame leaves the
        // outbox only once it was actually sent, so a drop mid-flush keeps the rest for next time.
        // Paced (2026-10-22): a client older than 1.92 handles every incoming frame concurrently and has
        // no per-session lock around the ratchet, so a burst of queued frames for one chat made it decrypt
        // them in parallel, fail, and tear its session down ("auto-healing") — seen live as endless
        // re-pairing after every reconnect. A short gap lets those clients finish one frame before the next.
        // A failed send here means the connection is dead in practice; the registry then drops it so the app reconnects (see its remarks).
        await registry.FlushOutboxAsync(deviceId, db, outboxFlushPacing);

        while (socket.State == WebSocketState.Open)
        {
            var frame = await RelayProtocol.ReceiveFrameAsync(socket, ct);
            if (frame is null)
                break;

            // Live delivery when the recipient is connected, otherwise (or if the live send fails)
            // the outbox — never dropped. No ACK protocol in this pass, see WireFrame's remarks.
            if (frame is { Type: "send", RecipientDeviceId: { } recipientId, Envelope: not null })
                await DeliverOrQueueAsync(recipientId, new WireFrame { Type = "deliver", SenderDeviceId = deviceId, Envelope = frame.Envelope }, db, registry, "live delivery");
            else if (frame is { Type: "pairing", RecipientDeviceId: { } pairingRecipientId, PairingInviteBlob: not null })
                await DeliverOrQueueAsync(pairingRecipientId, new WireFrame { Type = "pairing-deliver", SenderDeviceId = deviceId, PairingInviteBlob = frame.PairingInviteBlob }, db, registry, "live delivery");
            else if (frame is { Type: "group-invite", RecipientDeviceId: { } groupInviteRecipientId, GroupInviteBlob: not null })
                await DeliverOrQueueAsync(groupInviteRecipientId, new WireFrame { Type = "group-invite-deliver", SenderDeviceId = deviceId, GroupInviteBlob = frame.GroupInviteBlob }, db, registry, "live delivery");
        }
    }
    finally
    {
        registry.Remove(deviceId, socket);

        // Complete the close handshake gracefully — without this, disposing the raw socket
        // abruptly (whatever ended the loop above: client-initiated close, error, or otherwise)
        // makes ClientWebSocket.CloseAsync on the far end throw "remote party closed the
        // connection without completing the close handshake" instead of returning cleanly.
        try
        {
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            else if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch (WebSocketException)
        {
            // Best-effort — the peer may already be gone (network drop, abrupt process exit).
        }
    }
});

app.Run();

static bool IsTrustedCaller(HttpContext http) =>
    http.Connection.RemoteIpAddress is { } ip && IsPrivateOrLoopback(ip);

/// <summary>LAN, loopback and the wg-easy peers — the callers the relay always trusted by network position; the rate limiter leaves them alone.</summary>
static bool IsPrivateOrLoopback(IPAddress ip)
{
    if (ip.IsIPv4MappedToIPv6)
        ip = ip.MapToIPv4();
    if (IPAddress.IsLoopback(ip))
        return true;

    if (ip.AddressFamily == AddressFamily.InterNetwork)
    {
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC; // fe80::/10, fec0::/10, fc00::/7
}

/// <summary>Routes where a single guess is free for an attacker: they mint credentials or redeem a one-time code/lookup key without any device or admin secret.</summary>
static bool IsStrictRateLimitedPath(string path) =>
    path.Equals("/register", StringComparison.OrdinalIgnoreCase)
    || path.Equals("/self-register", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/activation/", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/join/", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/invitations/", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/onboarding/pickup/", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/download/onboarding/", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/identity-backup/", StringComparison.OrdinalIgnoreCase)
    || path.StartsWith("/chat-history/", StringComparison.OrdinalIgnoreCase)
    || path.Equals("/download/windows/delta", StringComparison.OrdinalIgnoreCase);

/// <summary>A bare file name only — never a path, no traversal (shared by the ops-file upload/download routes).</summary>
static bool IsSafeFileName(string? name) =>
    !string.IsNullOrWhiteSpace(name) && !name.Contains("..") && !name.Contains('/') && !name.Contains('\\')
    && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

static string FormatMegabytes(string path) => $"{new FileInfo(path).Length / 1024.0 / 1024.0:F0} MB";

static IResult ServeJsonFile(string path) =>
    File.Exists(path) ? Results.Content(File.ReadAllText(path), "application/json") : Results.NotFound();

/// <summary>
/// Staged rollout channels (2026-12-23, user's own ask): "dev" (just the admin's own devices), "early"
/// (admin + modifier), or none/"stable" (everyone) — which one a device asks for is decided client-side
/// from its own role (see UpdateService), this relay only serves whatever file exists under that name.
/// Any other string is a channel this relay doesn't need to know about yet ("časem bude asi úrovní víc")
/// — accepted as-is (sanitized to safe characters) rather than hardcoded to a fixed list, so adding one
/// is purely a client + re-upload change, never a relay code change. "stable"/empty/unsafe always means
/// no suffix — the pre-existing filename — so every already-deployed device and upload script keeps
/// working completely unchanged (see [[feedback-version-compatibility]]: dev/early/stable devices talk
/// to this same relay at the same time, so nothing here may depend on everyone being on one version).
/// </summary>
static string? SanitizeChannel(string? channel)
{
    if (string.IsNullOrWhiteSpace(channel) || string.Equals(channel, "stable", StringComparison.OrdinalIgnoreCase))
        return null;
    var lowered = channel.Trim().ToLowerInvariant();
    return lowered.Length <= 32 && lowered.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-') ? lowered : null;
}

/// <summary>"{baseName}.{ext}" for stable, "{baseName}.{channel}.{ext}" otherwise.</summary>
static string ChannelFileName(string baseName, string ext, string? channel) =>
    SanitizeChannel(channel) is { } c ? $"{baseName}.{c}.{ext}" : $"{baseName}.{ext}";

/// <summary>The channel's own file if one was ever uploaded there, else the stable one — so "dev"/"early"
/// simply mirror "stable" until the admin actually publishes something on that channel (first use, or a
/// channel that will never get its own build at all).</summary>
static string ChannelPathOrStable(string downloadsDir, string baseName, string ext, string? channel)
{
    var channelPath = Path.Combine(downloadsDir, ChannelFileName(baseName, ext, channel));
    return File.Exists(channelPath) ? channelPath : Path.Combine(downloadsDir, ChannelFileName(baseName, ext, null));
}

static Task WriteVersionManifestAsync(string versionPath, int versionCode, string versionName) =>
    File.WriteAllTextAsync(versionPath, System.Text.Json.JsonSerializer.Serialize(new UpdateManifest(versionCode, versionName, DateTimeOffset.UtcNow)));

/// <summary>
/// Writes to a temp file next to the target and renames it over the target when complete, so a
/// device downloading (or the delta endpoint reading) at that very moment never sees a half-written
/// APK/zip — a plain File.Create truncated the live file the instant an upload started.
/// </summary>
static async Task WriteFileAtomicAsync(string path, Func<Stream, Task> write)
{
    var tempPath = path + ".uploading";
    await using (var stream = File.Create(tempPath))
        await write(stream);
    File.Move(tempPath, path, overwrite: true);
}

/// <summary>Admin or Modifier (device_policy role 0/1) — the gate for notice-board posts, the Opicentrum boards, room-status options and CMS editor assignment.</summary>
static bool IsAdminOrModifier(RelayDatabase db, Guid deviceId) => db.GetDevicePolicy(deviceId)?.Role is 0 or 1;

/// <summary>
/// Delivers a frame live if the recipient is connected right now, otherwise queues it in the outbox for its next
/// connect — never dropped, unless the recipient device doesn't exist at all (it can never come back to collect it,
/// see 2026-10-23 note below). Shared (2026-12-26) by the /ws relay loop (every "deliver"/"pairing-deliver"/"group-
/// invite-deliver" frame) and the password-reset code push; <paramref name="reason"/> only labels the stale-connection
/// recovery that follows a failed live send.
/// </summary>
static async Task DeliverOrQueueAsync(Guid recipientId, WireFrame frame, RelayDatabase db, ConnectionRegistry registry, string reason)
{
    var json = RelayProtocol.Serialize(frame);
    if (await registry.TrySendAsync(recipientId, json))
        return;

    // Not connected (or the live send failed) → the outbox, unless the recipient does not exist at
    // all: such a frame can never be delivered and would only pile up (2026-10-23).
    if (!db.DeviceExists(recipientId))
        return;

    // A newer invite makes the sender's still-queued older ones for this recipient obsolete.
    if (frame.Type == "pairing-deliver" && frame.SenderDeviceId is { } inviteSender)
        db.SupersedeQueuedPairingFrames(recipientId, inviteSender);

    db.EnqueueOutbox(recipientId, json);

    // Queued although the recipient is registered as connected = its connection is dead in practice. Drop it (after
    // queueing, so the frame is there when the app reconnects and the outbox is flushed).
    registry.RecoverStaleConnection(recipientId, reason);
}

/// <summary>Fire-and-forget: pushes <paramref name="json"/> to every device in <paramref name="targets"/> that happens to be
/// connected right now. A missed/offline device only means it re-fetches on its next open or poll — the same semantics every
/// "*-changed" nudge already had before this was pulled out into one place (2026-12-26).</summary>
static void BroadcastFireAndForget(ConnectionRegistry registry, string json, IEnumerable<Guid> targets)
{
    _ = Task.Run(async () =>
    {
        foreach (var target in targets)
            await registry.TrySendAsync(target, json);
    });
}

/// <summary>A plain group is managed by the founder's person (any of their devices) or an Admin/Modifier.</summary>
static bool CanManagePlainChat(RelayDatabase db, PlainChatRecord chat, Guid deviceId, IReadOnlySet<Guid> callerDevices)
    => callerDevices.Contains(chat.CreatedByDeviceId) || IsAdminOrModifier(db, deviceId);

static List<PlainChatPersonDto> AddablePlainChatPeople(RelayDatabase db, PlainChatRecord chat, Guid callerDeviceId)
{
    var taken = new HashSet<Guid>(db.GetPersonDevices(callerDeviceId));
    foreach (var member in chat.MemberDeviceIds)
        foreach (var memberDevice in db.GetPersonDevices(member))
            taken.Add(memberDevice);

    var seen = new HashSet<Guid>();
    var people = new List<PlainChatPersonDto>();
    foreach (var candidate in db.GetDirectoryMembers(callerDeviceId))
    {
        if (taken.Contains(candidate.DeviceId) || seen.Contains(candidate.DeviceId)) continue;
        var personDevices = db.GetPersonDevices(candidate.DeviceId);
        foreach (var sibling in personDevices) seen.Add(sibling);
        people.Add(new PlainChatPersonDto(candidate.DeviceId, candidate.DisplayName, personDevices.ToList()));
    }
    return people;
}

/// <summary>Tells every connected device of every listed member (except <paramref name="except"/>) a plain chat changed — fire-and-forget; a missed push only means that device sees it on its next open/poll.</summary>
static void PushPlainChatChanged(RelayDatabase db, ConnectionRegistry registry, Guid chatId, IEnumerable<Guid> memberDeviceIds, Guid except)
{
    var targets = new HashSet<Guid>();
    foreach (var member in memberDeviceIds)
        foreach (var memberDevice in db.GetPersonDevices(member))
            targets.Add(memberDevice);
    targets.Remove(except);
    var frameJson = RelayProtocol.Serialize(new WireFrame { Type = "plain-chat-changed", PlainChatId = chatId });
    BroadcastFireAndForget(registry, frameJson, targets);
}

static PlainMessageDto ToPlainMessageDto(PlainMessageRecord message, IReadOnlyDictionary<Guid, string> names, IReadOnlySet<Guid> callerDevices) =>
    new(message.Seq, message.Id, message.SenderDeviceId, names.GetValueOrDefault(message.SenderDeviceId, "?"), message.Body, message.CreatedAtUtc, callerDevices.Contains(message.SenderDeviceId),
        message.AttachmentId, message.AttachmentName, message.AttachmentSize);

static PlainChatDto BuildPlainChatDto(RelayDatabase db, PlainChatRecord chat, IReadOnlySet<Guid> callerDevices)
{
    var names = db.GetDeviceDisplayNames(chat.MemberDeviceIds);
    var others = chat.MemberDeviceIds.Where(m => !callerDevices.Contains(m)).Select(m => names.GetValueOrDefault(m, "?")).ToList();
    var title = !string.IsNullOrWhiteSpace(chat.Title) ? chat.Title : others.Count > 0 ? string.Join(", ", others) : "Já";
    var last = db.GetLastPlainMessage(chat.Id);
    var lastSender = last is null ? null : db.GetDeviceDisplayNames([last.SenderDeviceId]).GetValueOrDefault(last.SenderDeviceId);
    // Every device of the other members' persons: the app tells "the same person" from an encrypted contact by device id.
    var otherDevices = new HashSet<Guid>();
    foreach (var member in chat.MemberDeviceIds.Where(m => !callerDevices.Contains(m)))
        foreach (var device in db.GetPersonDevices(member))
            if (!callerDevices.Contains(device)) otherDevices.Add(device);
    return new PlainChatDto(chat.Id, title, chat.IsGroup, chat.MemberDeviceIds.Count, last?.Body, lastSender, last?.CreatedAtUtc, last?.Seq ?? 0,
        last is not null && callerDevices.Contains(last.SenderDeviceId), otherDevices.ToList());
}

/// <summary>Creating/deleting library branches and moving teaching materials (2026-11-18): Admin, Modifier, Redaktor — the app's own RoleAccessPolicy.</summary>
static bool CanManageLibraryStructure(RelayDatabase db, Guid deviceId) =>
    deviceId != Guid.Empty && ToRole(db.GetDevicePolicy(deviceId)?.Role) is { } role
    && SecureApp.Domain.Policies.RoleAccessPolicy.IsAllowed(role, SecureApp.Domain.Enums.RbacAction.ManageLibraryStructure);

/// <summary>A library folder path — "{Kategorie}" plus at most three "/{Podkategorie}" levels, every part trimmed and non-empty — or null when it isn't one.</summary>
static string? NormalizeLibraryFolder(string? requested)
{
    if (string.IsNullOrWhiteSpace(requested) || requested.Length > 300)
        return null;
    var parts = requested.Split('/').Select(p => p.Trim()).ToArray();
    return parts.Length is < 1 or > 4 || parts.Any(string.IsNullOrEmpty) ? null : string.Join('/', parts);
}

/// <summary>The relay stores the app's <see cref="SecureApp.Domain.Enums.Role"/> as its number; null = no role assigned. An unknown number counts as none.</summary>
static SecureApp.Domain.Enums.Role? ToRole(int? role) =>
    role is { } r && Enum.IsDefined(typeof(SecureApp.Domain.Enums.Role), r) ? (SecureApp.Domain.Enums.Role)r : null;

/// <summary>picc_team member or Admin — the gate for the PICC roster pointer and status writes.</summary>
static bool IsPiccTeamOrAdmin(RelayDatabase db, Guid deviceId) =>
    db.GetDevicePolicy(deviceId) is { } p && (p.PiccTeam || p.Role == 0);

/// <summary>Caller is either the admin-secret holder or a device-authenticated member (for uploader-or-admin endpoints); <paramref name="callerDeviceId"/> is Guid.Empty when only the admin secret authenticated.</summary>
static bool TryGetAdminOrDevice(HttpRequest request, string adminSecret, RelayDatabase db, out Guid callerDeviceId, out bool isAdmin)
{
    isAdmin = IsAdminAuthorized(request, adminSecret);
    var isDevice = TryGetDeviceAuth(request, db, out callerDeviceId);
    return isAdmin || isDevice;
}

/// <summary>Best-effort VersionName out of a platform's own version.json (never throws — a missing/corrupt manifest just falls back to the generic download filename, same tolerance as a missing file).</summary>
// 2026-10-30 — wg-easy hands out a FULL tunnel (AllowedIPs 0.0.0.0/0, DNS 1.1.1.1), which sends ALL of a phone's
// traffic through the Pi's home line, and PersistentKeepalive = 0, which lets an idle tunnel die silently behind
// carrier NAT. A new member's config is rewritten here, so every onboarding path (app QR, .conf download,
// new-pc-onboarding pickup code) gets the same one: only the relay/VPN subnets go through the tunnel, the rest of
// the phone's traffic stays on its own connection, and a keepalive every 25 s holds the NAT mapping open.
static string TuneWireGuardClientConfig(string config)
{
    const string splitAllowedIps = "10.8.0.0/24, 192.168.50.8/32";
    var lines = config.Replace("\r\n", "\n").Split('\n').ToList();
    var inPeer = false;
    var hasKeepalive = false;
    for (var i = 0; i < lines.Count; i++)
    {
        var trimmed = lines[i].Trim();
        if (trimmed.StartsWith('['))
            inPeer = trimmed.Equals("[Peer]", StringComparison.OrdinalIgnoreCase);
        else if (inPeer && trimmed.StartsWith("AllowedIPs", StringComparison.OrdinalIgnoreCase))
            lines[i] = $"AllowedIPs = {splitAllowedIps}";
        else if (inPeer && trimmed.StartsWith("PersistentKeepalive", StringComparison.OrdinalIgnoreCase))
        {
            lines[i] = "PersistentKeepalive = 25";
            hasKeepalive = true;
        }
    }
    // The tunnel's own DNS only matters for the full tunnel; with a split one the phone keeps its own resolver.
    lines.RemoveAll(l => l.TrimStart().StartsWith("DNS", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
    if (!hasKeepalive)
    {
        var allowed = lines.FindIndex(l => l.TrimStart().StartsWith("AllowedIPs", StringComparison.OrdinalIgnoreCase));
        if (allowed >= 0) lines.Insert(allowed + 1, "PersistentKeepalive = 25");
    }
    return string.Join("\n", lines);
}

static string? ReadVersionName(string versionPath)
{
    if (!File.Exists(versionPath))
        return null;
    try
    {
        var versionName = System.Text.Json.JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllText(versionPath))?.VersionName;
        if (string.IsNullOrWhiteSpace(versionName))
            return null;

        // The suggested filename this feeds (Content-Disposition) must never carry a raw admin-
        // supplied string unsanitized — strip anything that isn't a safe filename character.
        var sanitized = new string(versionName.Where(c => !char.IsWhiteSpace(c) && Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0).ToArray());
        return sanitized.Length == 0 ? null : sanitized;
    }
    catch
    {
        return null;
    }
}

static bool IsAdminAuthorized(HttpRequest request, string adminSecret)
{
    var provided = request.Headers["X-Admin-Secret"].ToString();
    if (string.IsNullOrEmpty(provided))
        return false;

    var providedBytes = Encoding.UTF8.GetBytes(provided);
    var expectedBytes = Encoding.UTF8.GetBytes(adminSecret);
    return providedBytes.Length == expectedBytes.Length && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
}

/// <summary>
/// 2026-10-17, user's own ask ("nacteni clenu atd nepotrebuje admin key az ulozeni nastaveni ano") —
/// a READ of the member/device list no longer needs the shared <c>X-Admin-Secret</c>: an already
/// device-authenticated caller whose own assigned role is Admin (0) is let through on the strength
/// of that alone. The admin secret still works too (kept for any non-interactive/scripted caller),
/// and every WRITE endpoint (<c>/admin/users/{id}/policy</c>, <c>/admin/devices/{id}/deregister</c>,
/// ...) is deliberately untouched — those still call <see cref="IsAdminAuthorized"/> alone.
/// </summary>
static bool IsAdminAuthorizedOrAdminDevice(HttpRequest request, string adminSecret, RelayDatabase db)
{
    if (IsAdminAuthorized(request, adminSecret))
        return true;
    return TryGetDeviceAuth(request, db, out var deviceId) && db.GetDevicePolicy(deviceId)?.Role == 0;
}

/// <summary>Device-bearer auth for the HTTP (non-WebSocket) endpoints — the WS channel authenticates via its own first-frame handshake instead; this reuses the same underlying <see cref="RelayDatabase.TryAuthenticate"/> check.</summary>
static bool TryGetDeviceAuth(HttpRequest request, RelayDatabase db, out Guid deviceId)
{
    deviceId = Guid.Empty;
    var deviceIdHeader = request.Headers["X-Device-Id"].ToString();
    var secretHeader = request.Headers["X-Device-Secret"].ToString();
    if (string.IsNullOrEmpty(deviceIdHeader) || string.IsNullOrEmpty(secretHeader))
        return false;
    if (!Guid.TryParse(deviceIdHeader, out deviceId))
        return false;

    return db.TryAuthenticate(deviceId, secretHeader);
}

/// <summary>Plain, dependency-free HTML — no static-file middleware/Razor set up in this minimal-API project, and this is one small page, so an inline string is the simplest honest option.</summary>
/// <summary>
/// The page behind an invitation link/QR (2026-11-21). One screen, one job: get the right build onto this device and
/// hand the invitation to the app. Android gets the APK + an "open in SecureApp" button (secureapp://join/&lt;token&gt;)
/// and a copy-the-invitation fallback; Windows gets the no-admin installer first; an iPhone/Mac is told plainly
/// that there is no build yet instead of a dead download button. An expired/used link says so (served as HTTP 410).
/// </summary>
static string JoinPageHtml(PersonInviteRecord? invite, string token, string userAgent, bool androidAvailable, bool windowsAvailable, bool noAdminAvailable)
{
    string Enc(string value) => System.Net.WebUtility.HtmlEncode(value);
    const string style = """
        body { font-family: system-ui, sans-serif; max-width: 560px; margin: 40px auto; padding: 0 20px; line-height: 1.5; color: #1a1a1a; }
        h1 { font-size: 22px; } h2 { font-size: 17px; margin-top: 28px; }
        .btn { display: inline-block; background: #14688A; color: #fff; text-decoration: none; padding: 12px 20px; border-radius: 8px; font-weight: 600; margin: 8px 8px 8px 0; border: 0; font-size: 16px; cursor: pointer; }
        .btn.secondary { background: #e6eef2; color: #14688A; }
        .muted { color: #666; font-size: 14px; }
        .box { background: #f3f6f8; border-radius: 8px; padding: 10px 12px; word-break: break-all; font-family: ui-monospace, monospace; font-size: 13px; }
        ol { padding-left: 20px; } li { margin-bottom: 8px; }
        """;

    if (invite is null)
    {
        return $$"""
            <!doctype html><html lang="cs"><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" />
            <title>SecureApp — pozvánka</title><style>{{style}}</style></head><body>
            <h1>Tahle pozvánka už neplatí</h1>
            <p>Pozvánku už někdo použil, nebo jí vypršela platnost. Požádejte prosím toho, kdo vás zval, o novou.</p>
            </body></html>
            """;
    }

    var ua = userAgent ?? string.Empty;
    var isAndroid = ua.Contains("Android", StringComparison.OrdinalIgnoreCase);
    var isApple = ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) || ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase);
    var isWindows = !isAndroid && ua.Contains("Windows", StringComparison.OrdinalIgnoreCase);
    var name = Enc(invite.DisplayName);
    var tokenEnc = Enc(token);

    var androidBlock = !androidAvailable ? "" : $$"""
        <h2>Telefon s Androidem</h2>
        <ol>
            <li>Stáhněte appku: <a class="btn" href="/download/android">Stáhnout SecureApp pro Android</a></li>
            <li>Otevřete stažený soubor a potvrďte instalaci (telefon se může zeptat, jestli povolit instalaci z tohoto zdroje — povolte).</li>
            <li>Vraťte se sem a klepněte: <a class="btn" href="secureapp://join/{{tokenEnc}}">Otevřít v SecureApp</a></li>
        </ol>
        <p class="muted">Když se appka po klepnutí neotevře, otevřete ji ručně a v ní klepněte na „Mám pozvánku“ — pozvánka je zkopírovaná tlačítkem níže.</p>
        """;

    var windowsInstallStep = noAdminAvailable
        ? "<li>Stáhněte a spusťte instalátor (nepotřebuje práva správce): <a class=\"btn\" href=\"/download/ops/install-no-admin.bat\">Stáhnout instalátor</a></li>"
        : "<li>Stáhněte a rozbalte appku: <a class=\"btn\" href=\"/download/windows\">Stáhnout SecureApp pro Windows</a> a spusťte SecureApp.Presentation.exe.</li>";
    var windowsBlock = !(windowsAvailable || noAdminAvailable) ? "" : $$"""
        <h2>Počítač s Windows</h2>
        <ol>
            {{windowsInstallStep}}
            <li>V appce vyberte „Mám pozvánku“ a vložte zkopírovanou pozvánku (tlačítko níže).</li>
        </ol>
        """;

    var appleBlock = !isApple ? "" : """
        <h2>iPhone / Mac</h2>
        <p>Pro iPhone a Mac zatím appku neumíme nabídnout. Otevřete prosím tuto pozvánku na telefonu s Androidem nebo na počítači s Windows.</p>
        """;

    // The device-matching block goes first; the others stay below for the case where the person opens the link on
    // a different device than the one they will install on.
    var ordered = isAndroid ? androidBlock + windowsBlock + appleBlock
        : isWindows ? windowsBlock + androidBlock + appleBlock
        : appleBlock + androidBlock + windowsBlock;

    return $$"""
        <!doctype html><html lang="cs"><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" />
        <title>SecureApp — pozvánka</title><style>{{style}}</style></head><body>
        <h1>Vítejte v SecureApp, {{name}}</h1>
        <p>Dostali jste pozvánku do aplikace pro dokumenty, chat a Logbook oddělení ARIM. Po instalaci stačí zadat heslo k účtu — nikdo vás nemusí schvalovat.</p>
        {{ordered}}
        <h2>Vaše pozvánka</h2>
        <p class="muted">Pro vložení do appky (jen jednou, platí pro vaši e-mailovou adresu).</p>
        <div class="box" id="inv"></div>
        <button class="btn secondary" id="copy" type="button">Zkopírovat pozvánku</button>
        <script>
            var link = location.origin + '/join/{{tokenEnc}}';
            document.getElementById('inv').textContent = link;
            document.getElementById('copy').onclick = function () {
                var done = function () { document.getElementById('copy').textContent = 'Zkopírováno ✓'; };
                if (navigator.clipboard && window.isSecureContext) { navigator.clipboard.writeText(link).then(done); }
                else { var r = document.createRange(); r.selectNodeContents(document.getElementById('inv')); var s = getSelection(); s.removeAllRanges(); s.addRange(r); try { document.execCommand('copy'); done(); } catch (e) {} }
            };
        </script>
        <p class="muted">Prohlížeč může při otevření této stránky hlásit nezabezpečené připojení — server používá vlastní certifikát. Je to v pořádku, pokračujte.</p>
        </body></html>
        """;
}

static string DownloadPageHtml(bool androidAvailable, string? androidSize, bool windowsAvailable, string? windowsSize, bool onboardingAvailable, bool noAdminAvailable)
{
    var androidSection = androidAvailable
        ? $"""<a class="btn" href="/download/android">Stáhnout pro Android ({androidSize})</a>"""
        : """<p class="muted">Android verze zatím není nahraná — zkuste to prosím později.</p>""";

    var windowsSection = windowsAvailable
        ? $$"""
            <a class="btn" href="/download/windows">Stáhnout pro Windows ({{windowsSize}})</a>
            <h2>Jak nainstalovat (Windows)</h2>
            <ol>
                <li>Stáhněte .zip tlačítkem výše a celý rozbalte (pravým tlačítkem → Extrahovat vše).</li>
                <li>Ve vybalené složce spusťte <strong>SecureApp.Presentation.exe</strong> — instalace ani admin práva nejsou potřeba.</li>
            </ol>
            <p class="muted">
                Appka nepoužívá instalátor, ale POTŘEBUJE mít na počítači už nainstalované dvě
                komponenty od Microsoftu (na většině PC už jsou) — pokud se appka po spuštění
                nic neukáže nebo nahlásí chybu, doinstalujte obě a zkuste to znovu:
                <a href="/download/ops/windowsdesktop-runtime-10.0-win-x64.exe">.NET Desktop Runtime</a> a
                <a href="/download/ops/windowsappruntimeinstall-x64.exe">Windows App SDK Runtime</a>
                (u obou klepněte „Další“/„Ano“, nic se neptají). Instalaci "Nové PC" .bat tlačítkem
                níže doinstaluje obě automaticky, bez tohoto kroku.
            </p>
            """
        : "";

    var onboardingSection = onboardingAvailable
        ? $$"""
            <h2>Nové PC (WireGuard + SecureApp najednou)</h2>
            <p class="muted">Pro nový/firemní počítač, který ještě nemá ani WireGuard, ani SecureApp.</p>
            <a class="btn" href="/download/onboarding">Stáhnout instalační .bat</a>
            <ol>
                <li>Stáhněte .bat tlačítkem výše a uložte ho do stejné složky jako staženou WireGuard konfiguraci (.conf).</li>
                <li>Dvakrát klikněte na stažený .bat — vyžádá si práva správce a sám doinstaluje, co chybí.</li>
            </ol>
            """
        : "";

    var noAdminSection = noAdminAvailable
        ? $$"""
            <h2>Firemní PC bez práv správce</h2>
            <p class="muted">Pro počítač, kde nemáte admin práva ani VPN (instalace se neptá na heslo, nic nevyžaduje).</p>
            <a class="btn" href="/download/ops/install-no-admin.bat">Stáhnout instalační .bat</a>
            <ol>
                <li>Stáhněte .bat tlačítkem výše a spusťte ho (dvojklik) — žádné okno správce se neobjeví.</li>
                <li>Appka se nainstaluje do vašeho uživatelského profilu a vytvoří zástupce ve Start menu.</li>
            </ol>
            """
        : "";

    return $$"""
        <!doctype html>
        <html lang="cs">
        <head>
        <meta charset="utf-8" />
        <meta name="viewport" content="width=device-width, initial-scale=1" />
        <title>SecureApp — stažení</title>
        <style>
            body { font-family: system-ui, sans-serif; max-width: 560px; margin: 40px auto; padding: 0 20px; line-height: 1.5; color: #1a1a1a; }
            h1 { font-size: 22px; }
            .btn { display: inline-block; background: #14688A; color: #fff; text-decoration: none; padding: 12px 20px; border-radius: 8px; font-weight: 600; margin: 12px 0; }
            .muted { color: #666; font-size: 14px; }
            ol { padding-left: 20px; }
            li { margin-bottom: 8px; }
        </style>
        </head>
        <body>
        <h1>SecureApp</h1>
        <p>Aplikace pro dokumenty, chat a Logbook oddělení ARIM.</p>
        {{androidSection}}
        <h2>Jak nainstalovat (Android)</h2>
        <ol>
            <li>Stáhněte soubor tlačítkem výše.</li>
            <li>Otevřete stažený soubor — telefon se zeptá na povolení instalace z tohoto zdroje (prohlížeč/Soubory), povolte to.</li>
            <li>Po nainstalování otevřete appku → Nastavení → Relay.</li>
            <li>Zadejte jméno a e-mail a stiskněte <strong>Aktivovat</strong> — registrace proběhne rovnou, bez čekání.</li>
        </ol>
        {{windowsSection}}
        {{onboardingSection}}
        {{noAdminSection}}
        </body>
        </html>
        """;
}

static object ToLibraryFileDto(LibraryFileRecord record) => new
{
    record.Id,
    record.FolderPath,
    record.FileName,
    record.Tags,
    record.SizeBytes,
    record.UploadedByDeviceId,
    record.UploadedAtUtc
};

static LibrarySubcategoryDto ToLibrarySubcategoryDto(LibrarySubcategoryRecord record) => new(
    record.Id, record.ParentCategory, record.Name, record.CreatedByDeviceId, record.CreatedAtUtc);

static LibraryLinkDto ToLibraryLinkDto(LibraryLinkRecord record) => new(
    record.Id, record.SubcategoryId, record.Title, record.Url, record.CreatedByDeviceId, record.CreatedAtUtc);

static LibraryDocumentDto ToLibraryDocumentDto(LibraryDocumentRecord record) => new(
    record.Id, record.Title, record.FolderPath, record.Status,
    record.CurrentVersionId, record.CurrentLibraryFileId,
    record.CreatedByDeviceId, record.SubmittedByDeviceId, record.SubmittedAtUtc,
    record.CreatedAtUtc, record.UpdatedAtUtc);

static LibraryDocumentVersionDto ToLibraryDocumentVersionDto(LibraryDocumentVersionRecord record) => new(
    record.Id, record.LibraryDocumentId, record.VersionNumber, record.LibraryFileId, record.AuthorDeviceId, record.CreatedAtUtc, record.ChangeNote);

static LibraryDocumentReviewEntryDto ToLibraryDocumentReviewDto(LibraryDocumentReviewRecord record) => new(
    record.Id, record.LibraryDocumentId, record.VersionId, record.ReviewerDeviceId, record.Decision, record.Comment, record.DecidedAtUtc);
