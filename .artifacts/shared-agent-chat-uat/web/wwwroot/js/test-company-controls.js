const key = (user, company, kind) => `vc:test-controls:${user}:${company ?? 'new'}:${kind}`;
export function read(user, company, kind) { return JSON.parse(sessionStorage.getItem(key(user, company, kind)) || 'null'); }
export function save(user, company, kind, value) { sessionStorage.setItem(key(user, company, kind), JSON.stringify(value)); }
export function clear(user, company, kind) { sessionStorage.removeItem(key(user, company, kind)); }
export function clearScope(user, company) {
    const prefix = key(user, company, '');
    for (const stored of Object.keys(sessionStorage))
        if (stored.startsWith(prefix)) sessionStorage.removeItem(stored);
}
export function download(base64, fileName) {
    const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
    const url = URL.createObjectURL(new Blob([bytes], {type: 'application/pdf'}));
    const anchor = document.createElement('a'); anchor.href = url; anchor.download = fileName;
    anchor.click(); setTimeout(() => URL.revokeObjectURL(url), 10000);
}
