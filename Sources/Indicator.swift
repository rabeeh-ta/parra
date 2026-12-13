import AppKit

final class Indicator: NSView {
    private let panel = NSPanel(
        contentRect: NSRect(x: 0, y: 0, width: 176, height: 46),
        styleMask: [.borderless, .nonactivatingPanel],
        backing: .buffered, defer: true
    )
    private var message: String?
    private let preview = NSTextField(wrappingLabelWithString: "")
    private let previewClip = NSClipView()
    private var animationTimer: Timer?
    private var expansion: CGFloat = 1
    private var expansionStart: TimeInterval = 0
    private var revisionStart: TimeInterval = 0
    private var changedRange = NSRange()
    private var levels = Array(repeating: CGFloat(0), count: 21)
    private var hideTask: DispatchWorkItem?

    init() {
        super.init(frame: NSRect(x: 0, y: 0, width: 176, height: 46))
        panel.contentView = self
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.level = .floating
        panel.ignoresMouseEvents = true
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        previewClip.drawsBackground = false
        previewClip.isHidden = true
        previewClip.documentView = preview
        addSubview(previewClip)
    }

    required init?(coder: NSCoder) { nil }

    func show(_ message: String? = nil, dismissAfter: TimeInterval? = nil) {
        hideTask?.cancel()
        stopAnimation()
        previewClip.isHidden = true
        preview.stringValue = ""
        self.message = message
        levels = Array(repeating: 0, count: levels.count)
        if let screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) }) ?? NSScreen.main {
            let available = screen.visibleFrame
            let width: CGFloat = message == nil ? 176 : 320
            panel.setFrame(NSRect(x: available.midX - width / 2, y: available.minY + 26, width: width, height: 46), display: false)
        }
        needsDisplay = true
        panel.orderFrontRegardless()
        if let dismissAfter {
            let task = DispatchWorkItem { [weak self] in self?.hide() }
            hideTask = task
            DispatchQueue.main.asyncAfter(deadline: .now() + dismissAfter, execute: task)
        }
    }

    func updatePreview(_ text: String) {
        guard message == nil, panel.isVisible, let screen = panel.screen else { return }
        let previous = preview.stringValue
        guard previous != text else { return }
        let expanded = !text.isEmpty
        let appearing = expanded && previewClip.isHidden
        if previewClip.isHidden == expanded {
            let available = screen.visibleFrame
            let width: CGFloat = expanded ? min(520, available.width - 32) : 176
            panel.setFrame(NSRect(x: available.midX - width / 2, y: panel.frame.minY,
                                  width: width, height: expanded ? 94 : 46), display: false)
            needsDisplay = true
            previewClip.isHidden = !expanded
        }
        guard expanded else {
            stopAnimation()
            preview.stringValue = ""
            return
        }

        // Pin the bottom two lines while Claude revises the current phrase.
        let paragraph = NSMutableParagraphStyle()
        paragraph.minimumLineHeight = 20
        paragraph.maximumLineHeight = 20
        paragraph.alignment = .left
        preview.attributedStringValue = NSAttributedString(string: text, attributes: [
            .font: NSFont.systemFont(ofSize: 15, weight: .medium),
            .foregroundColor: NSColor.white,
            .paragraphStyle: paragraph
        ])
        let width = bounds.width - 36
        preview.preferredMaxLayoutWidth = width
        let height = ceil(preview.intrinsicContentSize.height)
        let visibleHeight = min(40, height)
        previewClip.frame = NSRect(x: 18, y: 80 - visibleHeight, width: width, height: visibleHeight)
        preview.setFrameSize(NSSize(width: width, height: height))
        previewClip.scroll(to: NSPoint(x: 0, y: height - visibleHeight))
        guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return stopAnimation() }
        let now = ProcessInfo.processInfo.systemUptime
        if appearing {
            expansionStart = now
            expansion = 0
        }
        revisionStart = now
        changedRange = Self.changedText(from: previous, to: text)
        if animationTimer == nil {
            let timer = Timer(timeInterval: 1.0 / 60, repeats: true) { [weak self] _ in
                self?.animatePreview()
            }
            RunLoop.main.add(timer, forMode: .common)
            animationTimer = timer
        }
        animatePreview()
    }

    // Claude can revise words in the middle of a phrase. Keep both stable ends opaque.
    private static func changedText(from previous: String, to text: String) -> NSRange {
        let oldWords = previous.split(whereSeparator: \.isWhitespace)
        let words = text.split(whereSeparator: \.isWhitespace)
        let prefix = zip(oldWords, words).prefix { $0 == $1 }.count
        let oldTail = oldWords.dropFirst(prefix)
        let newTail = words.dropFirst(prefix)
        let suffix = zip(oldTail.reversed(), newTail.reversed()).prefix { $0 == $1 }.count
        let changed = newTail.dropLast(suffix)
        guard let first = changed.first, let last = changed.last else { return NSRange() }
        return NSRange(first.startIndex..<last.endIndex, in: text)
    }

    private func animatePreview() {
        let now = ProcessInfo.processInfo.systemUptime
        if expansion < 1 {
            let progress = min(1, (now - expansionStart) / 0.30)
            expansion = 1 - pow(1 - progress, 3)
            needsDisplay = true
        }
        // Keep the final line width throughout the reveal to avoid reflow.
        previewClip.alphaValue = min(1, max(0, (expansion - 0.96) / 0.04))
        let progress = min(1, (now - revisionStart) / 0.26)
        let styled = NSMutableAttributedString(attributedString: preview.attributedStringValue)
        styled.addAttribute(.foregroundColor, value: NSColor.white.withAlphaComponent(0.1 + progress * 0.9),
                            range: changedRange)
        preview.attributedStringValue = styled
        if expansion == 1 && progress == 1 { stopAnimation() }
    }

    private func stopAnimation() {
        animationTimer?.invalidate()
        animationTimer = nil
        expansion = 1
        previewClip.alphaValue = 1
    }

    func append(_ level: CGFloat) {
        levels.removeFirst()
        // Make quiet speech more visible while keeping loud peaks within the panel.
        levels.append(level * (2 - level))
        needsDisplay = true
    }

    func hide() {
        hideTask?.cancel()
        stopAnimation()
        preview.stringValue = ""
        panel.orderOut(nil)
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor(calibratedWhite: 0.10, alpha: 0.98).setFill()
        var background = bounds
        if expansion < 1 {
            background.size.width = 176 + (bounds.width - 176) * expansion
            background.origin.x = bounds.midX - background.width / 2
            background.size.height = 46 + (bounds.height - 46) * expansion
        }
        let capsule = NSBezierPath(roundedRect: background.insetBy(dx: 0.5, dy: 0.5), xRadius: 23, yRadius: 23)
        capsule.fill()
        NSColor(calibratedWhite: 1, alpha: 0.15).setStroke()
        capsule.stroke()
        if let message {
            let style: [NSAttributedString.Key: Any] = [
                .font: NSFont.systemFont(ofSize: 12, weight: .medium),
                .foregroundColor: NSColor.white
            ]
            let size = (message as NSString).size(withAttributes: style)
            (message as NSString).draw(at: NSPoint(x: bounds.midX - size.width / 2, y: bounds.midY - size.height / 2), withAttributes: style)
            return
        }
        NSColor(calibratedRed: 1, green: 0.39, blue: 0.40, alpha: 1).setFill()
        let origin = bounds.midX - 88
        NSBezierPath(ovalIn: NSRect(x: origin + 16, y: 20, width: 6, height: 6)).fill()
        for (index, level) in levels.enumerated() {
            let height = 4 + level * CGFloat(20 + index % 3 * 4)
            NSColor(calibratedWhite: 1, alpha: 0.45 + level * 0.55).setFill()
            NSBezierPath(roundedRect: NSRect(x: origin + 33 + CGFloat(index) * 6, y: 23 - height / 2, width: 3, height: height), xRadius: 1.5, yRadius: 1.5).fill()
        }
    }
}
