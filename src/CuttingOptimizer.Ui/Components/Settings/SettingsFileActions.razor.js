export function downloadBytes(fileName, contentType, bytes) {
    const payload = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const blob = new Blob([payload], { type: contentType });
    const objectUrl = URL.createObjectURL(blob);
    const link = document.createElement("a");

    link.href = objectUrl;
    link.download = fileName;
    link.rel = "noopener";
    link.style.display = "none";
    document.body.appendChild(link);

    try {
        link.click();
    } finally {
        link.remove();
        window.setTimeout(() => {
            URL.revokeObjectURL(objectUrl);
        }, 1000);
    }
}

export function restoreFocusIfLost(elementId) {
    const active = document.activeElement;
    if (!active || active === document.body) {
        document.getElementById(elementId)?.focus({ preventScroll: true });
    }
}
