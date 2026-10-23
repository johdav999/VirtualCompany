// Real Web/API/services with explicitly controlled test transport. Never a live-email acceptance claim.
const { spawnSync } = require('child_process');
const { chromium } = require('C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');
const fs = require('fs');
const path = require('path');
const evidence = path.resolve(process.env.TESTCOMPANY_UAT_EVIDENCE || 'docs/verification/testcompany-r1/evidence/p08-browser');
fs.mkdirSync(evidence, { recursive: true });
const read = name => JSON.parse(fs.readFileSync(path.join(evidence, name), 'utf8'));
const save = (name, value) => fs.writeFileSync(path.join(evidence, name), JSON.stringify(value, null, 2));
function phase(script) {
  console.log(`Running ${script}`);
  const result = spawnSync(process.execPath, [path.join('scripts', script)], {
    env: { ...process.env, TESTCOMPANY_UAT_EVIDENCE: evidence }, encoding: 'utf8', timeout: 180000
  });
  fs.writeFileSync(path.join(evidence, `${script}.log`), (result.stdout || '') + (result.stderr || ''));
  if (result.status !== 0) throw new Error(`${script} failed: ${result.error || result.stderr || result.stdout}`);
}
(async () => {
  if (!fs.existsSync(path.join(evidence, 'p05-browser-state.json')) || !read('p05-browser-state.json').receiptAndExtractionVerified) phase('testcompany-controls-uat.cjs');
  if (!read('p05-browser-state.json').ordinaryApprovalVerified) phase('testcompany-bill-approval-uat.cjs');
  const supplier = read('p05-browser-state.json');
  if (!fs.existsSync(path.join(evidence, 'p06-browser-state.json'))) {
    save('p06-browser-state.json', { companyId: supplier.companyId, populated: true, mailboxes: true });
  }
  if (!read('p06-browser-state.json').providerAccepted) phase('testcompany-customer-invoices-uat.cjs');
  const customer = read('p06-browser-state.json');
  if (!fs.existsSync(path.join(evidence, 'p07-browser-state.json'))) {
    save('p07-browser-state.json', { source: supplier.companyId, originalPopulated: true, connections: true });
  }
  if (!read('p07-browser-state.json').originalRetained) phase('testcompany-fresh-uat.cjs');
  const fresh = read('p07-browser-state.json');
  const browser = await chromium.launch({ channel: 'chrome', headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`http://localhost:5153/settings/test-company?companyId=${supplier.companyId}`);
    await page.locator('.supplier-run').first().waitFor();
    await page.waitForTimeout(600); // Allow Blazor to replace the prerendered nodes before element captures.
    await page.waitForFunction(() => document.querySelector('.supplier-run')?.innerText.includes('Completed') &&
      document.querySelector('.invoice-run')?.innerText.includes('Completed') && document.querySelector('.fresh-operation h3')?.innerText.includes('Completed'));
    const invoiceText = await page.locator('.invoice-run').first().innerText();
    if (invoiceText.includes('TestRecord_') || !invoiceText.includes('Ledger entry')) throw new Error('Completed customer run has an untranslated accounting record');
    if (!(await page.locator('.invoice-step h3').first().innerText()).includes('Customer invoice 1')) throw new Error('Customer step exposes its storage key');
    await page.locator('.supplier-run').first().screenshot({ path: path.join(evidence, 'p08-supplier-completed.png') });
    await page.locator('.invoice-run').first().screenshot({ path: path.join(evidence, 'p08-customer-completed.png') });
    await page.locator('[data-testid=fresh-controls]').screenshot({ path: path.join(evidence, 'p08-fresh-completed.png') });
    await page.setViewportSize({ width: 390, height: 844 });
    if (await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 2)) throw new Error('Final mobile controls overflow');
    await page.locator('.invoice-run').first().screenshot({ path: path.join(evidence, 'p08-mobile-customer-completed.png') });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto('http://localhost:5153' + supplier.billReviewUrl);
    await page.locator('#bill-review-heading').waitFor();
    // The heading renders before the asynchronous review/history request finishes.
    await page.getByText('Reviewed fictional supplier PDF, matching totals and normal validation.', { exact: true }).waitFor();
    await page.goto('http://localhost:5153' + customer.invoiceUrl);
    await page.locator('.invoice-detail-panel').waitFor();
    await page.waitForTimeout(500);
    await page.locator('.invoice-detail-panel').screenshot({ path: path.join(evidence, 'p08-original-issued-invoice.png') });
    const ordinary = '04040404-0404-0404-0404-040404040404';
    await page.locator('#workspace-company').selectOption(ordinary);
    await page.waitForTimeout(700);
    await page.goto('http://localhost:5153/settings');
    await page.waitForTimeout(500);
    if (await page.locator('.test-company-badge').count()) throw new Error('Ordinary company acquired a test badge');
    await page.screenshot({ path: path.join(evidence, 'p08-ordinary-company.png') });
    if (errors.length) throw new Error('Browser errors: ' + errors.join('; '));
    save('p08-integrated-state.json', {
      companyId: supplier.companyId, freshCompanyId: fresh.target,
      supplierRunCompleted: supplier.supplierCompleted, supplierApproval: supplier.ordinaryApprovalVerified,
      customerDraftOnly: customer.drafts, customerApproval: customer.approved, customerProviderAccepted: customer.providerAccepted,
      sourceHistoryRetained: fresh.originalRetained, originalBillUrl: supplier.billReviewUrl, originalInvoiceUrl: customer.invoiceUrl,
      freshPopulationCompleted: fresh.freshCompleted, freshSelected: fresh.selectedNew, isolatedReadiness: fresh.selectedNew,
      mobile: fresh.mobile && customer.mobile, ordinaryCompanySelected: true, browserErrors: errors,
      transport: 'controlled local transport; real Web/API/business services', liveSupplierReceipt: 'not verified', liveCustomerReceipt: 'not verified'
    });
    console.log('Integrated supplier, customer, fresh-company and ordinary-company browser checks passed.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exit(1); });
