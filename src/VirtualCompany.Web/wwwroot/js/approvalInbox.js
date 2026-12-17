export function scrollApprovalIntoView(container, itemId) {
    if (typeof container?.querySelector !== "function" || !itemId) {
        return "missing-container-or-id";
    }

    const selectedItem = container.querySelector(`#${CSS.escape(itemId)}`);
    if (!selectedItem) {
        return "item-not-found";
    }

    const containerRect = container.getBoundingClientRect();
    const itemRect = selectedItem.getBoundingClientRect();
    const isAbove = itemRect.top < containerRect.top;
    const isBelow = itemRect.bottom > containerRect.bottom;

    if (isAbove || isBelow) {
        container.scrollTop += itemRect.top - containerRect.top - (container.clientHeight - itemRect.height) / 2;
        return "scrolled";
    }

    return "already-visible";
}
