using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

/// Whether Parra can record and transcribe. Windows lets any app paste, so there's nothing to allow for that.
static class SetupProbe {
    public static bool IsComplete =>
        MicrophoneAccess.IsGranted && (OpenAIKey.Exists || Harness.All.Any(harness => harness.Readiness == Readiness.Ready));
}

/// The setup guide: what Parra does, the microphone, the shortcut, and a check that a harness is ready.
sealed class Onboarding {
    private enum Page { Welcome, Microphone, Shortcut, Harness }

    public sealed class Hooks {
        public Func<Shortcut> Shortcut;
        public Func<Harness> Harness;
        public Action<Harness> ChooseHarness;
        /// Whether dictation uses the person's own OpenAI API key instead of a free harness.
        public Func<bool> UsesOpenAIKey;
        /// Saves a pasted key and switches dictation to it. False if Windows refused it.
        public Func<string, bool> SaveOpenAIKey;
        /// Switches dictation to the key saved earlier.
        public Action UseOpenAIKey;
        /// Goes back to the free harness, keeping any saved key.
        public Action UseFreeHarness;
        public Action Finish;
        public Action Close;
    }

    private sealed record State(bool HasMicrophone, Shortcut Shortcut, ServiceRows.State Services) {
        public bool CanDictate => Services != null && (Services.AnyReady || Services.UsesKey);
    }

    private const double BodyWidth = 576;

    public readonly Window Window;
    private readonly Hooks hooks;
    private readonly ServiceRows services;
    private readonly Border stage = new Border { Height = 210, Margin = new Thickness(24, 18, 24, 0) };
    private readonly Border body = new Border { Margin = new Thickness(32, 20, 32, 24) };
    private readonly Border divider = new Border { Height = 1 };
    private readonly PageDots dots = new PageDots();
    private readonly PushButton backButton, nextButton;
    private readonly DispatcherTimer refresher = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    private Page page = Page.Welcome;
    private State state;

    public Onboarding(Hooks hooks) {
        this.hooks = hooks;
        services = new ServiceRows(BodyWidth, new ServiceRows.Actions {
            ChooseHarness = harness => {
                hooks.ChooseHarness(harness);
                hooks.UseFreeHarness();
            },
            UseKey = hooks.UseOpenAIKey, SaveKey = hooks.SaveOpenAIKey, Changed = Refresh
        });
        backButton = new PushButton("Back", () => Go(page - 1));
        nextButton = new PushButton("Continue", GoNext) { MinWidth = 96 };
        var bar = Look.Line(dots, Look.Row(8, backButton, nextButton));
        bar.Margin = new Thickness(24, 12, 24, 14);
        var content = new StackPanel { Width = 640 };
        foreach (var view in new UIElement[] { stage, body, divider, bar }) content.Children.Add(view);
        Window = Look.Window("Set Up Parra", content, canMinimize: true);
        // Switches change in Windows Settings and CLIs get installed in PowerShell; follow along.
        refresher.Tick += (_, _) => Refresh();
        Palette.Changed += Recolour;
        Window.Closed += (_, _) => {
            refresher.Stop();
            Palette.Changed -= Recolour;
            hooks.Close();
        };
    }

    public void Show() {
        Go(page);
        Window.BringForward();
        refresher.Start();
    }

    private void Go(Page page) {
        this.page = page;
        state = null;
        Refresh();
    }

    private void GoNext() {
        if (page != Page.Harness) { Go(page + 1); return; }
        if (!services.SaveTypedKey()) return;
        hooks.Finish();
        Window.Close();
    }

    private void Recolour() {
        Look.Colour(Window);
        Go(page);
    }

    // MARK: State

    private State CurrentState() => new State(MicrophoneAccess.IsGranted, hooks.Shortcut(),
        page == Page.Harness ? ServiceRows.State.Current(hooks.Harness(), hooks.UsesOpenAIKey()) : null);

    private void Refresh() {
        var next = CurrentState();
        // Default to a harness that works, so a PC with only Codex doesn't stay set to Claude Code.
        if (next.Services != null && !next.Services.IsReady(next.Services.Harness)
            && Harness.All.FirstOrDefault(next.Services.IsReady) is Harness ready) {
            hooks.ChooseHarness(ready);
            next = CurrentState();
        }
        if (next == state) return;
        var gainedAccess = state != null && !state.HasMicrophone && next.HasMicrophone;
        state = next;
        Render(next);
        // Coming back from Windows Settings: bring the guide forward again.
        if (gainedAccess && Window.IsVisible) Window.BringForward();
    }

    // MARK: Layout

    private void Render(State state) {
        stage.Child = MakeScene(state);
        body.Child = Look.Column(12, MakeBody(state).ToArray());
        divider.Background = Palette.Separator.Brush();
        backButton.Visibility = page == Page.Welcome ? Visibility.Collapsed : Visibility.Visible;
        var waiting = page == Page.Microphone && !state.HasMicrophone;
        nextButton.Content = page switch {
            Page.Welcome => "Get Started",
            Page.Harness => "Finish",
            _ => waiting ? "Skip for Now" : "Continue"
        };
        // While a step waits on an action, Return belongs to that action's button.
        nextButton.IsDefault = !waiting;
        dots.Current = (int)page;
        backButton.InvalidateVisual();
        nextButton.InvalidateVisual();
    }

    // MARK: Pages

    private Scene MakeScene(State state) {
        switch (page) {
            case Page.Welcome: return new WelcomeScene(state.Shortcut);
            case Page.Microphone: return new MicrophoneScene(state.HasMicrophone);
            case Page.Shortcut: return new ShortcutScene(state.Shortcut);
            default:
                var chosen = state.Services.Harness;
                if (state.Services.UsesKey) return HarnessScene.Ready("OpenAI API", "Your key");
                if (state.Services.AnyReady) return HarnessScene.Ready(chosen.Name, "Signed in");
                // Show the step closest to working: a sign-in beats an install.
                var signedOut = new[] { chosen }.Concat(Harness.All).FirstOrDefault(harness => state.Services.ReadinessOf(harness) == Readiness.SignedOut);
                return signedOut != null
                    ? HarnessScene.Command(signedOut.SignInCommand, "a browser opens; sign in there")
                    : HarnessScene.Command(chosen.InstallCommand, "wait for it to finish, then come back");
        }
    }

    private IEnumerable<UIElement> MakeBody(State state) {
        var shortcut = state.Shortcut;
        var hold = shortcut.UsesCapsLock ? "Tap Caps Lock" : "Hold " + shortcut.Label;
        switch (page) {
            case Page.Welcome:
                yield return Heading("Welcome to Parra", "Hold a shortcut, speak, and let go. Parra types your words where your cursor is.");
                yield return Hint("\uE70E",
                    "Parra lives by the clock on your taskbar. If you can’t see its microphone, click the arrow there and drag it out.");
                break;

            case Page.Microphone:
                yield return Heading("Allow the microphone", "Parra listens only while you dictate.");
                yield return state.HasMicrophone
                    ? Look.Row(8, Look.Icon("\uE930", 16, Palette.Green), Look.Text("Microphone is on.", 13, Palette.Label, FontWeights.Medium))
                    : Look.Row(10, new PushButton("Open Settings", () => Open(MicrophoneAccess.Settings), primary: true),
                                   Look.Caption("Turn on both switches, then come back."));
                break;

            case Page.Shortcut:
                yield return Heading(shortcut.UsesCapsLock ? "Tap Caps Lock to talk" : hold + " to talk",
                                     (shortcut.UsesCapsLock ? "Tap again to stop." : "Let go to stop.") + " Your words appear at your cursor.");
                yield return Hint("\uE765", "Change it any time in Parra’s Settings.");
                break;

            case Page.Harness:
                var ready = state.CanDictate;
                yield return Heading(ready ? "You’re all set" : "Install Claude Code or Codex",
                                     ready ? hold + " in any app to dictate."
                                         : "Parra needs one of them to turn speech into text. It’s free with your subscription.");
                foreach (var row in services.HarnessRows(state.Services)) yield return row;
                if (!ready) {
                    yield return Callout("\uE7BA",
                        "Parra won’t work until one is installed and signed in. Paste a command into PowerShell and press Enter.", Palette.Orange);
                    var open = new PushButton("Open PowerShell", () => Open("powershell.exe")) { HorizontalAlignment = HorizontalAlignment.Left };
                    yield return open;
                }
                foreach (var row in services.KeyRows(state.Services)) yield return row;
                break;
        }
    }

    private static void Open(string target) {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = home })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) {} // The person's PC blocks it; the text says where to go.
    }

    // MARK: Building blocks

    private static UIElement Heading(string title, string detail) =>
        Look.Column(6, Look.Text(title, 20, Palette.Label, FontWeights.SemiBold), Look.Text(detail, 13, Palette.SecondaryLabel, null, BodyWidth));

    private static UIElement Hint(string glyph, string text) {
        var icon = Look.Icon(glyph, 14, Palette.SecondaryLabel);
        icon.VerticalAlignment = VerticalAlignment.Top;
        return Look.Row(10, icon, Look.Caption(text, BodyWidth - 26));
    }

    private static UIElement Callout(string glyph, string text, Color colour) {
        var icon = Look.Icon(glyph, 14, colour);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        var card = Look.Card(Look.Row(8, icon, Look.Text(text, 12.5, Palette.Label, null, BodyWidth - 50)), new Thickness(12, 9, 12, 9),
                             colour.Faded(0.1), colour.Faded(0.35));
        card.Width = BodyWidth;
        return card;
    }

    private sealed class PageDots : FrameworkElement {
        private static readonly int Count = Enum.GetValues(typeof(Page)).Length;
        private int current;

        public PageDots() => HorizontalAlignment = HorizontalAlignment.Left;

        public int Current { set { current = value; InvalidateVisual(); } }

        protected override Size MeasureOverride(Size available) => new Size(Count * 14, 8);

        protected override void OnRender(DrawingContext context) {
            for (var index = 0; index < Count; index++) {
                context.DrawEllipse((index == current ? Palette.Accent : Palette.Label.Faded(0.2)).Brush(), null,
                                    new Point(index * 14 + 4, ActualHeight / 2), 3, 3);
            }
        }
    }
}
