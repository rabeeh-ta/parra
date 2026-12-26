using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

/// Parra's settings: how speech becomes text, and the shortcut that starts dictation.
/// Quick actions, like History and switching harness, stay in the menu.
sealed class SettingsWindow {
    public sealed class Hooks {
        public Func<ServiceRows.State> Services;
        public Action<Harness> ChooseHarness;
        public Action UseOpenAIKey;
        public Func<string, bool> SaveOpenAIKey;
        public Action RemoveOpenAIKey;
        /// The active shortcut, or null when none could be registered.
        public Func<Shortcut> Shortcut;
        public Func<IReadOnlyList<Shortcut>> CustomShortcuts;
        public Action<Shortcut> SelectShortcut;
        public Action RecordShortcut;
        public Action<Shortcut> RemoveShortcut;
        public Func<UpdateStatus> UpdateStatus;
        public Action CheckForUpdates;
        public Action<Uri> OpenReleasePage;
    }

    private sealed record State(ServiceRows.State Services, Shortcut Shortcut, string CustomShortcuts, UpdateStatus UpdateStatus);

    private const double BodyWidth = 520;

    public readonly Window Window;
    private readonly Hooks hooks;
    private readonly ServiceRows services;
    private readonly ScrollViewer body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private readonly DispatcherTimer refresher = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    private State state;

    public SettingsWindow(Hooks hooks) {
        this.hooks = hooks;
        services = new ServiceRows(BodyWidth, new ServiceRows.Actions {
            ChooseHarness = hooks.ChooseHarness, UseKey = hooks.UseOpenAIKey, SaveKey = hooks.SaveOpenAIKey,
            RemoveKey = hooks.RemoveOpenAIKey, Changed = Redraw
        });
        Window = Look.Window("Parra Settings", body);
        Window.MaxHeight = SystemParameters.WorkArea.Height;
        // CLIs get installed and signed in from PowerShell; follow along while the window is open.
        refresher.Tick += (_, _) => Refresh();
        Palette.Changed += Recolour;
        Window.Closed += (_, _) => {
            refresher.Stop();
            Palette.Changed -= Recolour;
        };
    }

    public void Show() {
        Redraw();
        Window.BringForward();
        refresher.Start();
    }

    private void Recolour() {
        Look.Colour(Window);
        Redraw();
    }

    private void Refresh() {
        var customShortcuts = string.Join("\n", hooks.CustomShortcuts().Select(choice => choice.Saved));
        var next = new State(hooks.Services(), hooks.Shortcut(), customShortcuts, hooks.UpdateStatus());
        if (next == state) return;
        state = next;
        Render(next);
    }

    /// Redraws even when nothing changed, so a radio button that was clicked but refused snaps back.
    private void Redraw() {
        state = null;
        Refresh();
    }

    // MARK: Layout

    private void Render(State state) {
        var transcription = Section("Transcription", "Claude Code and Codex are free with your subscription.")
            .Concat(services.HarnessRows(state.Services)).Concat(services.KeyRows(state.Services));
        var shortcut = Section("Shortcut", "Hold a shortcut while you talk, or tap Caps Lock to start and stop.")
            .Append(ShortcutCard(state.Shortcut)).Append(Leading(new PushButton("Record New Shortcut…", () => {
                hooks.RecordShortcut();
                Redraw();
            })));
        var updates = Section("Updates", "Parra installs new versions by itself when you’re not dictating.").Append(UpdateCard(state.UpdateStatus));
        var content = Look.Column(20, new[] { transcription, shortcut, updates }.Select(section => Look.Column(10, section.ToArray())).ToArray());
        content.Margin = new Thickness(24, 20, 24, 24);
        body.Content = content;
    }

    private UIElement ShortcutCard(Shortcut active) {
        var lines = Shortcut.HoldOptions.Select(choice => ShortcutLine(choice, active, Look.Caption("Hold to talk")))
            .Concat(hooks.CustomShortcuts().Select(choice => ShortcutLine(choice, active, new PushButton("Remove", () => {
                hooks.RemoveShortcut(choice);
                Redraw();
            }, small: true))))
            .Append(ShortcutLine(Shortcut.CapsLock, active, Look.Caption("Tap to start, tap to send")));
        return Card(Look.Column(8, lines.ToArray()));
    }

    private UIElement ShortcutLine(Shortcut choice, Shortcut active, UIElement trailing) =>
        Look.Line(Leading(new Radio(choice.Label, choice.Equals(active), () => {
            hooks.SelectShortcut(choice);
            Redraw();
        })), trailing);

    private UIElement UpdateCard(UpdateStatus status) {
        PushButton button = null;
        if (status.Page != null) {
            button = new PushButton("Download…", () => hooks.OpenReleasePage(status.Page), small: true);
        } else if (status != UpdateStatus.Unavailable) {
            button = new PushButton("Check Now", () => {
                hooks.CheckForUpdates();
                Redraw();
            }, small: true) { IsEnabled = !status.IsBusy };
        }
        return Card(Look.Line(Look.Column(2, Look.Text("Parra " + ReleaseUpdates.VersionLabel, 13, Palette.Label, FontWeights.SemiBold),
                                             Look.Caption(status.Label)), button));
    }

    // MARK: Building blocks

    private static IEnumerable<UIElement> Section(string title, string detail) =>
        new[] { Look.Column(2, Look.Text(title, 15, Palette.Label, FontWeights.SemiBold), Look.Caption(detail)) };

    private static UIElement Card(UIElement content) {
        var card = Look.Card(content, new Thickness(12, 10, 12, 10));
        card.Width = BodyWidth;
        return card;
    }

    private static T Leading<T>(T view) where T : FrameworkElement {
        view.HorizontalAlignment = HorizontalAlignment.Left;
        return view;
    }
}
