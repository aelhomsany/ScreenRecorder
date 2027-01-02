import Foundation
import ServiceManagement

/// "Open at Login", via macOS's own login items (System Settings → General → Login Items).
@MainActor
final class LoginItem: ObservableObject {
    @Published private(set) var isEnabled = false
    @Published private(set) var needsApproval = false
    @Published private(set) var errorMessage: String?

    private let service = SMAppService.mainApp

    /// Only the copy in Applications opens at login reliably: a build folder can be deleted or sit
    /// on a drive that isn't connected yet when you log in.
    static var isInstalled: Bool {
        Bundle.main.bundleURL.path.hasPrefix("/Applications/")
    }

    init() {
        // On by default, once: the first time the installed app runs. After that it's the user's choice.
        let defaults = UserDefaults.standard
        if Self.isInstalled, !defaults.bool(forKey: "loginItemDefaultApplied") {
            defaults.set(true, forKey: "loginItemDefaultApplied")
            if service.status == .notRegistered { try? service.register() }
        }
        refresh()
    }

    func refresh() {
        isEnabled = service.status == .enabled
        needsApproval = service.status == .requiresApproval
    }

    func setEnabled(_ enabled: Bool) {
        errorMessage = nil
        do {
            if enabled { try service.register() } else { try service.unregister() }
        } catch {
            errorMessage = error.localizedDescription
        }
        refresh()
    }

    func openSettings() {
        SMAppService.openSystemSettingsLoginItems()
    }
}
