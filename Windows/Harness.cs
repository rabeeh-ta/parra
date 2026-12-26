using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

enum Readiness { NotInstalled, SignedOut, Ready }

/// A CLI whose dictation service Parra can use.
sealed class Harness {
    public static readonly Harness Claude = new Harness("Claude Code", "claude", "irm https://claude.ai/install.ps1 | iex",
        "claude auth login", "Claude subscription", () => ClaudeVoice.HasSignIn, () => new ClaudeVoice());
    public static readonly Harness Codex = new Harness("Codex", "codex", "irm https://chatgpt.com/codex/install.ps1 | iex",
        "codex login", "ChatGPT account", () => CodexVoice.HasSignIn, () => new CodexVoice());
    public static readonly Harness[] All = { Claude, Codex };

    public readonly string Name;
    /// The official installer, to paste into PowerShell.
    public readonly string InstallCommand;
    public readonly string SignInCommand;
    /// Which account the harness signs in with.
    public readonly string Account;
    private readonly string executable;
    private readonly Func<bool> hasSignIn;
    private readonly Func<ITranscriptionHarness> provider;

    private Harness(string name, string executable, string installCommand, string signInCommand, string account,
                    Func<bool> hasSignIn, Func<ITranscriptionHarness> provider) {
        Name = name;
        this.executable = executable;
        InstallCommand = installCommand;
        SignInCommand = signInCommand;
        Account = account;
        this.hasSignIn = hasSignIn;
        this.provider = provider;
    }

    public static Harness Named(string name) => All.FirstOrDefault(harness => harness.Name == name);

    public string InstallMessage => "Install the " + Name + " CLI";
    public ITranscriptionHarness Provider => provider();

    /// Only reads small local files, so it's cheap to poll.
    public Readiness Readiness => !IsInstalled ? Readiness.NotInstalled : hasSignIn() ? Readiness.Ready : Readiness.SignedOut;

    public bool IsInstalled => Folders().Any(folder => {
        try { return File.Exists(Path.Combine(folder, executable + ".exe")) || File.Exists(Path.Combine(folder, executable + ".cmd")); }
        catch (ArgumentException) { return false; } // PATH can hold anything
    });

    private static IEnumerable<string> Folders() {
        // Parra keeps the PATH it started with. Read the saved one too, to notice a CLI installed since.
        var paths = new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .SelectMany(target => (Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';'))
            .Where(folder => folder != "");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return paths.Concat(new[] {
            Path.Combine(home, @".local\bin"), Path.Combine(home, @".bun\bin"), Path.Combine(home, @"scoop\shims"),
            Path.Combine(roaming, "npm"), Path.Combine(local, "pnpm"), Path.Combine(local, @"Volta\bin"),
            Path.Combine(local, @"Programs\OpenAI\Codex\bin"), Path.Combine(local, @"Microsoft\WinGet\Links")
        });
    }
}
