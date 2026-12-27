export function restoreFocusIfLost(elementId) {
    const active = document.activeElement;
    if (!active || active === document.body) {
        const target = document.getElementById(elementId);
        if (target && !target.disabled) {
            target.focus({ preventScroll: true });
        }
    }
}
