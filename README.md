<p align="center">
  <img src="website/logo.png" width="96" alt="Parra" />
</p>

<h1 align="center">Parra</h1>

<p align="center">Hold a key, talk, let go. Your words land in whatever you're typing.</p>

Parra is a dictation app for the macOS menu bar and the Windows taskbar, and the whole download is **1.1 MB** (0.5 MB on Windows). That's about as small as a dictation app gets: it's native Swift on the Mac, native C# on Windows, and ships no speech model. Transcription runs through Claude Code or Codex on your Claude or ChatGPT account, free plans included, so dictation costs nothing extra. Want it faster? Add your own OpenAI API key.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/setup-dark.gif">
    <img src="docs/setup-light.gif" width="640" alt="Hold ⌃⌥Space, speak, and your words appear where you're typing" />
  </picture>
</p>

**[Download Parra.dmg](https://github.com/rabeeh-ta/parra/releases/latest/download/Parra.dmg)** (1.1 MB) · macOS 11+, Apple silicon and Intel

**[Download Parra.exe](https://github.com/rabeeh-ta/parra/releases/latest/download/Parra.exe)** (0.5 MB) · Windows 10 and 11

## Use it

1. Open the DMG and double-click Parra. It moves itself to Applications. On Windows, open `Parra.exe`: it installs itself and adds Parra to Start.
2. Follow the setup guide: microphone, Accessibility (for paste, Mac only) and your shortcut.
3. Hold **⌃⌥Space** (**Ctrl+Alt+Space** on Windows), speak, release. The text is pasted where your cursor is.

You need one of:

- **Claude Code**, signed in with `claude auth login`
- **Codex CLI**, signed in with `codex login` (ChatGPT)
- **An OpenAI API key** (faster, billed per use, kept in your Keychain or Windows Credential Manager)

The menu bar icon keeps your last five transcripts. **Settings** (⌘,) switches service and shortcut: ⌃⌥Space, F8, Caps Lock (tap to start, tap to send) or one you record.

On Windows the icon sits by the clock. If you can't see it, click the arrow there and drag it out, or open Parra again to get to its Settings. Parra can't type into apps running as administrator.

<details>
<summary>macOS says it can't verify Parra</summary>

Parra isn't notarized yet. Click **Done**, open **System Settings → Privacy & Security**, scroll to **Security** and click **Open Anyway** next to Parra. You only do this once. If the button is missing, double-click Parra in the DMG again first.

</details>

<details>
<summary>Windows says it protected your PC</summary>

Parra isn't signed with a Microsoft-trusted certificate yet. Click **More info**, then **Run anyway**. To remove Parra later, use **Settings → Apps → Installed apps**.

</details>

<details>
<summary>Privacy</summary>

Audio stays in memory and goes only to the service you picked. Parra stores your last five transcripts locally, nothing else. Claude Code and Codex use undocumented dictation endpoints that may change.

</details>

## Build

```sh
./build.sh --run              # build and open
./package-dmg.sh              # universal build → dist/Parra.dmg
./make-signing-certificate.sh # one-time: create the Parra Self-Signed certificate
```

On Windows:

```powershell
.\build.ps1 -Run              # build dist\Parra.exe and open it
```

`Sources/` is the Mac app and `Windows/` is the Windows one, with matching file names. The Windows build needs Visual Studio 2022 or its Build Tools, with the **.NET desktop build tools** workload. If scripts are blocked, run it with `powershell -ExecutionPolicy Bypass -File build.ps1 -Run`.

The Mac build needs Apple's Command Line Tools (and Python 3.10+ for the DMG). Builds sign with the **Parra Self-Signed** certificate when it's in your keychain, so macOS keeps Parra's permissions across rebuilds and updates; set `PARRA_SIGN_IDENTITY` to use a different identity. Pushes to `master` build the DMG and `Parra.exe`, publish them in one GitHub release and deploy `website/` to GitHub Pages. The release workflow signs with the `PARRA_SIGNING_CERTIFICATE` and `PARRA_SIGNING_CERTIFICATE_PASSWORD` secrets and fails without them; `make-signing-certificate.sh` prints the commands to set them.

## License

[MIT](LICENSE)
