const endpoint = "http://127.0.0.1:52739/preview";

export class WindowsLivePreview {
    constructor(image, changed) {
        this.image = image;
        this.changed = changed;
    }

    get connected() { return Boolean(this.request); }
    get live() { return Boolean(this.imageUrl); }

    show(code) {
        if (!this.image) return;
        this.request = new AbortController();
        this.status = "WindowsPreviewConnecting";
        this.changed();
        void this.poll(code, this.request.signal);
    }

    hide(status = null) {
        this.request?.abort();
        this.request = null;
        clearTimeout(this.timer);
        this.clearImage();
        this.status = status;
        this.changed();
    }

    clearImage() {
        this.image?.removeAttribute("src");
        if (this.imageUrl) URL.revokeObjectURL(this.imageUrl);
        this.imageUrl = null;
    }

    async poll(code, signal) {
        let next = 250;
        if (!document.hidden) {
            try {
                const response = await fetch(endpoint, {
                    headers: { Authorization: `Bearer ${code}` },
                    cache: "no-store", credentials: "omit", redirect: "error", targetAddressSpace: "loopback",
                    signal: AbortSignal.any([signal, AbortSignal.timeout(6000)])
                });
                if (signal.aborted) return;
                if (response.status === 204) {
                    this.clearImage();
                    if (this.status !== "WindowsPreviewWaiting") {
                        this.status = "WindowsPreviewWaiting";
                        this.changed();
                    }
                    next = 600;
                } else if (response.status === 401) {
                    this.hide("WindowsPreviewUnauthorized");
                    return;
                } else if (response.ok && response.headers.get("Content-Type") === "image/jpeg") {
                    const frame = await response.blob();
                    if (signal.aborted) return;
                    if (frame.size > 256 * 1024) throw new Error("Preview frame exceeded the expected size");
                    if (this.imageUrl) URL.revokeObjectURL(this.imageUrl);
                    this.imageUrl = URL.createObjectURL(frame);
                    this.image.src = this.imageUrl;
                    if (this.status !== "LiveWindowsPicture") {
                        this.status = "LiveWindowsPicture";
                        this.changed();
                    }
                } else {
                    throw new Error("Windows preview endpoint is unavailable");
                }
            } catch {
                if (!signal.aborted) this.hide("WindowsPreviewUnavailable");
                return;
            }
        }
        if (!signal.aborted) this.timer = setTimeout(() => this.poll(code, signal), next);
    }
}
