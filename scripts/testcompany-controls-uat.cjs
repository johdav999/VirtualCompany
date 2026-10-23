const {chromium} = require('C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');
const fs = require('fs'); const path = require('path');
(async () => {
 const browser = await chromium.launch({headless:true,channel:'chrome'}); const context = await browser.newContext({viewport:{width:1440,height:1000}});
 const page = await context.newPage(); const evidence = path.resolve(process.env.TESTCOMPANY_UAT_EVIDENCE || 'docs/verification/testcompany-r1/evidence');
 const statePath = path.join(evidence,'p05-browser-state.json'); let state = fs.existsSync(statePath) ? JSON.parse(fs.readFileSync(statePath,'utf8')) : {};
 const capture = async name => page.screenshot({path:path.join(evidence,name),fullPage:true});
 const refresh = async () => { await page.locator('.vc-page-header button').click(); await page.waitForTimeout(200); await page.waitForFunction(() => !document.querySelector('.vc-page-header button')?.disabled && !!document.querySelector('#test-recipients')); await page.locator('#supplier-sender').waitFor(); };
 if (!state.companyId) {
  await page.goto('http://localhost:5153/test-companies/new'); await page.locator('#test-name').fill('Fictional supplier UAT');
  await page.locator('.test-create input[type=checkbox]').check(); await page.getByRole('button',{name:'Create and select',exact:true}).click();
  await page.waitForURL('**/settings/test-company?companyId=*'); state.companyId = new URL(page.url()).searchParams.get('companyId'); fs.writeFileSync(statePath,JSON.stringify(state,null,2));
 } else await page.goto(`http://localhost:5153/settings/test-company?companyId=${state.companyId}`);
 await page.locator('#test-recipients').waitFor(); await capture('p04-created-controls.png');
 if (!(await page.locator('.test-runs table').count())) {
  await page.request.post('http://localhost:5224/_uat/fail-storage');
  await page.locator('#test-start').fill('2026-01-01'); await page.locator('#test-end').fill('2026-01-31');
  await page.getByRole('button',{name:'Populate company',exact:true}).click();
  await page.locator('.test-runs tbody tr').first().waitFor();
 }
 for(let i=0;i<65;i++) {
  await refresh(); const status = await page.locator('.test-runs tbody tr .test-state').first().innerText();
  if(status === 'Retry scheduled' && !state.retryCaptured) {await capture('p04-population-retry.png');state.retryCaptured=true;}
  if(status === 'Completed') {state.populationVerified=true;break;}
  await page.waitForTimeout(1000);
 }
 if(!state.populationVerified) throw Error('Population did not complete within bounded browser observation.');
 await capture('p04-population-completed.png');
 if(!state.mailboxes) { const response = await page.request.post(`http://localhost:5224/_uat/supplier-mailboxes?companyId=${state.companyId}`); if(!response.ok())throw Error('Controlled mailbox fixture failed');state.mailboxes=true;fs.writeFileSync(statePath,JSON.stringify(state,null,2)); }
 await refresh(); await page.locator('.test-policy form input[type=checkbox]').first().check(); await page.locator('#test-recipients').fill('receiver@example.invalid');
 await page.locator('.test-policy label').filter({hasText:'sender@example.invalid'}).locator('input').check(); await page.getByRole('button',{name:'Save permissions',exact:true}).click();
 await page.getByText('Permissions saved.',{exact:false}).waitFor();
 const supplier = page.locator('[data-testid=supplier-controls]');
 await page.waitForFunction(() => !document.querySelector('[data-testid=supplier-controls] form button[type=submit]')?.disabled);
 await supplier.locator('#supplier-sender').selectOption({label:'sender@example.invalid'}); await supplier.locator('#supplier-receiver').selectOption({label:'receiver@example.invalid'});
 if(!state.supplierRequested || !(await supplier.locator('.supplier-run').count())) { await supplier.locator('form button[type=submit]').click(); await supplier.locator('.supplier-run').first().waitFor(); state.supplierRequested=true;fs.writeFileSync(statePath,JSON.stringify(state,null,2)); }
 for(let i=0;i<25;i++) {await refresh(); if((await supplier.innerText()).includes('Awaiting an authorised decision') || (await supplier.locator('.supplier-run').first().innerText()).includes('Completed')) {state.receiptAndExtractionVerified=true;break;} await page.waitForTimeout(1000);}
 if(!state.receiptAndExtractionVerified) throw Error('Supplier receipt/extraction did not reach ordinary review.');
 await supplier.scrollIntoViewIfNeeded(); await capture('p05-supplier-awaiting-review.png');
 const [download] = await Promise.all([page.waitForEvent('download'),supplier.getByRole('button',{name:'Download retained PDF',exact:true}).first().click()]);
 await download.saveAs(path.join(evidence,'p05-representative-supplier.pdf'));
 const link = supplier.locator('a[href*="/finance/bill-inbox/"]').first(); state.billReviewUrl=await link.getAttribute('href');
 await link.click(); await page.waitForURL('**/finance/bill-inbox/*'); await page.locator('#bill-review-heading').waitFor(); await capture('p05-ordinary-bill-review.png');
 console.log('Review screen:',(await page.locator('main').innerText()).slice(-5000));
 fs.writeFileSync(statePath,JSON.stringify({...state,transport:'controlled local transport; no live email evidence'},null,2));
 await browser.close();
})().catch(e=>{console.error(e);process.exit(1)});
