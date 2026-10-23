const {chromium}=require('C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');
const fs=require('fs'),path=require('path'),assert=require('assert/strict');
const evidence=path.resolve(process.env.TESTCOMPANY_UAT_EVIDENCE||'docs/verification/testcompany-r2/evidence/p10');
fs.mkdirSync(evidence,{recursive:true});
const file=path.join(evidence,'browser-state.json'),state=fs.existsSync(file)?JSON.parse(fs.readFileSync(file)):{scenarios:{}},api='http://localhost:5260',web='http://localhost:5259';
const save=()=>fs.writeFileSync(file,JSON.stringify(state,null,2));const headers={'X-Dev-Auth-Subject':'p04-owner','X-Dev-Auth-Email':'p04-owner@example.invalid','X-Company-Id':state.company};
let browser;
(async()=>{
 browser=await chromium.launch({channel:'chrome',headless:true});const context=await browser.newContext({viewport:{width:1440,height:1000}}),p=await context.newPage();
 p.on('pageerror',e=>fs.appendFileSync(path.join(evidence,'p10-browser-errors.log'),e.stack+'\n'));
 const settings=()=>p.goto(`${web}/settings/test-company?companyId=${state.company}`),finance=()=>p.goto(`${web}/settings/test-company/finance?companyId=${state.company}`);
 const get=async suffix=>{const r=await context.request.get(api+suffix,{headers});assert(r.ok(),await r.text());return r.json();};
 const test=suffix=>get(`/api/test-companies/${state.company}/${suffix}`);
 const readExecution=async()=>{const r=await context.request.get(`${api}/internal/companies/${state.company}/finance/payment-executions/batch/${state.financePrepared.batchId}`,{headers});if(r.status()===404)return null;assert(r.ok(),await r.text());return r.json();};
 const poll=async(read,accept,label)=>{for(let i=0;i<90;i++){const v=await read();if(accept(v))return v;await p.waitForTimeout(500);}throw Error('Timed out: '+label);};
 const panel=id=>p.locator(`[data-testid=${id}]`);
 const ready=async id=>{await panel(id).locator('fieldset').first().waitFor();await poll(()=>panel(id).locator('fieldset').first().isDisabled(),v=>!v,'interactive '+id);};
 const refresh=async id=>{await panel(id).locator('header button').click();await ready(id);};
 const capture=async(id,name)=>{await panel(id).evaluate(x=>window.scrollTo({top:window.scrollY+x.getBoundingClientRect().top-75,behavior:'instant'}));await p.waitForTimeout(250);await p.screenshot({path:path.join(evidence,name)});};
 const language=async culture=>{await p.goto(`${web}/settings/profile`);await p.locator('#ui-culture').waitFor();await p.waitForTimeout(700);if(await p.locator('#ui-culture').inputValue()!==culture){await p.locator('#ui-culture').selectOption(culture);await p.locator('.user-preferences-form button[type=submit]').click();await p.waitForTimeout(1000);}};
 await language('en-GB');
 if(process.env.TESTCOMPANY_P10_FINALIZE==='1'){
  for(const key of ['paymentSettled','financeRecovery','financeRevocation','financeRefusalRecovery','financeForeign','foreignBindingRefused'])assert.equal(state[key],true,key);
  const execution=await readExecution(),customers=await test('customer-scenarios');assert.equal(execution.status,'settled');
  for(const id of Object.values(state.customerScenarios))assert.equal(customers.find(x=>x.id===id)?.status,'completed');
  await finance();await p.waitForTimeout(3000);for(const id of ['finance-test-setup','finance-test-execution','customer-scenarios'])await ready(id);
  await capture('finance-test-setup','p10-desktop-setup.png');await capture('finance-test-execution','p10-settled.png');
  await p.setViewportSize({width:390,height:844});await capture('finance-test-setup','p10-mobile-setup.png');assert(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
  await language('sv-SE');await finance();await p.waitForTimeout(3000);for(const id of ['finance-test-setup','customer-scenarios'])await ready(id);
  assert((await panel('finance-test-setup').innerText()).includes('Simulerad'));await capture('customer-scenarios','p10-mobile-swedish.png');assert(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
  fs.writeFileSync(path.join(evidence,'acceptance-state.json'),JSON.stringify({company:state.company,execution,customers,mode:state.financeMode},null,2));state.artifactsFinalized=true;save();
  await browser.close();console.log('P10 retained native results and hydrated desktop/mobile captures verified');return;
 }
 if(!state.company){
  await p.goto(`${web}/test-companies/new`);await p.locator('#test-name').fill('P10 Finance practice');await p.locator('.test-create input[type=checkbox]').check();await p.locator('.test-create button[type=submit]').click();await p.waitForURL('**/settings/test-company?companyId=*');state.company=new URL(p.url()).searchParams.get('companyId');headers['X-Company-Id']=state.company;save();
 }
 if(!state.populated){await settings();await p.locator('#test-template option').nth(1).waitFor({state:'attached'});await p.waitForTimeout(700);await p.locator('#test-template').selectOption('fictional-workshop/1');await p.locator('#test-start').fill('2026-10-01');await p.locator('#test-end').fill('2026-10-14');await p.locator('.test-populate button[type=submit]').click();await poll(()=>test('runs'),r=>r.some(x=>x.status==='completed'),'population');state.populated=true;save();}
 if(!state.mailboxes){const r=await context.request.post(`${api}/_uat/supplier-mailboxes?companyId=${state.company}`);assert(r.ok());state.mailboxes=true;save();}
 if(!state.permissions){await settings();await p.locator('#test-recipients').waitFor();await p.waitForTimeout(700);await p.locator('.test-policy form input[type=checkbox]').first().check();await p.locator('#test-recipients').fill('receiver@example.invalid');await p.locator('.test-policy label').filter({hasText:'sender@example.invalid'}).locator('input').check();await p.getByRole('button',{name:'Save permissions',exact:true}).click();await p.getByText('Permissions saved.',{exact:false}).waitFor();state.permissions=true;save();}
 if(!state.originalBill){
  await settings();await ready('supplier-controls');
  if(!state.supplierRun){await p.locator('#supplier-sender').selectOption({label:'sender@example.invalid'});await p.locator('#supplier-receiver').selectOption({label:'receiver@example.invalid'});await p.locator('#supplier-net').fill('1000');await p.locator('#supplier-reference').fill('PO-P10-NORMAL');await panel('supplier-controls').locator('button[type=submit]').click();const runs=await poll(()=>test('supplier-scenarios'),r=>r.length>0,'supplier input');state.supplierRun=runs[0].run.id;save();}
  const outcome=await poll(()=>test(`supplier-scenarios/${state.supplierRun}`),r=>r.run.steps.some(x=>x.records.some(y=>y.recordType==='detected_bill')),'ordinary supplier intake');const detected=outcome.run.steps.flatMap(s=>s.records).find(r=>r.recordType==='detected_bill').recordId;
  if(outcome.run.status!=='completed'){
   await p.goto(`${web}/finance/bill-inbox/${detected}?companyId=${state.company}&financeSource=operational`);await p.locator('#bill-action-rationale').waitFor();await p.waitForTimeout(700);await p.locator('#bill-action-rationale').fill('Reviewed retained fictional P10 supplier invoice before native approval.');await p.screenshot({path:path.join(evidence,'p10-supplier-invoice-approval.png')});await p.getByRole('button',{name:'Approve invoice',exact:true}).click();await p.waitForTimeout(700);await settings();await ready('supplier-controls');await panel('supplier-controls').getByRole('button',{name:'Observe again',exact:true}).click();
  }
  const approved=await poll(()=>test(`supplier-scenarios/${state.supplierRun}`),r=>r.run.status==='completed','ordinary supplier approval');state.originalBill=approved.run.steps.flatMap(x=>x.records).find(x=>x.recordType==='finance_bill').recordId;save();
 }
 if(!state.financePrepared){let r=await context.request.post(`${api}/_uat/customer-accounting?companyId=${state.company}`);assert(r.ok(),await r.text());r=await context.request.post(`${api}/_uat/p10-fixtures?companyId=${state.company}&billId=${state.originalBill}`);assert(r.ok(),await r.text());state.financePrepared=await r.json();save();}
 await settings();await p.locator('#test-recipients').waitFor();await p.waitForTimeout(700);
 if(!state.financeEmailPolicy){await p.locator('.test-policy label').filter({hasText:'receiver@example.invalid'}).locator('input').check();await p.getByRole('button',{name:'Save permissions',exact:true}).click();await p.getByText('Permissions saved.',{exact:false}).waitFor();state.financeEmailPolicy=true;save();}
 if(!state.nativeInvoiceRun){
  await panel('customer-invoice-controls').locator('header button').click();await ready('customer-invoice-controls');
  const invoiceSetup=await test('customer-invoices/setup');assert(invoiceSetup.TaxRules||invoiceSetup.taxRules);
  await p.locator('#test-invoice-customer').selectOption(invoiceSetup.customers[0].id);await p.locator('#test-invoice-count').fill('2');await p.locator('#test-invoice-mode').selectOption('delivery');
  await p.locator('#test-invoice-tax').selectOption('se_domestic_sales_25');await p.locator('#test-invoice-classification').fill('standard_goods_or_services');await p.locator('#test-invoice-evidence').fill('operator_classified_domestic_standard_25');
  await p.locator('#test-invoice-date').fill('2026-10-01');await p.locator('#test-invoice-due').fill('2026-10-02');
  await p.locator('#test-invoice-recipient').selectOption('receiver@example.invalid');await p.locator('#test-invoice-sender').selectOption(invoiceSetup.senders[0].id);await p.locator('#test-invoice-series').selectOption(invoiceSetup.series[0].id);await p.locator('#test-invoice-period').selectOption(invoiceSetup.periods[0].id);await p.locator('#test-invoice-voucher').selectOption('TEST');
  await panel('customer-invoice-controls').getByRole('button',{name:'Create customer invoices',exact:true}).click();
  const runs=await poll(()=>test('customer-invoices'),r=>r.length>0,'native invoice run');state.nativeInvoiceRun=runs[0].id;save();
 }
 const native=async()=>(await test('customer-invoices')).find(x=>x.id===state.nativeInvoiceRun);
 for(let i=0;i<2;i++){
  const run=await poll(native,r=>r.steps[i]?.records.some(x=>x.recordType==='approval_request'),'native approval '+i);
  const approval=run.steps[i].records.find(x=>x.recordType==='approval_request').recordId;
  const record=await get(`/api/companies/${state.company}/approvals/${approval}`);
  if(record.status==='pending'){
   await p.goto(`${web}/approvals?companyId=${state.company}&approvalId=${approval}`);await p.locator('#decision-review-note').waitFor();await p.waitForTimeout(700);await p.locator('#decision-review-note').fill('Reviewed fictional native invoice amount, tax evidence and controlled delivery.');await p.screenshot({path:path.join(evidence,`p10-native-approval-${i}.png`)});await p.getByRole('button',{name:'Approve',exact:true}).click();await poll(()=>get(`/api/companies/${state.company}/approvals/${approval}`),r=>r.status==='approved','approve native '+i);
  }
  if(!(await native()).steps[i].records.some(x=>x.recordType==='finance_invoice')){await settings();await panel('customer-invoice-controls').locator('.invoice-run').filter({hasText:state.nativeInvoiceRun}).getByRole('button',{name:'Resume original run',exact:true}).click();}
  await poll(native,r=>r.steps[i].records.some(x=>x.recordType==='finance_invoice'),'native issue '+i);
 }
 const issued=(await native()).steps.map(s=>s.records.find(r=>r.recordType==='finance_invoice').recordId);state.nativeInvoices=issued;save();
 await finance();await ready('finance-test-setup');assert((await panel('finance-test-setup').innerText()).includes('Unavailable'));
 state.bankBindings=state.bankBindings||{};
 for(const [key,account] of Object.entries({receipt:state.financePrepared.receiptAccount,payment:state.financePrepared.paymentAccount,revoke:state.financePrepared.revokeAccount})){
  if(state.bankBindings[key])continue;await p.locator('#test-bank-account').selectOption(account);await panel('finance-test-setup').locator('form').first().locator('button[type=submit]').click();
  const b=await poll(()=>test('simulated-bank'),s=>s.bindings.some(x=>x.accountId===account),'configure '+key);state.bankBindings[key]=b.bindings.find(x=>x.accountId===account).id;save();
 }
 await capture('finance-test-setup','p10-desktop-setup.png');await refresh('customer-scenarios');
 state.customerScenarios=state.customerScenarios||{};
 for(const scenario of ['customer_partial_receipt','customer_full_receipt','customer_overdue']){
  if(!state.customerScenarios[scenario]){
   await p.locator('#customer-scenario').selectOption(scenario);await p.locator('#scenario-invoice').selectOption(scenario==='customer_overdue'?issued[1]:issued[0]);
   if(scenario!=='customer_overdue'){await p.locator('#scenario-binding').selectOption(state.bankBindings.receipt);if(scenario==='customer_partial_receipt')await p.locator('#scenario-amount').fill('100');}
   await panel('customer-scenarios').locator('button[type=submit]').click();
   const r=await poll(()=>test('customer-scenarios'),r=>r.some(x=>x.parameters.scenario===scenario),'start '+scenario);state.customerScenarios[scenario]=r.find(x=>x.parameters.scenario===scenario).id;save();
  }
  const r=await poll(()=>test('customer-scenarios'),r=>r.some(x=>x.id===state.customerScenarios[scenario]&&x.status==='completed'),'complete '+scenario);const result=r.find(x=>x.id===state.customerScenarios[scenario]);
  if(scenario==='customer_partial_receipt'){const fullDone=r.some(x=>x.parameters.scenario==='customer_full_receipt'&&x.status==='completed');assert.equal(result.remainingBalance,fullDone?0:1150);assert.equal(result.settlementStatus,fullDone?'paid':'partially_paid');}
  if(scenario==='customer_full_receipt'){assert.equal(result.remainingBalance,0);assert.equal(result.settlementStatus,'paid');}
  if(scenario==='customer_overdue'){assert.equal(result.remainingBalance,1250);assert(result.steps.some(x=>x.decision==='follow_up_prepared'));}
  await refresh('customer-scenarios');await capture('customer-scenarios',`p10-${scenario}.png`);
 }
 await refresh('finance-test-execution');await p.locator('#feed-binding').selectOption(state.bankBindings.payment);await p.locator('#test-payment-batch').selectOption(state.financePrepared.batchId);await p.waitForTimeout(500);
 if(!state.unapprovedRefused){await panel('finance-test-execution').getByRole('button',{name:'Request execution',exact:true}).click();await panel('finance-test-execution').getByRole('alert').waitFor();const absent=await context.request.get(`${api}/internal/companies/${state.company}/finance/payment-executions/batch/${state.financePrepared.batchId}`,{headers});assert.equal(absent.status(),404);state.unapprovedRefused=true;save();}
 const member=await browser.newContext();const approvalPage=await member.newPage();
 await approvalPage.goto(`http://localhost:5261/finance/payments/batches/${state.financePrepared.batchId}?companyId=${state.company}&financeSource=operational`);
 if(!state.batchApproved){await approvalPage.getByRole('button',{name:'Approve',exact:true}).waitFor();await approvalPage.waitForTimeout(700);await approvalPage.screenshot({path:path.join(evidence,'p10-payment-approval.png')});await approvalPage.getByRole('button',{name:'Approve',exact:true}).click();await poll(()=>get(`/internal/companies/${state.company}/finance/payment-batches/${state.financePrepared.batchId}`),r=>r.summary.status==='approved','independent batch approval');state.batchApproved=true;save();}
 await refresh('finance-test-execution');if(!(await readExecution()))await panel('finance-test-execution').getByRole('button',{name:'Request execution',exact:true}).click();
 const execution=await poll(readExecution,r=>r?.status==='provider_completed'||r?.status==='settled','simulated adapter completion');if(!state.paymentSettled)assert.equal(execution.settlement,null);state.executionId=execution.id;save();
 await refresh('finance-test-execution');await capture('finance-test-execution','p10-provider-complete-unsettled.png');
 await context.request.post(`${api}/_uat/p10-payment-date?companyId=${state.company}`);
 const emitted=(await test(`simulated-bank/bindings/${state.bankBindings.payment}/transactions`)).find(x=>x.executionId===execution.id);assert(emitted);assert(emitted.amount<0);
 const rows=await poll(()=>get(`/internal/companies/${state.company}/finance/bank-transactions/reconciliation?limit=100`),r=>r.items.some(x=>x.referenceText===emitted.reference&&x.amount===emitted.amount),'ordinary payment feed');const bankRow=rows.items.find(x=>x.referenceText===emitted.reference&&x.amount===emitted.amount);
 if(!state.paymentSettled){await approvalPage.reload();await approvalPage.locator('.execution-recovery').filter({hasText:'Bank transaction'}).waitFor();const settlement=approvalPage.locator('.execution-recovery').filter({hasText:'Bank transaction'});await poll(async()=>{await settlement.locator('input').nth(0).fill('');await settlement.locator('input').nth(0).fill(bankRow.bankTransactionId);await settlement.locator('input').nth(0).press('Tab');return settlement.getByRole('button',{name:'Match and settle',exact:true}).isEnabled();},v=>v,'interactive native settlement');await settlement.locator('input').nth(1).fill(String(bankRow.sourceVersion));await settlement.locator('input').nth(1).press('Tab');await settlement.getByRole('button',{name:'Match and settle',exact:true}).click();await poll(()=>get(`/internal/companies/${state.company}/finance/payment-executions/batch/${state.financePrepared.batchId}`),r=>!!r.settlement,'ordinary settlement');state.paymentSettled=true;save();}
 await refresh('finance-test-execution');await capture('finance-test-execution','p10-settled.png');
 if(!state.manualFeedInput){
  await p.locator('#feed-binding').selectOption(state.bankBindings.payment);await p.locator('#feed-amount').fill('25');await p.locator('#feed-date').fill((await test('customer-scenarios/setup')).businessDate);await p.locator('#feed-reference').fill('P10-MANUAL-FEED');await p.locator('#feed-counterparty').fill('Fictional feed counterparty');await panel('finance-test-execution').locator('form button[type=submit]').click();
  await poll(()=>test(`simulated-bank/bindings/${state.bankBindings.payment}/transactions`),r=>r.some(x=>x.reference==='P10-MANUAL-FEED'),'bounded UI feed input');await panel('finance-test-execution').getByRole('button',{name:'Synchronise selected feed',exact:true}).click();await poll(()=>get(`/internal/companies/${state.company}/finance/bank-transactions/reconciliation?limit=100`),r=>r.items.some(x=>x.referenceText==='P10-MANUAL-FEED'&&x.amount===25),'ordinary UI feed synchronisation');state.manualFeedInput=true;save();
 }
 const snapshot=(await test('customer-scenarios')).find(x=>x.id===state.customerScenarios.customer_partial_receipt).parameters;
 const user=await get('/api/auth/me'),key=`vc:test-controls:${user.user.id}:${state.company}:finance-customer-scenario`;
 await p.evaluate(([key,snapshot])=>sessionStorage.setItem(key,JSON.stringify(snapshot)),[key,snapshot]);await p.reload();await panel('customer-scenarios').getByText('An earlier request has an uncertain outcome.',{exact:false}).waitFor();const before=(await test('customer-scenarios')).length;await panel('customer-scenarios').getByRole('button',{name:'Retry original request',exact:true}).click();await poll(()=>p.evaluate(k=>sessionStorage.getItem(k),key),x=>x===null,'acknowledge retained scenario');assert.equal((await test('customer-scenarios')).length,before);state.financeRecovery=true;save();
 await p.setViewportSize({width:390,height:844});await capture('finance-test-setup','p10-mobile-setup.png');assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth>innerWidth+2),false);
 await language('sv-SE');await finance();await p.waitForTimeout(3000);await ready('finance-test-setup');await ready('customer-scenarios');assert((await panel('finance-test-setup').innerText()).includes('Simulerad'));await capture('customer-scenarios','p10-mobile-swedish.png');assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth>innerWidth+2),false);state.financeMobile=true;save();
 await language('en-GB');await finance();await ready('finance-test-setup');
 const revokeCard=panel('finance-test-setup').locator('.finance-evidence').filter({hasText:state.bankBindings.revoke});if(!state.financeRevocation)await revokeCard.getByRole('button',{name:'Revoke binding',exact:true}).click();await poll(()=>test('simulated-bank'),r=>r.bindings.find(x=>x.id===state.bankBindings.revoke)?.revoked,'revoke');
 const refusal=await context.request.post(`${api}/api/test-companies/${state.company}/simulated-bank/transactions`,{headers,data:{bindingId:state.bankBindings.revoke,generation:0,inputs:[{businessKey:'revoked-refusal',amount:100,currency:'SEK',bookedUtc:new Date().toISOString(),reference:'Refused',counterparty:'Fictional'}]}});assert.equal(refusal.status(),409);state.financeRevocation=true;save();
 if(!state.financeRefusalRecovery){
  // The execution panel still has the binding read before revocation in Setup.
  await p.locator('#feed-binding').selectOption(state.bankBindings.revoke);await p.locator('#feed-amount').fill('33');await p.locator('#feed-date').fill((await test('customer-scenarios/setup')).businessDate);await p.locator('#feed-reference').fill('P10-REJECTED-BINDING');await p.locator('#feed-counterparty').fill('Fictional recovery counterparty');
  await panel('finance-test-execution').locator('form button[type=submit]').click();await panel('finance-test-execution').getByRole('alert').waitFor();
  await poll(()=>panel('finance-test-execution').locator('fieldset').first().isDisabled(),v=>!v,'unlock rejected feed request');
  await capture('finance-test-execution','p10-rejected-binding-unlocked.png');
  const inputKey=`vc:test-controls:${user.user.id}:${state.company}:finance-bank-input`;assert.equal(await p.evaluate(k=>sessionStorage.getItem(k),inputKey),null);
  await p.locator('#feed-binding').selectOption(state.bankBindings.payment);await p.locator('#feed-reference').fill('P10-CORRECTED-BINDING');await panel('finance-test-execution').locator('form button[type=submit]').click();
  const corrected=await poll(()=>test(`simulated-bank/bindings/${state.bankBindings.payment}/transactions`),r=>r.some(x=>x.reference==='P10-CORRECTED-BINDING'&&x.amount===33),'corrected feed request');
  assert.equal(corrected.filter(x=>x.reference==='P10-CORRECTED-BINDING').length,1);state.financeRefusalRecovery=true;save();
 }
 const foreignCompanyResponse=await context.request.post(`${api}/api/test-companies`,{headers:{'X-Dev-Auth-Subject':'p04-owner','X-Dev-Auth-Email':'p04-owner@example.invalid'},data:{idempotencyKey:'p10-foreign-company',name:'P10 foreign scope',confirmSyntheticDataOnly:true,explicitNewCompany:true}});assert(foreignCompanyResponse.ok(),await foreignCompanyResponse.text());const foreignCompany=(await foreignCompanyResponse.json()).companyId;
 await approvalPage.goto(`http://localhost:5261/settings/test-company/finance?companyId=${foreignCompany}`);await approvalPage.getByRole('alert').filter({hasText:'Active owner access'}).waitFor();assert.equal(await approvalPage.locator('.test-finance-page form').count(),0);await approvalPage.screenshot({path:path.join(evidence,'p10-foreign.png')});state.financeForeign=true;
 const foreignBinding=await context.request.post(`${api}/api/test-companies/${foreignCompany}/simulated-bank/transactions`,{headers:{...headers,'X-Company-Id':foreignCompany},data:{bindingId:state.bankBindings.payment,generation:0,inputs:[{businessKey:'foreign-binding',amount:100,currency:'SEK',bookedUtc:new Date().toISOString(),reference:'Foreign refusal',counterparty:'Fictional'}]}});assert.equal(foreignBinding.status(),409);state.foreignBindingRefused=true;await member.close();state.financeMode='Real APIs/native approval/allocation/feed/posting; simulated bank; controlled local mailbox; explicitly advanced disposable clock; accounting provider unavailable; no live provider acceptance';save();
 await browser.close();console.log('P10 browser flows passed',JSON.stringify(state));
})().catch(async e=>{console.error(e);if(browser)await browser.close();process.exitCode=1;});
