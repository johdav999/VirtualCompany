// Remove the receipt fragment before the Blazor circuit sees its navigation URI.
(() => {
    if (location.pathname.toLowerCase().replace(/\/$/, "") !== "/help/case") return;
    let token = location.hash.slice(1);
    if (token) {
        history.replaceState(history.state, "", location.pathname + location.search);
        if (!/^[a-zA-Z0-9_-]{20,1024}$/.test(token)) token = "";
        try {
            if (token) sessionStorage.setItem("support.customer.access", token);
            else sessionStorage.removeItem("support.customer.access");
        } catch { /* Memory still supports the current view. */ }
    } else {
        try { token = sessionStorage.getItem("support.customer.access") || ""; } catch { }
    }
    window.supportCustomerAccess = () => token;
    window.addEventListener("hashchange", event => {
        if (location.pathname.toLowerCase().replace(/\/$/, "") === "/help/case" && location.hash) {
            event.stopImmediatePropagation();
            // A second receipt may be opened in an already active tab.
            location.reload();
        }
    });
})();
