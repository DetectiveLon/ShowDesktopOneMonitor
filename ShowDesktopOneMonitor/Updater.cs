using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShowDesktopOneMonitor
{
    public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

    public sealed record UpdateInfo(
        string TagName,
        Version Version,
        string ReleaseUrl,
        string ReleaseNotes,
        ReleaseAsset? Asset);

    /// <summary>
    /// Simple, zero-dependency GitHub Releases updater.
    /// Pure helper methods are public so they can be unit tested without
    /// hitting the network.
    /// </summary>
    public static class Updater
    {
        public const string RepoOwner = "DetectiveLon";
        public const string RepoName = "ShowDesktopOneMonitor";
        public const string LatestReleaseApiUrl =
            $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
        public const string ReleasesPageUrl =
            $"https://github.com/{RepoOwner}/{RepoName}/releases";

        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                $"{RepoName}/{CurrentVersionText}");
            client.DefaultRequestHeaders.Accept.ParseAdd(
                "application/vnd.github+json");
            return client;
        }

        public static Version CurrentVersion
        {
            get
            {
                Version? v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v == null)
                    return new Version(0, 0, 0);
                // Normalize 2.2.0.0 -> 2.2.0 for clean comparison/display.
                int build = v.Build >= 0 ? v.Build : 0;
                return new Version(v.Major, v.Minor, build);
            }
        }

        public static string CurrentVersionText =>
            $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

        public static bool IsInstalledCopy()
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exePath))
                    return false;
                string? dir = Path.GetDirectoryName(exePath);
                if (string.IsNullOrEmpty(dir))
                    return false;
                return File.Exists(Path.Combine(dir, "unins000.exe"));
            }
            catch
            {
                return false;
            }
        }

        public static Version? ParseVersion(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            string cleaned = tag.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned.Substring(1);

            // Strip any pre-release suffix (e.g. "-beta.1").
            int dash = cleaned.IndexOf('-');
            if (dash >= 0)
                cleaned = cleaned.Substring(0, dash);

            if (!Version.TryParse(cleaned, out Version? parsed))
                return null;

            int build = parsed.Build >= 0 ? parsed.Build : 0;
            return new Version(parsed.Major, parsed.Minor, build);
        }

        public static bool IsNewerVersion(Version current, string? latestTag)
        {
            Version? latest = ParseVersion(latestTag);
            if (latest == null)
                return false;

            Version normCurrent = new Version(
                current.Major,
                current.Minor,
                current.Build >= 0 ? current.Build : 0);
            return latest > normCurrent;
        }

        public static bool IsAllowedDownloadUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
                return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            string host = uri.Host;
            return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);
        }

        public static ReleaseAsset? SelectAsset(IReadOnlyList<ReleaseAsset> assets, bool isInstalled)
        {
            if (assets == null || assets.Count == 0)
                return null;

            if (isInstalled)
            {
                return assets.FirstOrDefault(a =>
                    a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase) &&
                    a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    IsAllowedDownloadUrl(a.DownloadUrl));
            }

            return assets.FirstOrDefault(a =>
                a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                a.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) &&
                IsAllowedDownloadUrl(a.DownloadUrl));
        }

        public static async Task<UpdateInfo?> CheckForUpdateAsync(CancellationToken ct = default)
        {
            using HttpResponseMessage response = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            GitHubRelease? release = JsonSerializer.Deserialize<GitHubRelease>(json);
            if (release == null || string.IsNullOrWhiteSpace(release.TagName))
                return null;

            if (release.Draft || release.PreRelease)
                return null;

            if (!IsNewerVersion(CurrentVersion, release.TagName))
                return null;

            Version? parsed = ParseVersion(release.TagName);
            if (parsed == null)
                return null;

            var assets = (release.Assets ?? new List<GitHubAsset>())
                .Where(a => !string.IsNullOrEmpty(a.Name) && !string.IsNullOrEmpty(a.BrowserDownloadUrl))
                .Select(a => new ReleaseAsset(a.Name!, a.BrowserDownloadUrl!, a.Size))
                .ToList();

            ReleaseAsset? chosen = SelectAsset(assets, IsInstalledCopy());
            string htmlUrl = !string.IsNullOrWhiteSpace(release.HtmlUrl) && IsAllowedDownloadUrl(release.HtmlUrl)
                ? release.HtmlUrl!
                : ReleasesPageUrl;

            return new UpdateInfo(
                TagName: release.TagName!,
                Version: parsed,
                ReleaseUrl: htmlUrl,
                ReleaseNotes: release.Body ?? string.Empty,
                Asset: chosen);
        }

        public static async Task DownloadAndApplyAsync(
            UpdateInfo update,
            IProgress<string>? progress = null,
            CancellationToken ct = default)
        {
            if (update.Asset == null || !IsAllowedDownloadUrl(update.Asset.DownloadUrl))
                throw new InvalidOperationException("No compatible update package was found for this release.");

            string exePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Could not determine the current executable path.");

            string tempDir = Path.Combine(
                Path.GetTempPath(),
                $"ShowDesktopOneMonitor-Update-{update.Version}");
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
            Directory.CreateDirectory(tempDir);

            string downloadPath = Path.Combine(tempDir, update.Asset.Name);
            progress?.Report($"Downloading {update.TagName}...");

            using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
            {
                dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"{RepoName}/{CurrentVersionText}");
                using HttpResponseMessage response = await dlClient
                    .GetAsync(update.Asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;
                await using Stream src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using FileStream dst = File.Create(downloadPath);

                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    totalRead += read;
                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        int pct = (int)Math.Min(100, totalRead * 100 / totalBytes.Value);
                        progress?.Report($"Downloading {update.TagName}... {pct}%");
                    }
                }
            }

            if (IsInstalledCopy() && update.Asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report("Launching installer...");
                string scriptPath = Path.Combine(tempDir, "apply-update.cmd");
                string script =
                    "@echo off\r\n" +
                    "timeout /t 1 /nobreak >nul\r\n" +
                    $"\"{downloadPath}\" /SILENT /NORESTART\r\n" +
                    $"if exist \"{exePath}\" start \"\" \"{exePath}\"\r\n" +
                    "timeout /t 2 /nobreak >nul\r\n" +
                    $"rmdir /s /q \"{tempDir}\"\r\n";
                File.WriteAllText(scriptPath, script);
                StartHiddenScript(scriptPath);
            }
            else
            {
                progress?.Report("Extracting update...");
                string extractDir = Path.Combine(tempDir, "extracted");
                ZipFile.ExtractToDirectory(downloadPath, extractDir, overwriteFiles: true);

                string newExe = Directory
                    .GetFiles(extractDir, "ShowDesktopOneMonitor.exe", SearchOption.AllDirectories)
                    .FirstOrDefault()
                    ?? throw new InvalidOperationException("The downloaded archive did not contain ShowDesktopOneMonitor.exe.");

                progress?.Report("Applying update...");
                string scriptPath = Path.Combine(tempDir, "apply-update.cmd");
                string script =
                    "@echo off\r\n" +
                    "set RETRIES=0\r\n" +
                    ":retry\r\n" +
                    "timeout /t 1 /nobreak >nul\r\n" +
                    $"copy /y \"{newExe}\" \"{exePath}\" >nul 2>nul\r\n" +
                    "if errorlevel 1 (\r\n" +
                    "  set /a RETRIES+=1\r\n" +
                    "  if %RETRIES% LSS 15 goto retry\r\n" +
                    ")\r\n" +
                    $"start \"\" \"{exePath}\"\r\n" +
                    "timeout /t 2 /nobreak >nul\r\n" +
                    $"rmdir /s /q \"{tempDir}\"\r\n";
                File.WriteAllText(scriptPath, script);
                StartHiddenScript(scriptPath);
            }
        }

        private static void StartHiddenScript(string scriptPath)
        {
            var startInfo = new ProcessStartInfo("cmd.exe", $"/c \"\"{scriptPath}\"\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process.Start(startInfo);
        }

        public static void OpenReleasePage(string? url)
        {
            string target = IsAllowedDownloadUrl(url) ? url! : ReleasesPageUrl;
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch
            {
                // Best effort only.
            }
        }

        public static void ShowUpdateDialog(
            IWin32Window? owner,
            UpdateInfo update,
            Action exitForUpdate)
        {
            using var form = new UpdateDialog(update, exitForUpdate);
            form.ShowDialog(owner);
        }

        private sealed class UpdateDialog : Form
        {
            private readonly UpdateInfo _update;
            private readonly Action _exitForUpdate;
            private readonly Label _statusLabel;
            private readonly Button _updateButton;
            private readonly Button _laterButton;
            private readonly Button _githubButton;
            private readonly Font _headerFont;
            private CancellationTokenSource? _cts;
            private bool _updating;

            public UpdateDialog(UpdateInfo update, Action exitForUpdate)
            {
                _update = update;
                _exitForUpdate = exitForUpdate;

                Text = "Update Available - Show Desktop on One Monitor";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(460, 320);

                _headerFont = new Font(Font, FontStyle.Bold);
                var header = new Label
                {
                    Text = $"A new version is available: {update.TagName}",
                    Font = _headerFont,
                    Location = new Point(16, 14),
                    Size = new Size(428, 22),
                };
                Controls.Add(header);

                var subHeader = new Label
                {
                    Text = $"You are currently running {CurrentVersionText}.",
                    Location = new Point(16, 38),
                    Size = new Size(428, 18),
                };
                Controls.Add(subHeader);

                var notesBox = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    Location = new Point(16, 64),
                    Size = new Size(428, 172),
                    Text = string.IsNullOrWhiteSpace(update.ReleaseNotes)
                        ? "See GitHub for release notes."
                        : update.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                };
                Controls.Add(notesBox);

                _statusLabel = new Label
                {
                    Text = update.Asset != null
                        ? $"Ready to download ({(IsInstalledCopy() ? "installer" : "portable zip")})."
                        : "Automatic package not found. Click \"View on GitHub\" to download.",
                    Location = new Point(16, 244),
                    Size = new Size(428, 20),
                };
                Controls.Add(_statusLabel);

                _githubButton = new Button
                {
                    Text = "View on GitHub",
                    Location = new Point(16, 274),
                    Size = new Size(116, 30),
                };
                _githubButton.Click += (s, e) => OpenReleasePage(_update.ReleaseUrl);
                Controls.Add(_githubButton);

                _updateButton = new Button
                {
                    Text = "Update now",
                    Location = new Point(256, 274),
                    Size = new Size(98, 30),
                    Enabled = update.Asset != null,
                };
                _updateButton.Click += async (s, e) => await StartUpdateAsync();
                Controls.Add(_updateButton);
                AcceptButton = _updateButton;

                _laterButton = new Button
                {
                    Text = "Later",
                    Location = new Point(362, 274),
                    Size = new Size(82, 30),
                };
                _laterButton.Click += (s, e) =>
                {
                    _cts?.Cancel();
                    Close();
                };
                Controls.Add(_laterButton);
                CancelButton = _laterButton;
            }

            private async Task StartUpdateAsync()
            {
                if (_updating)
                    return;
                _updating = true;
                _updateButton.Enabled = false;
                _laterButton.Text = "Cancel";
                _cts = new CancellationTokenSource();

                var progress = new Progress<string>(msg =>
                {
                    if (!IsDisposed)
                        _statusLabel.Text = msg;
                });

                try
                {
                    await DownloadAndApplyAsync(_update, progress, _cts.Token);
                    _exitForUpdate();
                    Close();
                }
                catch (OperationCanceledException)
                {
                    if (!IsDisposed)
                    {
                        _statusLabel.Text = "Update cancelled.";
                        _updateButton.Enabled = true;
                        _laterButton.Text = "Later";
                        _updating = false;
                    }
                }
                catch (Exception ex)
                {
                    MainAppContext.LogError(ex, "Applying update");
                    if (!IsDisposed)
                    {
                        _statusLabel.Text = "Update failed. Try \"View on GitHub\".";
                        _updateButton.Enabled = true;
                        _laterButton.Text = "Later";
                        _updating = false;
                        MessageBox.Show(
                            this,
                            $"Could not download or apply the update:\n{ex.Message}\n\nYou can download it manually from GitHub.",
                            "Update failed",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _cts?.Cancel();
                    _cts?.Dispose();
                    _headerFont.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class GitHubRelease
        {
            [JsonPropertyName("tag_name")]
            public string? TagName { get; set; }

            [JsonPropertyName("html_url")]
            public string? HtmlUrl { get; set; }

            [JsonPropertyName("body")]
            public string? Body { get; set; }

            [JsonPropertyName("draft")]
            public bool Draft { get; set; }

            [JsonPropertyName("prerelease")]
            public bool PreRelease { get; set; }

            [JsonPropertyName("assets")]
            public List<GitHubAsset>? Assets { get; set; }
        }

        private sealed class GitHubAsset
        {
            [JsonPropertyName("name")]
            public string? Name { get; set; }

            [JsonPropertyName("browser_download_url")]
            public string? BrowserDownloadUrl { get; set; }

            [JsonPropertyName("size")]
            public long Size { get; set; }
        }
    }
}
