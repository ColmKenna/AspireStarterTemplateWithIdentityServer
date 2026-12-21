import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';
import {JSDOM} from 'jsdom';

async function loadClientUriRowsScript() {
    const containers = new Map();
    const document = {
        addEventListener() {
        },
        createElement() {
            return {
                className: '',
                style: {},
                innerHTML: '',
                remove() {
                    this.removed = true;
                }
            };
        },
        getElementById(id) {
            return containers.get(id) ?? null;
        },
        querySelectorAll() {
            return [];
        }
    };
    const context = {
        document, window: {}, navigator: {}, setTimeout() {
        }
    };
    const script = await readFile(new URL('../wwwroot/js/client-uri-rows.js', import.meta.url), 'utf8');
    vm.runInNewContext(script, context);

    return {containers, context};
}

test('addUriRow appends a removable URI input using the supplied binding name and placeholder', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('redirect-uris', {appendChild: row => rows.push(row)});

    context.addUriRow('redirect-uris', 'Input.RedirectUris', 'https://example.test/signin');

    assert.equal(rows.length, 1);
    assert.equal(rows[0].className, 'uri-input-row');
    assert.match(rows[0].innerHTML, /name="Input.RedirectUris"/);
    assert.match(rows[0].innerHTML, /placeholder="https:\/\/example.test\/signin"/);
    assert.match(rows[0].innerHTML, /removeUriRow\(this\)/);
});

test('addUriRow describes an added row with the group validation message', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('redirect-uris-container', {appendChild: row => rows.push(row)});
    containers.set('redirect-uris-container-error', {});

    context.addUriRow('redirect-uris-container', 'Input.RedirectUris', 'https://example.test/signin');

    assert.match(rows[0].innerHTML, /aria-describedby="redirect-uris-container-error"/);
});

test('addUriRow omits the description when the group has no message element', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('redirect-uris-container', {appendChild: row => rows.push(row)});

    context.addUriRow('redirect-uris-container', 'Input.RedirectUris', 'https://example.test/signin');

    assert.doesNotMatch(rows[0].innerHTML, /aria-describedby/);
});

test('removeUriRow removes the closest URI row when one exists', async () => {
    const {context} = await loadClientUriRowsScript();
    const row = {
        removed: false, remove() {
            this.removed = true;
        }
    };

    context.removeUriRow({closest: selector => selector === '.uri-input-row' ? row : null});

    assert.equal(row.removed, true);
});

test('selectPreset reads available presets from application/json script element', async () => {
    const script = await readFile(new URL('../wwwroot/js/client-presets.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <script id="available-presets-data" type="application/json">
            [{"id":"m2m","requirePkce":false,"requireClientSecret":true,"grantTypes":["client_credentials"]}]
        </script>
        <input id="selected-preset-input" value="web" />
        <button class="preset-card" data-preset="m2m"></button>
        <input id="input-require-pkce" type="checkbox" checked />
        <input id="input-require-secret" type="checkbox" />
        <input id="grant-auth-code" type="checkbox" checked />
        <input id="grant-client-creds" type="checkbox" />
        <div id="uri-configuration-section"></div>
    </body></html>`, {runScripts: 'outside-only'});

    dom.window.eval(script);
    dom.window.selectPreset('m2m');

    assert.equal(dom.window.document.getElementById('selected-preset-input').value, 'm2m');
    assert.equal(dom.window.document.getElementById('input-require-pkce').checked, false);
    assert.equal(dom.window.document.getElementById('input-require-secret').checked, true);
    assert.equal(dom.window.document.getElementById('grant-auth-code').checked, false);
    assert.equal(dom.window.document.getElementById('grant-client-creds').checked, true);
    assert.equal(dom.window.document.getElementById('uri-configuration-section').style.display, 'none');
    assert.equal(dom.window.document.querySelector('.preset-card').classList.contains('active'), true);
});

test('selectPreset toggles aria-pressed between selected and unselected preset buttons', async () => {
    const script = await readFile(new URL('../wwwroot/js/client-presets.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <script id="available-presets-data" type="application/json">
            [
                {"id":"web","requirePkce":true,"requireClientSecret":true,"grantTypes":["authorization_code"]},
                {"id":"m2m","requirePkce":false,"requireClientSecret":true,"grantTypes":["client_credentials"]}
            ]
        </script>
        <input id="selected-preset-input" value="web" />
        <button id="preset-web" class="preset-card active" data-preset="web" aria-pressed="true"></button>
        <button id="preset-m2m" class="preset-card" data-preset="m2m" aria-pressed="false"></button>
        <input id="input-require-pkce" type="checkbox" checked />
        <input id="input-require-secret" type="checkbox" checked />
        <input id="grant-auth-code" type="checkbox" checked />
        <input id="grant-client-creds" type="checkbox" />
        <div id="uri-configuration-section"></div>
    </body></html>`, {runScripts: 'outside-only'});

    dom.window.eval(script);
    dom.window.selectPreset('m2m');

    const webBtn = dom.window.document.getElementById('preset-web');
    const m2mBtn = dom.window.document.getElementById('preset-m2m');
    assert.equal(webBtn.classList.contains('active'), false);
    assert.equal(webBtn.getAttribute('aria-pressed'), 'false');
    assert.equal(m2mBtn.classList.contains('active'), true);
    assert.equal(m2mBtn.getAttribute('aria-pressed'), 'true');
});

test('removeUriRow moves focus to next row input, previous row input, or add button', async () => {
    const script = await readFile(new URL('../wwwroot/js/client-uri-rows.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <fieldset class="fieldset-plain form-group">
            <legend class="form-label">Redirect URIs</legend>
            <div id="redirect-uris-container">
                <div class="uri-input-row">
                    <input id="uri-1" type="url" />
                    <button id="remove-1" type="button" onclick="removeUriRow(this)">&times;</button>
                </div>
                <div class="uri-input-row">
                    <input id="uri-2" type="url" />
                    <button id="remove-2" type="button" onclick="removeUriRow(this)">&times;</button>
                </div>
                <div class="uri-input-row">
                    <input id="uri-3" type="url" />
                    <button id="remove-3" type="button" onclick="removeUriRow(this)">&times;</button>
                </div>
            </div>
            <button id="add-uri" type="button" class="uri-add-btn">+ Add Redirect URI</button>
        </fieldset>
    </body></html>`, {runScripts: 'outside-only'});

    dom.window.eval(script);
    const {document} = dom.window;

    // Removing first row moves focus to next row's input (uri-2).
    dom.window.removeUriRow(document.getElementById('remove-1'));
    assert.equal(document.activeElement, document.getElementById('uri-2'));

    // Removing last remaining second row (uri-3) moves focus to previous row's input (uri-2).
    dom.window.removeUriRow(document.getElementById('remove-3'));
    assert.equal(document.activeElement, document.getElementById('uri-2'));

    // Removing final row moves focus to the section's add button.
    dom.window.removeUriRow(document.getElementById('remove-2'));
    assert.equal(document.activeElement, document.getElementById('add-uri'));
});

test('user-details confirmDelete shows inline error without alert() and clears when DELETE is entered', async () => {
    const adminScript = await readFile(new URL('../wwwroot/js/admin.js', import.meta.url), 'utf8');
    const script = await readFile(new URL('../wwwroot/js/user-details.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <p id="delete-user-desc">Once you delete a user, there is no going back.</p>
        <form id="delete-form">
            <div class="delete-confirmation-row">
                <label for="deleteConfirmInput" class="form-label">Type DELETE to confirm user deletion</label>
                <input type="text" id="deleteConfirmInput" aria-describedby="delete-user-desc" required />
                <span id="delete-confirm-error" class="field-validation-error" role="alert"></span>
            </div>
            <button type="submit">Delete User</button>
        </form>
    </body></html>`, {runScripts: 'outside-only'});

    let alertCalled = false;
    dom.window.alert = () => {
        alertCalled = true;
    };
    dom.window.wireQueryStringTabs = () => {};

    dom.window.eval(adminScript);
    dom.window.eval(script);
    dom.window.document.dispatchEvent(new dom.window.Event('DOMContentLoaded'));

    const form = dom.window.document.getElementById('delete-form');
    const input = dom.window.document.getElementById('deleteConfirmInput');
    const errorEl = dom.window.document.getElementById('delete-confirm-error');

    input.value = 'wrong';
    const invalidResult = dom.window.confirmDelete(form);

    assert.equal(invalidResult, false);
    assert.equal(alertCalled, false);
    assert.equal(input.getAttribute('aria-invalid'), 'true');
    assert.equal(input.getAttribute('aria-describedby'), 'delete-user-desc delete-confirm-error');
    assert.equal(errorEl.textContent, 'You must type DELETE to confirm.');
    assert.equal(dom.window.document.activeElement, input);

    // Entering DELETE clears aria-invalid, error text, and error ID while preserving delete-user-desc.
    input.value = 'DELETE';
    input.dispatchEvent(new dom.window.Event('input', {bubbles: true}));

    assert.equal(input.hasAttribute('aria-invalid'), false);
    assert.equal(input.getAttribute('aria-describedby'), 'delete-user-desc');
    assert.equal(errorEl.textContent, '');

    const validResult = dom.window.confirmDelete(form);
    assert.equal(validResult, true);
});

test('selectPreset announces selected preset name and URI configuration visibility via announceStatus', async () => {
    const script = await readFile(new URL('../wwwroot/js/client-presets.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <script id="available-presets-data" type="application/json">
            [
                {"id":"web","name":"Web Application","requirePkce":true,"requireClientSecret":true,"grantTypes":["authorization_code"]},
                {"id":"m2m","name":"Machine-to-Machine","requirePkce":false,"requireClientSecret":true,"grantTypes":["client_credentials"]}
            ]
        </script>
        <input id="selected-preset-input" value="web" />
        <button id="preset-web" class="preset-card active" data-preset="web" aria-pressed="true"></button>
        <button id="preset-m2m" class="preset-card" data-preset="m2m" aria-pressed="false"></button>
        <input id="input-require-pkce" type="checkbox" checked />
        <input id="input-require-secret" type="checkbox" checked />
        <input id="grant-auth-code" type="checkbox" checked />
        <input id="grant-client-creds" type="checkbox" />
        <div id="uri-configuration-section"></div>
    </body></html>`, {runScripts: 'outside-only'});

    const announcements = [];
    dom.window.announceStatus = message => announcements.push(message);

    dom.window.eval(script);
    dom.window.selectPreset('m2m');
    dom.window.selectPreset('web');

    assert.equal(announcements.length, 2);
    assert.match(announcements[0], /Machine-to-Machine/);
    assert.match(announcements[0], /hidden/i);
    assert.match(announcements[1], /Web Application/);
    assert.match(announcements[1], /shown/i);
});

test('addUriRow uses field-specific remove aria-labels, focuses the new input, and announces addition', async () => {
    const script = await readFile(new URL('../wwwroot/js/client-uri-rows.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <div id="redirect-uris-container"></div>
        <div id="postlogout-uris-container"></div>
        <div id="cors-origins-container"></div>
    </body></html>`, {runScripts: 'outside-only'});

    const announcements = [];
    dom.window.announceStatus = message => announcements.push(message);

    dom.window.eval(script);
    const {document} = dom.window;

    dom.window.addUriRow('redirect-uris-container', 'Input.RedirectUris', 'https://example.test/signin');
    const redirectRow = document.querySelector('#redirect-uris-container .uri-input-row');
    assert.equal(redirectRow.querySelector('button').getAttribute('aria-label'), 'Remove redirect uri');
    assert.equal(document.activeElement, redirectRow.querySelector('input[type="url"]'));

    dom.window.addUriRow('postlogout-uris-container', 'Input.PostLogoutRedirectUris', 'https://example.test/signout');
    const postLogoutRow = document.querySelector('#postlogout-uris-container .uri-input-row');
    assert.equal(postLogoutRow.querySelector('button').getAttribute('aria-label'), 'Remove post-logout redirect uri');
    assert.equal(document.activeElement, postLogoutRow.querySelector('input[type="url"]'));

    dom.window.addUriRow('cors-origins-container', 'Input.CorsOrigins', 'https://example.test');
    const corsRow = document.querySelector('#cors-origins-container .uri-input-row');
    assert.equal(corsRow.querySelector('button').getAttribute('aria-label'), 'Remove allowed cors origin');
    assert.equal(document.activeElement, corsRow.querySelector('input[type="url"]'));

    assert.deepEqual(announcements, [
        'Redirect URI row added.',
        'Post-logout redirect URI row added.',
        'Allowed CORS origin row added.'
    ]);
});

test('removeUriRow announces row removal with the field label', async () => {
    const script = await readFile(new URL('../wwwroot/js/client-uri-rows.js', import.meta.url), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <fieldset class="fieldset-plain form-group">
            <div id="redirect-uris-container">
                <div class="uri-input-row">
                    <input id="uri-1" type="url" aria-label="Redirect URI" />
                    <button id="remove-1" type="button" aria-label="Remove redirect uri">&times;</button>
                </div>
            </div>
            <button id="add-uri" type="button" class="uri-add-btn">+ Add Redirect URI</button>
        </fieldset>
    </body></html>`, {runScripts: 'outside-only'});

    const announcements = [];
    dom.window.announceStatus = message => announcements.push(message);

    dom.window.eval(script);
    dom.window.removeUriRow(dom.window.document.getElementById('remove-1'));

    assert.deepEqual(announcements, ['Redirect URI row removed.']);
});

test('client-token-settings stays silent on load, announces user toggles, and TokenSettings exposes aria-controls', async () => {
    const [script, razorMarkup] = await Promise.all([
        readFile(new URL('../wwwroot/js/client-token-settings.js', import.meta.url), 'utf8'),
        readFile(new URL('../Pages/Admin/Clients/TokenSettings.cshtml', import.meta.url), 'utf8')
    ]);

    assert.match(razorMarkup, /id="allow-offline-access"[^>]*aria-controls="refresh-token-settings"/);

    const dom = new JSDOM(`<!doctype html><html><body>
        <input type="checkbox" id="allow-offline-access" aria-controls="refresh-token-settings" />
        <div id="refresh-token-settings"></div>
    </body></html>`, {runScripts: 'outside-only'});

    const announcements = [];
    dom.window.announceStatus = message => announcements.push(message);

    dom.window.eval(script);
    dom.window.document.dispatchEvent(new dom.window.Event('DOMContentLoaded'));

    const checkbox = dom.window.document.getElementById('allow-offline-access');
    const panel = dom.window.document.getElementById('refresh-token-settings');

    assert.equal(panel.style.display, 'none');
    assert.deepEqual(announcements, []);

    checkbox.checked = true;
    checkbox.dispatchEvent(new dom.window.Event('change', {bubbles: true}));
    assert.equal(panel.style.display, 'block');

    checkbox.checked = false;
    checkbox.dispatchEvent(new dom.window.Event('change', {bubbles: true}));
    assert.equal(panel.style.display, 'none');

    assert.deepEqual(announcements, [
        'Refresh token settings shown.',
        'Refresh token settings hidden.'
    ]);
});


