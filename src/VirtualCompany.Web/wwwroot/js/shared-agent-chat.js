const desktop = window.matchMedia("(min-width: 1080px)");
const mobilePreferenceKey = "virtualCompany.sharedAgentChat.mobileOpen";
const autoOpenPagesKey = "virtualCompany.sharedAgentChat.autoOpenPages";
const focusable = 'button:not([disabled]), [href], select:not([disabled]), input:not([disabled]), textarea:not([disabled]), [tabindex="0"]';

export function readAutoOpenPages(userId) {
    try { return localStorage.getItem(`${autoOpenPagesKey}.${userId}`) !== "false"; }
    catch { return true; }
}

export function rememberAutoOpenPages(userId, enabled) {
    try { localStorage.setItem(`${autoOpenPagesKey}.${userId}`, String(enabled)); } catch { }
}

export function isVisiblePage() {
    return document.visibilityState === "visible";
}

export function initialOpen() {
    if (desktop.matches) return true;

    try {
        return sessionStorage.getItem(mobilePreferenceKey) === "true";
    } catch {
        return false;
    }
}

export function rememberOpen(open) {
    if (desktop.matches) return;

    try { sessionStorage.setItem(mobilePreferenceKey, String(open)); } catch { }
}

export function focusToggle(shell, open) {
    const panel = shell.querySelector("#vc-agent-chat");
    if (open && panel && !desktop.matches) {
        panel.setAttribute("role", "dialog");
        panel.setAttribute("aria-modal", "true");
    } else if (panel) {
        panel.removeAttribute("role");
        panel.removeAttribute("aria-modal");
    }
    const selector = open ? "[data-chat-close]" : ".nav-chat-toggle";
    Array.from(shell.querySelectorAll(selector))
        .find(element => element.getClientRects().length)?.focus({ preventScroll: true });
}

export function setupPanel(panel) {
    panel.addEventListener("keydown", event => {
        if (desktop.matches || event.key !== "Tab") return;
        const elements = Array.from(panel.querySelectorAll(focusable))
            .filter(element => element.getClientRects().length);
        if (!elements.length) return;
        if (event.shiftKey && document.activeElement === elements[0]) {
            event.preventDefault();
            elements.at(-1).focus();
        } else if (!event.shiftKey && document.activeElement === elements.at(-1)) {
            event.preventDefault();
            elements[0].focus();
        }
    });
}

export function isNearEnd(element) {
    return element.scrollHeight - element.clientHeight - element.scrollTop < 48;
}

export function scrollHeight(element) {
    return element.scrollHeight;
}

export function restoreScroll(element, end, oldHeight) {
    if (end) {
        element.scrollTop = element.scrollHeight;
    } else if (oldHeight !== null) {
        element.scrollTop += element.scrollHeight - oldHeight;
    }
}
