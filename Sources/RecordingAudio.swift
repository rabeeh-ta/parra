import AppKit
import AudioToolbox

enum RecordingAudioMode: String, CaseIterable {
    case off, lower, pause

    var title: String {
        switch self {
        case .off: return "Keep playing"
        case .lower: return "Lower system volume"
        case .pause: return "Pause Apple Music & Spotify"
        }
    }

    static var preferred: Self {
        get { UserDefaults.standard.string(forKey: "recordingAudio").flatMap(Self.init(rawValue:)) ?? .lower }
        set { UserDefaults.standard.set(newValue.rawValue, forKey: "recordingAudio") }
    }
}

final class RecordingAudio {
    private var fade: VolumeFade?
    private var paused: [MusicPlayer] = []

    func begin() {
        switch RecordingAudioMode.preferred {
        case .off: return
        case .lower:
            if fade?.device != OutputVolume.current {
                fade?.restore()
                fade = nil
            }
            if fade == nil { fade = VolumeFade() }
            fade?.lower()
        case .pause:
            for id in ["com.apple.Music", "com.spotify.client"] {
                if let player = MusicPlayer(bundleID: id), player.pauseIfPlaying() {
                    paused.append(player)
                }
            }
        }
    }

    func end(immediate: Bool = false) {
        if let fade {
            if immediate {
                fade.restore()
                self.fade = nil
            } else {
                fade.raise { [weak self] in self?.fade = nil }
            }
        }
        let players = paused
        paused.removeAll()
        for player in players { player.resumeIfUnchanged() }
    }
}

private enum OutputVolume {
    static var current: AudioDeviceID? {
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
            mScope: kAudioObjectPropertyScopeGlobal, mElement: 0)
        var id = AudioDeviceID(0)
        var size = UInt32(MemoryLayout.size(ofValue: id))
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &id) == noErr,
              id != kAudioObjectUnknown else { return nil }
        return id
    }

    private static let volume = AudioObjectPropertyAddress(
        mSelector: kAudioHardwareServiceDeviceProperty_VirtualMainVolume,
        mScope: kAudioDevicePropertyScopeOutput, mElement: 0)

    static func read(_ device: AudioDeviceID) -> Float? {
        var address = volume
        var value: Float = 0
        var size = UInt32(MemoryLayout.size(ofValue: value))
        guard AudioObjectGetPropertyData(device, &address, 0, nil, &size, &value) == noErr else { return nil }
        return value
    }

    static func write(_ device: AudioDeviceID, _ value: Float) -> Bool {
        var address = volume
        var level = value
        return AudioObjectSetPropertyData(device, &address, 0, nil, UInt32(MemoryLayout<Float>.size), &level) == noErr
    }
}

private final class VolumeFade {
    let device: AudioDeviceID
    private let original: Float
    private var last: Float
    private var timer: Timer?

    init?() {
        guard let output = OutputVolume.current, let volume = OutputVolume.read(output), volume > 0 else { return nil }
        device = output
        original = volume
        last = volume
    }

    func lower() { ramp(to: original * 0.25, duration: 0.18) }

    func raise(completion: @escaping () -> Void) {
        ramp(to: original, duration: 0.32, completion: completion)
    }

    func restore() {
        timer?.invalidate()
        _ = apply(original)
    }

    // Respect manual changes, including a change made while the volume was low.
    private func apply(_ value: Float) -> Bool {
        guard let current = OutputVolume.read(device), abs(current - last) < 0.005,
              OutputVolume.write(device, value) else { return false }
        last = value
        return true
    }

    private func ramp(to target: Float, duration: TimeInterval, completion: (() -> Void)? = nil) {
        timer?.invalidate()
        let start = ProcessInfo.processInfo.systemUptime
        let from = last
        let timer = Timer(timeInterval: 0.025, repeats: true) { [weak self] timer in
            guard let self else { return timer.invalidate() }
            let fraction = Float(min(1, (ProcessInfo.processInfo.systemUptime - start) / duration))
            if !self.apply(from + (target - from) * fraction) || fraction == 1 {
                timer.invalidate()
                completion?()
            }
        }
        self.timer = timer
        RunLoop.main.add(timer, forMode: .common)
    }

    deinit { timer?.invalidate() }
}

// Target only running players. A global play/pause toggle could start an unrelated app.
private final class MusicPlayer {
    private let app: NSRunningApplication
    private let bundleID: String
    private var pausedTrack: String?

    init?(bundleID: String) {
        guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first else { return nil }
        self.app = app
        self.bundleID = bundleID
    }

    private func run(_ command: String) -> String? {
        guard !app.isTerminated else { return nil }
        let source = """
        with timeout of 1 second
            tell application id "\(bundleID)"
                \(command)
            end tell
        end timeout
        """
        return NSAppleScript(source: source)?.executeAndReturnError(nil).stringValue
    }

    private var trackProperty: String { bundleID == "com.apple.Music" ? "persistent ID" : "id" }

    func pauseIfPlaying() -> Bool {
        pausedTrack = run("""
        if player state is playing then
            set trackID to \(trackProperty) of current track as text
            pause
            return trackID
        end if
        """)
        return pausedTrack != nil
    }

    func resumeIfUnchanged() {
        guard let pausedTrack, run("if player state is paused then return \(trackProperty) of current track as text") == pausedTrack else { return }
        _ = run("if player state is paused then play")
    }
}
