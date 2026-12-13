import AppKit
import Carbon

/// Observe the right modifier without swallowing normal Command shortcuts.
final class RightCommandKey {
    private var tap: CFMachPort?
    private var pending: DispatchWorkItem?
    private var active = false
    private let press: () -> Void
    private let release: () -> Void
    private let cancel: () -> Void

    init?(press: @escaping () -> Void, release: @escaping () -> Void, cancel: @escaping () -> Void) {
        self.press = press
        self.release = release
        self.cancel = cancel
        let mask = (1 << CGEventType.flagsChanged.rawValue) | (1 << CGEventType.keyDown.rawValue)
        guard let tap = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .tailAppendEventTap,
            options: .listenOnly, eventsOfInterest: CGEventMask(mask), callback: { _, type, event, context in
                if let context {
                    let key = Unmanaged<RightCommandKey>.fromOpaque(context).takeUnretainedValue()
                    key.handle(type, event)
                }
                return Unmanaged.passUnretained(event)
            }, userInfo: Unmanaged.passUnretained(self).toOpaque()) else { return nil }
        self.tap = tap
        CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(nil, tap, 0), .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        guard CGEvent.tapIsEnabled(tap: tap) else {
            CFMachPortInvalidate(tap)
            return nil
        }
    }

    deinit {
        pending?.cancel()
        if let tap { CFMachPortInvalidate(tap) }
    }

    private func handle(_ type: CGEventType, _ event: CGEvent) {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            finish(cancelled: true)
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return
        }
        guard type == .flagsChanged,
              event.getIntegerValueField(.keyboardEventKeycode) == kVK_RightCommand else {
            finish(cancelled: true)
            return
        }
        let flags = event.flags
        guard flags.rawValue & UInt64(NX_DEVICERCMDKEYMASK) != 0 else {
            finish(cancelled: false)
            return
        }
        guard pending == nil, !active, flags.rawValue & UInt64(NX_DEVICELCMDKEYMASK) == 0,
              flags.intersection([.maskShift, .maskAlternate, .maskControl, .maskSecondaryFn]).isEmpty else { return }
        // Give a normal shortcut a chance to arrive before opening the microphone.
        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            self.pending = nil
            self.active = true
            self.press()
        }
        pending = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15, execute: work)
    }

    private func finish(cancelled: Bool) {
        pending?.cancel()
        pending = nil
        guard active else { return }
        active = false
        if cancelled { cancel() } else { release() }
    }
}
