import AppKit
import Carbon.HIToolbox

/// What can be done from anywhere with a hotkey.
enum HotKeyAction: String, CaseIterable, Identifiable {
    case record, area, pause, screenshot
    var id: String { rawValue }

    var title: String {
        switch self {
        case .record: "Start or stop recording"
        case .area: "Record an area"
        case .pause: "Pause or resume"
        case .screenshot: "Screenshot"
        }
    }

    var defaultShortcut: Shortcut {
        let key = switch self {
        case .record: kVK_ANSI_R
        case .area: kVK_ANSI_A
        case .pause: kVK_ANSI_P
        case .screenshot: kVK_ANSI_S
        }
        return Shortcut(keyCode: UInt32(key), modifiers: UInt32(controlKey | optionKey | cmdKey))
    }
}

/// A key with its modifiers, both as Carbon numbers.
struct Shortcut: Equatable {
    var keyCode: UInt32
    var modifiers: UInt32

    init(keyCode: UInt32, modifiers: UInt32) {
        self.keyCode = keyCode
        self.modifiers = modifiers
    }

    init(event: NSEvent) {
        keyCode = UInt32(event.keyCode)
        modifiers = Self.modifierSymbols.reduce(0) { event.modifierFlags.contains($1.flag) ? $0 | UInt32($1.carbon) : $0 }
    }

    /// E.g. "⌃⌥⌘R", with the letter that's on the key in the current keyboard layout.
    var label: String {
        Self.modifierSymbols.filter { modifiers & UInt32($0.carbon) != 0 }.map(\.symbol).joined() + keyName
    }

    /// Why this can't be a hotkey, or nil if it can.
    var problem: String? {
        if Self.reservedKeys.contains(Int(keyCode)) { return "That key can’t be used in a hotkey." }
        // A hotkey works in every app, so ⌘C or ⌥S would take copying or typing away from all of them.
        if Self.functionKeys[Int(keyCode)] == nil && modifiers.nonzeroBitCount < 2 {
            return "Use at least two of ⌃ ⌥ ⇧ ⌘ with that key."
        }
        return nil
    }

    private var keyName: String {
        let code = Int(keyCode)
        if let name = Self.functionKeys[code] ?? Self.namedKeys[code] { return name }
        return character ?? "Key \(code)"
    }

    private var character: String? {
        guard let source = TISCopyCurrentASCIICapableKeyboardLayoutInputSource()?.takeRetainedValue(),
              let pointer = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else { return nil }
        let data = Unmanaged<CFData>.fromOpaque(pointer).takeUnretainedValue() as Data
        var deadKeys: UInt32 = 0
        var length = 0
        var characters = [UniChar](repeating: 0, count: 4)
        let status = data.withUnsafeBytes { bytes in
            UCKeyTranslate(
                bytes.bindMemory(to: UCKeyboardLayout.self).baseAddress, UInt16(keyCode), UInt16(kUCKeyActionDisplay), 0,
                UInt32(LMGetKbdType()), OptionBits(kUCKeyTranslateNoDeadKeysMask), &deadKeys, characters.count, &length, &characters
            )
        }
        let text = String(utf16CodeUnits: characters, count: length).trimmingCharacters(in: .whitespacesAndNewlines)
        return status == noErr && !text.isEmpty ? text.uppercased() : nil
    }

    private static let modifierSymbols: [(flag: NSEvent.ModifierFlags, carbon: Int, symbol: String)] = [
        (.control, controlKey, "⌃"), (.option, optionKey, "⌥"), (.shift, shiftKey, "⇧"), (.command, cmdKey, "⌘"),
    ]

    /// Keys that type nothing, so they're fine without modifiers.
    private static let functionKeys: [Int: String] = {
        let keys = [kVK_F1, kVK_F2, kVK_F3, kVK_F4, kVK_F5, kVK_F6, kVK_F7, kVK_F8, kVK_F9, kVK_F10, kVK_F11, kVK_F12,
                    kVK_F13, kVK_F14, kVK_F15, kVK_F16, kVK_F17, kVK_F18, kVK_F19, kVK_F20]
        return Dictionary(uniqueKeysWithValues: keys.enumerated().map { ($1, "F\($0 + 1)") })
    }()

    private static let namedKeys: [Int: String] = [
        kVK_Space: "Space", kVK_Home: "↖", kVK_End: "↘", kVK_PageUp: "⇞", kVK_PageDown: "⇟", kVK_Help: "Help",
    ]

    /// The area picker and the annotation tools use these, and Tab switches apps.
    private static let reservedKeys: Set<Int> = [
        kVK_Escape, kVK_Return, kVK_ANSI_KeypadEnter, kVK_Tab, kVK_Delete, kVK_ForwardDelete,
        kVK_LeftArrow, kVK_RightArrow, kVK_UpArrow, kVK_DownArrow,
    ]
}

/// The hotkeys: which keys they are, choosing others, and passing on their presses.
@MainActor
final class HotKeySettings: ObservableObject {
    /// An action without a shortcut has its hotkey turned off.
    @Published private(set) var shortcuts: [HotKeyAction: Shortcut]
    /// The action whose new keys are being waited for.
    @Published private(set) var capturing: HotKeyAction?
    /// What's wrong with the keys that were just pressed.
    @Published private(set) var message: String?
    /// Hotkeys macOS didn't accept.
    @Published private(set) var failed: [HotKeyAction] = []

    private let defaults: UserDefaults
    private var perform: ((HotKeyAction) -> Void)?
    private var registered: [HotKey] = []
    private var keyMonitor: Any?
    private var focusObserver: NSObjectProtocol?

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let saved = defaults.dictionary(forKey: "hotKeys") ?? [:]
        shortcuts = [:]
        for action in HotKeyAction.allCases {
            // Saved as [key, modifiers], or [] when turned off.
            guard let numbers = saved[action.rawValue] as? [Int] else {
                shortcuts[action] = action.defaultShortcut
                continue
            }
            if numbers.count == 2, let key = UInt32(exactly: numbers[0]), let modifiers = UInt32(exactly: numbers[1]) {
                shortcuts[action] = Shortcut(keyCode: key, modifiers: modifiers)
            }
        }
    }

    /// Turns the hotkeys on. `perform` is called on every press.
    func start(perform: @escaping (HotKeyAction) -> Void) {
        self.perform = perform
        register()
    }

    func label(_ action: HotKeyAction) -> String? { shortcuts[action]?.label }

    /// For the end of a tooltip: " (⌃⌥⌘R)", or nothing when the hotkey is off.
    func hint(_ action: HotKeyAction) -> String { label(action).map { " (\($0))" } ?? "" }

    var isDefault: Bool { HotKeyAction.allCases.allSatisfy { shortcuts[$0] == $0.defaultShortcut } }

    func reset() {
        endCapture()
        shortcuts = Dictionary(uniqueKeysWithValues: HotKeyAction.allCases.map { ($0, $0.defaultShortcut) })
        save()
    }

    // MARK: - Choosing new keys

    /// The next keys pressed in this app become the hotkey. Until then the hotkeys are off, so the
    /// current ones can be pressed too.
    func beginCapture(_ action: HotKeyAction) {
        endCapture()
        registered = []
        capturing = action
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            MainActor.assumeIsolated { self?.capture(event) }
            return nil
        }
        // The menu closed, or another app came to the front.
        focusObserver = NotificationCenter.default.addObserver(
            forName: NSWindow.didResignKeyNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.endCapture() }
        }
    }

    func endCapture() {
        guard capturing != nil else { return }
        if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
        if let focusObserver { NotificationCenter.default.removeObserver(focusObserver) }
        keyMonitor = nil
        focusObserver = nil
        capturing = nil
        message = nil
        register()
    }

    func capture(_ event: NSEvent) {
        guard let action = capturing, !event.isARepeat else { return }
        let shortcut = Shortcut(event: event)
        if Int(event.keyCode) == kVK_Escape {
            endCapture()
        } else if shortcut.modifiers == 0, [kVK_Delete, kVK_ForwardDelete].contains(Int(event.keyCode)) {
            set(nil, for: action)
        } else if let problem = shortcut.problem {
            message = problem
        } else if let other = shortcuts.first(where: { $0.key != action && $0.value == shortcut })?.key {
            message = "\(shortcut.label) is already used for “\(other.title)”."
        } else {
            set(shortcut, for: action)
        }
    }

    private func set(_ shortcut: Shortcut?, for action: HotKeyAction) {
        shortcuts[action] = shortcut
        save()
        endCapture()
    }

    private func save() {
        defaults.set(
            Dictionary(uniqueKeysWithValues: HotKeyAction.allCases.map { action in
                (action.rawValue, shortcuts[action].map { [Int($0.keyCode), Int($0.modifiers)] } ?? [])
            }),
            forKey: "hotKeys"
        )
        if capturing == nil { register() }
    }

    private func register() {
        registered = [] // the old ones have to go first
        guard let perform else { return }
        failed = []
        for (index, action) in HotKeyAction.allCases.enumerated() {
            guard let shortcut = shortcuts[action] else { continue }
            if let hotKey = HotKey(id: UInt32(index + 1), keyCode: shortcut.keyCode, modifiers: shortcut.modifiers, action: { perform(action) }) {
                registered.append(hotKey)
            } else {
                failed.append(action)
            }
        }
    }
}
