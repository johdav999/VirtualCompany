const desktop = window.matchMedia("(min-width: 1080px)");
const preferenceKey = "virtualCompany.sharedAgentChat.open";
const focusable = 'button:not([disabled]), [href], select:not([disabled]), textarea:not([disabled]), [tabindex="0"]';

export function initialOpen() {
    try {
        const value = sessionStorage.getItem(preferenceKey);
        if (value !== null) return value === "true";
    } catch { }
    return desktop.matches;
}

export function rememberOpen(open) {
    try { sessionStorage.setItem(preferenceKey, String(open)); } catch { }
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
