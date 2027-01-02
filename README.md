<p align="center">
  <img src="website/logo.png" width="96" alt="Parra" />
</p>

<h1 align="center">Parra</h1>

<p align="center">Hold a key, talk, let go. Your words land in whatever you're typing.</p>

Parra is a macOS menu bar app for English dictation. Everything runs on your Mac: no account, no internet, no cost. The whole download is **under 40 MB**, speech model included. That model is [TinyASR](https://github.com/dkaraush/tinyasr), open-sourced by Telegram, and it transcribes while you talk, so the text lands moments after you let go.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/setup-dark.gif">
    <img src="docs/setup-light.gif" width="640" alt="Hold ⌃⌥Space, speak, and your words appear where you're typing" />
  </picture>
</p>

**[Download Parra.dmg](https://github.com/rabeeh-ta/parra/releases/latest/download/Parra.dmg)** (under 40 MB) · macOS 11+, Apple silicon and Intel

## Use it

1. Open the DMG and double-click Parra. It moves itself to Applications.
2. Follow the setup guide: microphone, Accessibility (for paste) and your shortcut.
3. Hold **⌃⌥Space**, speak, release. The text is pasted where your cursor is.

Spelling follows your Mac's language: American, British, Canadian or Australian English.

The menu bar icon keeps your last five transcripts. **Settings** (⌘,) changes the shortcut: ⌃⌥Space, F8, Caps Lock (tap to start, tap to send) or one you record.

<details>
<summary>macOS says it can't verify Parra</summary>

Parra isn't notarized yet. Click **Done**, open **System Settings → Privacy & Security**, scroll to **Security** and click **Open Anyway** next to Parra. You only do this once. If the button is missing, double-click Parra in the DMG again first.

</details>

<details>
<summary>Privacy</summary>

Your voice never leaves your Mac. Audio stays in memory and is gone once it becomes text. Parra stores your last five transcripts locally, nothing else. It goes online only to check GitHub for updates.

</details>

## Build

```sh
./build.sh --run              # build and open
./package-dmg.sh              # universal build → dist/Parra.dmg
./make-signing-certificate.sh # one-time: create the Parra Self-Signed certificate
```

Needs Apple's Command Line Tools and [Rust](https://rustup.rs) (and Python 3.10+ for the DMG). The first build runs `fetch-speech.sh`, which downloads the speech model from Hugging Face and builds the TinyASR library, both pinned to exact versions. Builds sign with the **Parra Self-Signed** certificate when it's in your keychain, so macOS keeps Parra's permissions across rebuilds and updates; set `PARRA_SIGN_IDENTITY` to use a different identity. Pushes to `master` build the DMG, publish a GitHub release and deploy `website/` to GitHub Pages. The release workflow signs with the `PARRA_SIGNING_CERTIFICATE` and `PARRA_SIGNING_CERTIFICATE_PASSWORD` secrets and fails without them; `make-signing-certificate.sh` prints the commands to set them.

## License

[MIT](LICENSE). TinyASR is Apache 2.0 and Silero VAD is MIT; see [the notices](Resources/ThirdPartyNotices.txt).
