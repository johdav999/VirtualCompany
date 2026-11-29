export async function collect() {
    let id = localStorage.getItem('vc-hmrc-device');
    if (!id) { id = crypto.randomUUID(); localStorage.setItem('vc-hmrc-device', id); }
    const response = await fetch('/finance/hmrc-browser-context', { cache: 'no-store', credentials: 'same-origin' });
    if (!response.ok) throw new Error('Browser connection evidence is unavailable.');
    const connection = await response.json();
    const offset = -new Date().getTimezoneOffset();
    return { deviceId: id, userAgent: navigator.userAgent,
        timezone: `UTC${offset >= 0 ? '+' : '-'}${String(Math.floor(Math.abs(offset) / 60)).padStart(2, '0')}:${String(Math.abs(offset) % 60).padStart(2, '0')}`,
        screenWidth: screen.width, screenHeight: screen.height, scalingFactor: devicePixelRatio,
        colourDepth: screen.colorDepth, windowWidth: innerWidth, windowHeight: innerHeight,
        publicIp: connection.publicIp, publicPort: connection.publicPort, capturedUtc: connection.capturedUtc };
}
export function rememberCompany(companyId) { sessionStorage.setItem('vc-hmrc-company', companyId); }
export function callback() {
    const query = new URLSearchParams(location.search);
    const result = { companyId: sessionStorage.getItem('vc-hmrc-company'), code: query.get('code'), state: query.get('state'), error: query.get('error') };
    history.replaceState(null, '', location.pathname);
    sessionStorage.removeItem('vc-hmrc-company');
    return result;
}
