using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

/// Looks for a newer release on GitHub. Only release builds have one of these.
sealed class ReleaseUpdates {
    /// A newer release: its page, and the app to install from.
    public sealed class Update {
        public Uri Page, App;
    }

    /// Null in a local build.
    public static readonly ReleaseUpdates Current = FromBuild();

    private readonly string repository;
    private readonly int installedBuild;

    private ReleaseUpdates(string repository, int installedBuild) {
        this.repository = repository;
        this.installedBuild = installedBuild;
    }

    private static ReleaseUpdates FromBuild() {
        var repository = BuildValue("ParraGitHubRepository");
        return repository != null && Regex.IsMatch(repository, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")
            && int.TryParse(BuildValue("ParraReleaseBuild"), out var build) && build > 0
            ? new ReleaseUpdates(repository, build) : null;
    }

    /// A value build.ps1 stamped into a release.
    private static string BuildValue(string name) => Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(value => value.Key == name)?.Value;

    /// The newer release, or null when this one is up to date. Throws when GitHub can't be reached.
    public async Task<Update> Check() {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        client.DefaultRequestHeaders.Add("User-Agent", "Parra");
        return Newer(await client.GetStringAsync("https://api.github.com/repos/" + repository + "/releases/latest"));
    }

    private Update Newer(string json) {
        var release = Json.Read(json);
        if (release.Value("draft") is true || release.Value("prerelease") is true) return null;
        var app = (release.Value("assets") as object[] ?? new object[0])
            .Select(asset => asset as Dictionary<string, object>)
            .FirstOrDefault(asset => asset.Text("name") == "Parra.exe").Text("browser_download_url");
        if (!Uri.TryCreate(app, UriKind.Absolute, out var url) || url.Scheme != "https" || url.Host != "github.com") return null;
        var tag = Regex.Match(release.Text("tag_name") ?? "", "^build-([0-9]+)-[a-f0-9]{40}$");
        if (!tag.Success || !int.TryParse(tag.Groups[1].Value, out var build) || build <= installedBuild) return null;
        return new Update { Page = new Uri("https://github.com/" + repository + "/releases/tag/" + tag.Value), App = url };
    }

    /// The version people see, such as "0.2.0 (build 9)", or "0.2.0 · local build" outside releases.
    public static string VersionLabel {
        get {
            var version = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).ProductVersion;
            return BuildValue("ParraReleaseBuild") is string build ? version + " (build " + build + ")" : version + " · local build";
        }
    }
}

/// Where updating stands, shown in the menu and in Settings.
sealed record UpdateStatus(string Label, bool IsBusy = false, Uri Page = null) {
    /// A local build. Only GitHub releases update.
    public static readonly UpdateStatus Unavailable = new UpdateStatus("Updates come with GitHub releases.");
    public static readonly UpdateStatus NotChecked = new UpdateStatus("Checks for updates every six hours.");
    public static readonly UpdateStatus Checking = new UpdateStatus("Checking for updates…", IsBusy: true);
    public static readonly UpdateStatus UpToDate = new UpdateStatus("Up to date.");
    public static readonly UpdateStatus Updating = new UpdateStatus("Installing an update. Parra restarts when it’s done.", IsBusy: true);
    public static readonly UpdateStatus CheckFailed = new UpdateStatus("Couldn’t check for updates.");
    /// Holds the release page, to download the update by hand.
    public static UpdateStatus InstallFailed(Uri page) => new UpdateStatus("Couldn’t install the update.", Page: page);
}
