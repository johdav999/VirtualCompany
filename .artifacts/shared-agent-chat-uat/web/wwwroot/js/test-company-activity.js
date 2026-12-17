import { read, save, clear } from './test-company-controls.js';

// Each component owns a separate interop handle. Disposing another controls
// component must not invalidate this component's recovery store.
export function createStore() {
    return { read, save, clear };
}
