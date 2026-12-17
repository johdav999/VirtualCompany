(() => {
    const storageKey = "virtualCompany.companyContextTrace";
    const guid = value => /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(value ?? "") ? value : null;
    let lastSnapshot;
    let framePending = false;

    function record(event) {
        const shell = document.querySelector("[data-company-context-scope]");
        const picker = shell?.querySelector("#workspace-company");
        const chat = shell?.querySelector(".nav-chat-toggle--menu");
        const snapshot = {
            scope: guid(shell?.dataset.companyContextScope),
            urlCompany: guid(new URLSearchParams(location.search).get("companyId")),
            pickerCompany: guid(picker?.value),
            pickerDisabled: picker?.disabled ?? null,
            chatCompany: guid(shell?.dataset.chatCompany),
            chatOpen: chat?.getAttribute("aria-expanded") === "true",
            reconnecting: document.getElementById("components-reconnect-modal")?.classList.contains("components-reconnect-show") ?? false
        };
        const serialized = JSON.stringify(snapshot);
        if (event === "render" && serialized === lastSnapshot) return;
        lastSnapshot = serialized;
        const entry = { utc: new Date().toISOString(), event, ...snapshot };
        console.info("[Company context]", entry);

        try {
            const history = JSON.parse(sessionStorage.getItem(storageKey) ?? "[]");
            history.push(entry);
            sessionStorage.setItem(storageKey, JSON.stringify(history.slice(-120)));
        } catch {
            // Console diagnostics are still available if storage is disabled.
        }
    }

    document.addEventListener("change", event => {
        if (event.target.id === "workspace-company") record("picker change");
    }, true);
    document.addEventListener("click", event => {
        if (event.target instanceof Element && event.target.closest(".nav-chat-toggle, [data-chat-close]")) {
            record("chat click");
        }
    }, true);
    addEventListener("pageshow", () => record("page shown"));
    addEventListener("popstate", () => record("history navigation"));
    new MutationObserver(() => {
        if (framePending) return;
        framePending = true;
        requestAnimationFrame(() => {
            framePending = false;
            record("render");
        });
    }).observe(document.body, {
        childList: true,
        subtree: true,
        attributes: true,
        attributeFilter: ["data-company-context-scope", "data-chat-company", "aria-expanded", "disabled", "class", "selected"]
    });

    record("initial page");
})();
