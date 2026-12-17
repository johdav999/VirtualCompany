window.virtualCompanyShell = (() => {
    let escapeHandler = null;

    document.addEventListener("click", event => {
        const accountMenu = document.querySelector("[data-account-menu][open]");
        if (accountMenu && !accountMenu.contains(event.target)) {
            accountMenu.open = false;
        }
    });

    document.addEventListener("keydown", event => {
        const accountMenu = document.querySelector("[data-account-menu][open]");
        if (event.key === "Escape" && accountMenu?.contains(document.activeElement)) {
            accountMenu.open = false;
            accountMenu.querySelector("summary")?.focus();
        }
    });

    function setDrawerState(open, toggleButton, drawer) {
        document.body.classList.toggle("vc-nav-open", open);

        if (escapeHandler) {
            document.removeEventListener("keydown", escapeHandler);
            escapeHandler = null;
        }

        if (open) {
            escapeHandler = (event) => {
                if (event.key === "Escape") {
                    toggleButton?.click();
                }
            };
            document.addEventListener("keydown", escapeHandler);
            window.requestAnimationFrame(() => {
                drawer?.querySelector("a, button")?.focus();
            });
            return;
        }

        toggleButton?.focus();
    }

    return { setDrawerState };
})();
