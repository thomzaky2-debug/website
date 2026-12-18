const fs = require('node:fs');
const assert = require('node:assert/strict');

const app = fs.readFileSync('wwwroot/assets/js/app.js', 'utf8');
const products = fs.readFileSync('Views/Admin/Products.cshtml', 'utf8');
const notifications = fs.readFileSync('Views/Notifications/Manage.cshtml', 'utf8');

// Native confirm() is blocked in the Android WebView app and can be suppressed by the browser, so a
// blocked dialog would silently cancel a delete. The two-step inline confirm must never fall back to it.
const codeOnly = app.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/[^\n]*/g, '$1');
assert.ok(!/\bconfirm\s*\(/.test(codeOnly), 'app.js must not use native confirm()');
assert.ok(!/\balert\s*\(/.test(codeOnly), 'app.js must not use alert()');

// The confirm block: from its comment to the end of the submit listener.
const start = app.indexOf('// Two-step confirm');
assert.ok(start > 0, 'app.js must keep the two-step confirm block');
const end = app.indexOf('{ signal: lifecycle.signal }));', start);
assert.ok(end > start, 'confirm block must end with its submit listener');
const block = app.slice(start, end);

// A 5-second timer used to reset the armed state, so a second click that came later did nothing at all
// and the delete looked dead. The armed state must persist until the user decides.
assert.ok(!/setTimeout/.test(block), 'the armed confirm state must not expire on a timer');
assert.ok(block.includes("e.key==='Escape'"), 'Escape must cancel an armed confirm');
assert.ok(block.includes('!f.contains(e.target)'), 'a click outside the armed form must cancel it');
assert.ok(block.includes("className='confirm-cancel'"), 'an armed form must offer an explicit Cancel button');
assert.ok(block.includes('disarmConfirm(f)'), 'Cancel must clear the armed state without submitting');

// Every destructive admin form uses the same handler, whichever attribute it carries.
assert.ok(block.includes('form[data-confirm],form[data-confirm-delete]'), 'both confirm attributes must be handled');
assert.ok(block.includes("f.dataset.armed==='1'"), 'the second submit must be the one that goes through');

// Products list: the permanent delete must stay a real POST form (never a GET link) that the async
// layer can submit with its anti-forgery token, and its confirm message must name the product.
const deleteForm = /<form asp-action="DeleteProduct"[^>]*>/.exec(products);
assert.ok(deleteForm, 'products list must render a DeleteProduct form');
assert.ok(deleteForm[0].includes('method="post"'), 'DeleteProduct must post');
assert.ok(deleteForm[0].includes('data-confirm'), 'DeleteProduct must keep its confirmation step');
assert.ok(deleteForm[0].includes('data-async-form'), 'DeleteProduct must keep the async submit path');
assert.ok(deleteForm[0].includes('data-confirm-message="@confirmMsg"'), 'DeleteProduct must pass the confirm message');
assert.ok(
  /var confirmMsg = p\.IsActive \? null : CatalogService\.Name\(p\)/.test(products),
  'the permanent-delete confirm message must name the product being deleted'
);
assert.ok(!/\son\w+\s*=/.test(products), 'products view must not use inline event handlers (CSP)');

// The notifications page used to carry its own copy of the 5-second two-tap. It now shares the fixed
// handler, so the attribute appears in the markup only.
assert.equal(
  (notifications.match(/data-confirm-delete/g) || []).length,
  1,
  'notifications delete must use the shared handler, not a page-local copy'
);
assert.ok(!/\son\w+\s*=/.test(notifications), 'notifications view must not use inline event handlers (CSP)');

console.log('PASS delete confirm: no native confirm, armed state does not expire, Escape/outside click cancels, POST + token kept');
