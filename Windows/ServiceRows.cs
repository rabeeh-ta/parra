using System;
using System.Collections.Generic;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

/// The ways Parra can turn speech into text, as rows: the free harnesses, then the optional paid OpenAI key.
/// The setup guide and Settings both draw them from here, so the two always look the same.
sealed class ServiceRows {
    /// UsesKey means dictation goes through the person's own OpenAI key instead of the harness.
    public sealed record State(Readiness Claude, Readiness Codex, Harness Harness, bool UsesKey, bool HasKey) {
        public static State Current(Harness harness, bool usesKey) =>
            new State(Harness.Claude.Readiness, Harness.Codex.Readiness, harness, usesKey, OpenAIKey.Exists);

        public Readiness ReadinessOf(Harness harness) => harness == Harness.Claude ? Claude : Codex;
        public bool IsReady(Harness harness) => ReadinessOf(harness) == Readiness.Ready;
        public bool AnyReady => Harness.All.Any(IsReady);
    }

    public sealed class Actions {
        /// The person picked a free harness, which also stops using the key.
        public Action<Harness> ChooseHarness;
        public Action UseKey;
        /// Saves a pasted key and switches to it. False if Windows refused it.
        public Func<string, bool> SaveKey;
        /// Offered as Remove Key once a key is saved. Leave it out to hide the button.
        public Action RemoveKey;
        /// Something changed, so the owner should redraw.
        public Action Changed;
    }

    private readonly double width;
    private readonly Actions actions;
    private PasswordBox keyField;

    public ServiceRows(double width, Actions actions) {
        this.width = width;
        this.actions = actions;
    }

    public IEnumerable<UIElement> HarnessRows(State state) => Harness.All.Select(harness => HarnessRow(harness, state));

    /// A one-line note that the key is optional and paid, then the OpenAI row.
    public IEnumerable<UIElement> KeyRows(State state) => new UIElement[] {
        Look.Caption("Optional: dictate faster with your own OpenAI API key. OpenAI bills you for each dictation.", width),
        KeyRow(state)
    };

    /// Saves whatever is typed in the key field. False only when a typed key couldn't be saved.
    public bool SaveTypedKey() {
        var key = keyField?.Password.Trim();
        if (string.IsNullOrEmpty(key)) return true;
        if (!actions.SaveKey(key)) {
            SystemSounds.Beep.Play();
            return false;
        }
        actions.Changed();
        return true;
    }

    // MARK: Rows

    private UIElement HarnessRow(Harness harness, State state) {
        var readiness = state.ReadinessOf(harness);
        var isReady = readiness == Readiness.Ready;
        var radio = new Radio(harness.Name, !state.UsesKey && isReady && state.Harness == harness, () => {
            actions.ChooseHarness(harness);
            actions.Changed();
        }) { IsEnabled = isReady };
        var (label, colour) = readiness switch {
            Readiness.Ready => ("Ready", Palette.Green),
            Readiness.SignedOut => ("Not signed in", Palette.Orange),
            _ => ("Not installed", Palette.SecondaryLabel)
        };
        var top = Top(radio, harness.Account, label, colour);
        // Once one harness works, the other needs no instructions.
        if (state.AnyReady) return Card(top);
        var command = readiness == Readiness.SignedOut ? harness.SignInCommand : harness.InstallCommand;
        var field = Look.Text(command, 12, Palette.Label);
        field.FontFamily = Look.Mono;
        PushButton copy = null;
        copy = new PushButton("Copy", async () => {
            if (!Clipboard.SetText(command)) return;
            copy.Content = "Copied";
            await Task.Delay(1_500);
            copy.Content = "Copy";
        }, small: true);
        return Card(top, Look.Line(Look.Row(8, Look.Caption(readiness == Readiness.SignedOut ? "Sign in:" : "Install:"),
                                               Look.Card(field, new Thickness(8, 3, 8, 3))), copy));
    }

    private UIElement KeyRow(State state) {
        var radio = new Radio("OpenAI API", state.UsesKey, () => {
            actions.UseKey();
            actions.Changed();
        }) { IsEnabled = state.HasKey };
        var top = Top(radio, "Your API key · Faster, paid", state.HasKey ? "Ready" : "Not added", state.HasKey ? Palette.Green : Palette.SecondaryLabel);
        if (!state.HasKey) {
            // Same shape as the install line: label, field, small button.
            keyField = new PasswordBox {
                FontFamily = Look.Mono, FontSize = 12, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                Foreground = Palette.Label.Brush(), CaretBrush = Palette.Label.Brush(), VerticalContentAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(keyField, "OpenAI API key");
            var label = Look.Caption("API key:");
            label.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(label, Dock.Left);
            var save = new PushButton("Save", () => SaveTypedKey(), small: true) { Margin = new Thickness(8, 0, 0, 0) };
            var line = Look.Line(Look.Card(keyField, new Thickness(6, 2, 6, 2), Palette.Control), save);
            line.Children.Insert(0, label);
            return Card(top, line);
        }
        keyField = null;
        if (actions.RemoveKey == null) return Card(top);
        return Card(top, Look.Line(Look.Caption("Saved in Windows Credential Manager."), new PushButton("Remove Key", () => {
            actions.RemoveKey();
            actions.Changed();
        }, small: true)));
    }

    // MARK: Building blocks

    private static UIElement Top(Radio radio, string detail, string badge, Color colour) =>
        Look.Line(Look.Row(8, radio, Look.Caption(detail)), Look.Text(badge, 12, colour, FontWeights.Medium));

    private UIElement Card(params UIElement[] lines) {
        var card = Look.Card(Look.Column(8, lines), new Thickness(12, 10, 12, 10));
        card.Width = width;
        return card;
    }
}
