export function rememberCompany(providerKey, companyId) {
    sessionStorage.setItem('vc-finance-company-' + providerKey, companyId);
}

export function takeCallback(providerKey) {
    const companyKey = 'vc-finance-company-' + providerKey;
    const query = new URLSearchParams(location.search);
    const companyId = sessionStorage.getItem(companyKey);
    sessionStorage.removeItem(companyKey);
    history.replaceState(null, '', location.pathname);
    return { companyId, code: query.get('code'), state: query.get('state'), error: query.get('error') };
}
