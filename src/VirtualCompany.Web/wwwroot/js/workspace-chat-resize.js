const widthProperty = "--workspace-chat-width";
const storageKey = "virtualCompany.sharedAgentChat.desktopWidth";
const keyboardStep = 24;

export function initialize(shell) {
    const handle = shell.querySelector(".workspace-chat-resizer");
    const listeners = new AbortController();
    const options = { signal: listeners.signal };
    let drag;

    function limits() {
        const style = getComputedStyle(shell);
        return { min: Math.round(parseFloat(style.minWidth)), max: Math.round(parseFloat(style.maxWidth)) };
    }

    function updateAccessibility() {
        if (!handle.getClientRects().length) return;
        const { min, max } = limits();
        handle.setAttribute("aria-valuemin", min);
        handle.setAttribute("aria-valuemax", max);
        handle.setAttribute("aria-valuenow", Math.round(shell.getBoundingClientRect().width));
    }

    function applyWidth(requestedWidth) {
        const { min, max } = limits();
        const width = Math.min(max, Math.max(min, Math.round(requestedWidth)));
        shell.style.setProperty(widthProperty, `${width}px`);
        return width;
    }

    function rememberWidth(width) {
        try { localStorage.setItem(storageKey, String(width)); } catch { }
    }

    try {
        const savedWidth = Number(localStorage.getItem(storageKey));
        if (Number.isFinite(savedWidth) && savedWidth > 0) {
            shell.style.setProperty(widthProperty, `${savedWidth}px`);
        }
    } catch { }

    handle.addEventListener("pointerdown", event => {
        if (event.button !== 0 || drag) return;
        event.preventDefault();
        handle.focus({ preventScroll: true });
        handle.setPointerCapture(event.pointerId);
        handle.classList.add("is-resizing");
        drag = {
            pointerId: event.pointerId,
            startX: event.clientX,
            startWidth: shell.getBoundingClientRect().width
        };
    }, options);

    handle.addEventListener("pointermove", event => {
        if (event.pointerId !== drag?.pointerId || !handle.getClientRects().length) return;
        const offset = event.clientX - drag.startX;
        if (offset === 0 && drag.width === undefined) return;
        drag.width = applyWidth(drag.startWidth + offset);
    }, options);

    // Pointer capture is released after pointerup and pointercancel, including outside the handle.
    handle.addEventListener("lostpointercapture", event => {
        if (event.pointerId !== drag?.pointerId) return;
        handle.classList.remove("is-resizing");
        if (drag.width !== undefined) rememberWidth(drag.width);
        drag = undefined;
    }, options);

    handle.addEventListener("keydown", event => {
        const currentWidth = shell.getBoundingClientRect().width;
        let requestedWidth;
        switch (event.key) {
            case "ArrowLeft": requestedWidth = currentWidth - keyboardStep; break;
            case "ArrowRight": requestedWidth = currentWidth + keyboardStep; break;
            case "Home": requestedWidth = limits().min; break;
            case "End": requestedWidth = limits().max; break;
            default: return;
        }
        event.preventDefault();
        rememberWidth(applyWidth(requestedWidth));
    }, options);

    const observer = new ResizeObserver(updateAccessibility);
    observer.observe(shell);
    window.addEventListener("resize", updateAccessibility, options);
    updateAccessibility();

    return {
        dispose() {
            listeners.abort();
            observer.disconnect();
        }
    };
}
