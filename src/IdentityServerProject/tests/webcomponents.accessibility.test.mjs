import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import {JSDOM} from 'jsdom';

const projectRoot = new URL('../', import.meta.url);

async function readProjectFile(relativePath) {
    return readFile(new URL(relativePath, projectRoot), 'utf8');
}

function stripExports(esmSource) {
    return esmSource.replace(/^\s*export\s*\{[^}]*\}\s*;?\s*$/m, '');
}

function createDom(body, url = 'https://admin.test/Admin') {
    return new JSDOM(`<!doctype html><html><head></head><body>${body}</body></html>`, {
        url,
        runScripts: 'outside-only'
    });
}

test('ck-tabs renders role="tablist", forwards aria-label, and applies roving tabindex', async () => {
    const tabsScript = stripExports(await readProjectFile('wwwroot/lib/ck-tabs-webcomponent/index.esm.js'));
    const dom = createDom(`
        <ck-tabs id="demo-tabs" aria-label="Client authentication tabs">
            <ck-tab label="Authentication" data-tab="auth" active>Auth content</ck-tab>
            <ck-tab label="URIs" data-tab="uris">URI content</ck-tab>
            <ck-tab label="CORS" data-tab="cors">CORS content</ck-tab>
        </ck-tabs>
    `);

    dom.window.eval(tabsScript);

    const host = dom.window.document.getElementById('demo-tabs');
    const tablist = host.shadowRoot.querySelector('.tab-headings');
    assert.equal(tablist.getAttribute('role'), 'tablist');
    assert.equal(tablist.getAttribute('aria-label'), 'Client authentication tabs');

    const tabs = [...host.shadowRoot.querySelectorAll('[role="tab"]')];
    assert.equal(tabs.length, 3);
    assert.deepEqual(tabs.map(t => t.getAttribute('tabindex')), ['0', '-1', '-1']);
    assert.deepEqual(tabs.map(t => t.getAttribute('aria-selected')), ['true', 'false', 'false']);

    // ArrowRight moves selection and updates roving tabindex
    tabs[0].dispatchEvent(new dom.window.KeyboardEvent('keydown', {key: 'ArrowRight', bubbles: true}));
    assert.deepEqual(tabs.map(t => t.getAttribute('tabindex')), ['-1', '0', '-1']);
    assert.deepEqual(tabs.map(t => t.getAttribute('aria-selected')), ['false', 'true', 'false']);

    // End moves to last tab
    tabs[1].dispatchEvent(new dom.window.KeyboardEvent('keydown', {key: 'End', bubbles: true}));
    assert.deepEqual(tabs.map(t => t.getAttribute('tabindex')), ['-1', '-1', '0']);
    assert.deepEqual(tabs.map(t => t.getAttribute('aria-selected')), ['false', 'false', 'true']);

    // Home moves back to first tab
    tabs[2].dispatchEvent(new dom.window.KeyboardEvent('keydown', {key: 'Home', bubbles: true}));
    assert.deepEqual(tabs.map(t => t.getAttribute('tabindex')), ['0', '-1', '-1']);

    // Click updates roving tabindex
    tabs[1].click();
    assert.deepEqual(tabs.map(t => t.getAttribute('tabindex')), ['-1', '0', '-1']);
});

test('ck-tabs resolves host aria-labelledby across Shadow DOM and reacts to dynamic label changes', async () => {
    const tabsScript = stripExports(await readProjectFile('wwwroot/lib/ck-tabs-webcomponent/index.esm.js'));
    const dom = createDom(`
        <h2 id="tabs-heading">API Resource Workspace</h2>
        <ck-tabs id="labelled-tabs" aria-labelledby="tabs-heading">
            <ck-tab label="Basics" active>Basics</ck-tab>
            <ck-tab label="Secrets">Secrets</ck-tab>
        </ck-tabs>
    `);

    dom.window.eval(tabsScript);

    const host = dom.window.document.getElementById('labelled-tabs');
    const tablist = host.shadowRoot.querySelector('[role="tablist"]');
    assert.equal(tablist.getAttribute('aria-label'), 'API Resource Workspace');

    host.setAttribute('aria-label', 'Updated workspace tabs');
    assert.equal(tablist.getAttribute('aria-label'), 'Updated workspace tabs');
});

function getShadowCssText(shadowRoot) {
    const adopted = (shadowRoot.adoptedStyleSheets || [])
        .map(sheet => [...sheet.cssRules].map(rule => rule.cssText).join('\n'))
        .join('\n');
    const inline = [...shadowRoot.querySelectorAll('style')].map(s => s.textContent).join('\n');
    return `${adopted}\n${inline}`;
}

function getDocumentCssText(document) {
    const adopted = (document.adoptedStyleSheets || [])
        .map(sheet => [...sheet.cssRules].map(rule => rule.cssText).join('\n'))
        .join('\n');
    const inline = [...document.head.querySelectorAll('style')].map(s => s.textContent).join('\n');
    return `${adopted}\n${inline}`;
}

test('ck-tabs uses flexible auto height and visible overflow instead of fixed 450px clipping', async () => {
    const tabsScript = stripExports(await readProjectFile('wwwroot/lib/ck-tabs-webcomponent/index.esm.js'));
    const dom = createDom(`
        <ck-tabs aria-label="Zoom test tabs">
            <ck-tab label="Tab 1" active>Content</ck-tab>
        </ck-tabs>
    `);

    dom.window.eval(tabsScript);

    const host = dom.window.document.querySelector('ck-tabs');
    const cssText = getShadowCssText(host.shadowRoot);
    assert.ok(cssText.trim().length > 0, 'Expected component styles in shadowRoot');
    assert.doesNotMatch(cssText, /height:\s*450px/);
    assert.match(cssText, /\.panel\s*\{[^}]*height:\s*auto/s);
    assert.match(cssText, /\.panel\s*\{[^}]*overflow:\s*visible/s);
    assert.match(cssText, /\.panel-content\s*\{[^}]*overflow:\s*visible/s);
    assert.match(
        cssText,
        /\.panel-content\s*\{[^}]*padding:\s*var\(--tab-panel-padding,\s*20px\s+30px\s+30px\)/s,
        '.panel-content should expose --tab-panel-padding with default 20px 30px 30px'
    );
});

test('ck-tabs styles .tab-heading.active with semantic active tab tokens and fallbacks on mobile and desktop', async () => {
    const tabsScript = stripExports(await readProjectFile('wwwroot/lib/ck-tabs-webcomponent/index.esm.js'));
    const dom = createDom(`
        <ck-tabs aria-label="Contrast test tabs">
            <ck-tab label="Tab 1" active>Content</ck-tab>
            <ck-tab label="Tab 2">Content 2</ck-tab>
        </ck-tabs>
    `);

    dom.window.eval(tabsScript);

    const host = dom.window.document.querySelector('ck-tabs');
    const cssText = getShadowCssText(host.shadowRoot);
    const activeTabRules = [...cssText.matchAll(/\.tab-heading\.active\s*\{([^}]*)\}/gs)];

    assert.equal(activeTabRules.length, 2, 'Expected mobile and desktop .tab-heading.active rules');
    for (const [, body] of activeTabRules) {
        assert.match(
            body,
            /background:\s*var\(--tab-active-bg,\s*var\(--primary-hover,\s*#0056b3\)\)/,
            '.tab-heading.active background should use --tab-active-bg with --primary-hover fallback'
        );
        assert.match(
            body,
            /color:\s*var\(--tab-active-text,\s*var\(--text-light,\s*#ffffff\)\)/,
            '.tab-heading.active color should use --tab-active-text with --text-light fallback'
        );
        assert.match(
            body,
            /border-bottom:\s*3px\s+solid\s+var\(--tab-active-border,\s*var\(--primary-color,\s*#007bff\)\)/,
            '.tab-heading.active border-bottom should use --tab-active-border with --primary-color fallback'
        );
    }

    assert.match(
        cssText,
        /@media\s*\(\s*min-width:\s*600px\s*\)\s*\{[\s\S]*\.tab-heading\.active\s*\{[^}]*--tab-active-text[^}]*\}/,
        'Desktop media query should also style .tab-heading.active with semantic active tab tokens'
    );
});

test('ck-tabs preserves tab-selected and tab-change events for tab-query-sync.js', async () => {
    const tabsScript = stripExports(await readProjectFile('wwwroot/lib/ck-tabs-webcomponent/index.esm.js'));
    const tabQueryScript = await readProjectFile('wwwroot/js/tab-query-sync.js');
    const dom = createDom(`
        <ck-tabs id="user-details-tabs" aria-label="User detail workspace tabs">
            <ck-tab label="Overview" data-tab="overview" active>Overview</ck-tab>
            <ck-tab label="Roles" data-tab="roles">Roles</ck-tab>
            <ck-tab label="Claims" data-tab="claims">Claims</ck-tab>
        </ck-tabs>
    `, 'https://admin.test/Admin/Users/Details/user-1?tab=overview');

    dom.window.eval(tabsScript);
    dom.window.eval(tabQueryScript);

    const tabs = dom.window.document.getElementById('user-details-tabs');
    const events = [];
    tabs.addEventListener('tab-change', e => events.push({type: 'tab-change', detail: e.detail}));
    tabs.addEventListener('tab-selected', e => events.push({type: 'tab-selected', detail: e.detail}));

    dom.window.wireQueryStringTabs(tabs, 'overview');
    await new Promise(resolve => dom.window.setTimeout(resolve, 0));

    tabs.shadowRoot.querySelectorAll('[role="tab"]')[2].click();
    assert.equal(dom.window.location.search, '?tab=claims');
    assert.equal(events.some(e => e.type === 'tab-change' && e.detail.activeIndex === 2), true);
    assert.equal(events.some(e => e.type === 'tab-selected' && e.detail.selectedIndex === 2), true);

    dom.window.history.replaceState({}, '', '?tab=roles');
    dom.window.dispatchEvent(new dom.window.PopStateEvent('popstate'));
    assert.equal(tabs.getActiveIndex(), 1);
    const buttons = [...tabs.shadowRoot.querySelectorAll('[role="tab"]')];
    assert.deepEqual(buttons.map(b => b.getAttribute('tabindex')), ['-1', '0', '-1']);
});

test('ck-responsive-table adds scope="col", preserves accessible names, and exposes ARIA table roles for mobile', async () => {
    const tableScript = stripExports(await readProjectFile('wwwroot/lib/ck-responsive-table-webcomponent/index.esm.js'));
    const dom = createDom(`
        <ck-responsive-table mobile-breakpoint="768px" aria-label="Clients">
            <ck-responsive-thead>
                <ck-responsive-col-head>Name</ck-responsive-col-head>
                <ck-responsive-col-head>Client ID</ck-responsive-col-head>
            </ck-responsive-thead>
            <ck-responsive-tbody>
                <ck-responsive-row>
                    <ck-responsive-col>Razor Client</ck-responsive-col>
                    <ck-responsive-col>razorclient</ck-responsive-col>
                </ck-responsive-row>
            </ck-responsive-tbody>
        </ck-responsive-table>
    `);

    dom.window.eval(tableScript);

    const table = dom.window.document.querySelector('table.responsive-table');
    assert.ok(table, 'Expected <ck-responsive-table> to be replaced by <table>');
    assert.equal(table.getAttribute('aria-label'), 'Clients');
    assert.equal(table.getAttribute('role'), 'table');

    const thead = table.querySelector('thead');
    const tbody = table.querySelector('tbody');
    assert.equal(thead.getAttribute('role'), 'rowgroup');
    assert.equal(tbody.getAttribute('role'), 'rowgroup');

    const ths = [...table.querySelectorAll('th')];
    assert.equal(ths.length, 2);
    for (const th of ths) {
        assert.equal(th.getAttribute('scope'), 'col');
        assert.equal(th.getAttribute('role'), 'columnheader');
    }

    const rows = [...table.querySelectorAll('tr')];
    for (const tr of rows) {
        assert.equal(tr.getAttribute('role'), 'row');
    }

    const tds = [...table.querySelectorAll('td')];
    assert.equal(tds.length, 2);
    for (const td of tds) {
        assert.equal(td.getAttribute('role'), 'cell');
        const mobileLabel = td.querySelector('span.small-screen-only');
        assert.ok(mobileLabel, 'Expected visual mobile label span');
        assert.equal(mobileLabel.getAttribute('aria-hidden'), 'true');
    }

    const styles = getDocumentCssText(dom.window.document);
    assert.doesNotMatch(styles, /thead\s*\{\s*display:\s*none/);
    assert.match(styles, /thead\s*\{[^}]*clip:\s*rect\(0(px)?,\s*0(px)?,\s*0(px)?,\s*0(px)?\)/s);

    const scopeClass = [...table.classList].find(cls => /^responsive-table-\d+$/.test(cls));
    assert.ok(scopeClass, 'Expected unique scoped class on generated <table>');
    const mobileMediaMatch = styles.match(/@media\s*\(\s*max-width:\s*768px\s*\)\s*\{([\s\S]*)\}/);
    assert.ok(mobileMediaMatch, 'Expected mobile media query at 768px breakpoint');
    const mobileCss = mobileMediaMatch[1];

    assert.match(
        mobileCss,
        new RegExp(`\\.${scopeClass}\\s*\\{[^}]*display:\\s*block[^}]*width:\\s*100%`, 's'),
        'Table element should switch to display: block and width: 100% below mobile-breakpoint'
    );
    assert.match(
        mobileCss,
        new RegExp(`\\.${scopeClass}\\s+tbody\\s*\\{[^}]*display:\\s*block[^}]*width:\\s*100%`, 's'),
        'tbody should switch to display: block and width: 100% below mobile-breakpoint'
    );
    assert.match(
        mobileCss,
        new RegExp(`\\.${scopeClass}\\s+td\\s*\\{[^}]*min-width:\\s*0[^}]*max-width:\\s*100%[^}]*overflow-wrap:\\s*anywhere`, 's'),
        'td should set min-width: 0, max-width: 100%, and overflow-wrap: anywhere below mobile-breakpoint'
    );
    assert.match(
        mobileCss,
        new RegExp(`\\.${scopeClass}\\s+td\\s+span\\.content\\s*\\{[^}]*min-width:\\s*0[^}]*max-width:\\s*100%[^}]*overflow-wrap:\\s*anywhere`, 's'),
        'td span.content should set min-width: 0, max-width: 100%, and overflow-wrap: anywhere below mobile-breakpoint'
    );
});

test('ck-responsive-table preserves <caption> child and caption attribute', async () => {
    const tableScript = stripExports(await readProjectFile('wwwroot/lib/ck-responsive-table-webcomponent/index.esm.js'));
    const dom = createDom(`
        <ck-responsive-table id="with-attr-caption" mobile-breakpoint="768px" caption="Attribute Caption Table">
            <ck-responsive-thead>
                <ck-responsive-col-head>Key</ck-responsive-col-head>
            </ck-responsive-thead>
            <ck-responsive-tbody>
                <ck-responsive-row><ck-responsive-col>xyz</ck-responsive-col></ck-responsive-row>
            </ck-responsive-tbody>
        </ck-responsive-table>
    `);

    dom.window.eval(tableScript);

    // Programmatic <caption> child (HTML parser strips <caption> outside <table> in raw HTML)
    const doc = dom.window.document;
    const customTable = doc.createElement('ck-responsive-table');
    customTable.id = 'with-child-caption';
    customTable.setAttribute('mobile-breakpoint', '768px');
    const caption = doc.createElement('caption');
    caption.textContent = 'Child Caption Table';
    customTable.appendChild(caption);
    const thead = doc.createElement('ck-responsive-thead');
    const colHead = doc.createElement('ck-responsive-col-head');
    colHead.textContent = 'Key';
    thead.appendChild(colHead);
    customTable.appendChild(thead);
    doc.body.appendChild(customTable);

    const table1 = doc.getElementById('with-child-caption');
    assert.equal(table1.firstElementChild.tagName, 'CAPTION');
    assert.equal(table1.firstElementChild.textContent, 'Child Caption Table');

    const table2 = doc.getElementById('with-attr-caption');
    assert.equal(table2.hasAttribute('caption'), false);
    assert.equal(table2.firstElementChild.tagName, 'CAPTION');
    assert.equal(table2.firstElementChild.textContent, 'Attribute Caption Table');
});

test('all 6 tabbed Razor pages supply a non-empty aria-label on <ck-tabs>', async () => {
    const tabbedPages = [
        'Pages/Admin/Apis/Editor.cshtml',
        'Pages/Admin/Users/Details.cshtml',
        'Pages/Admin/Clients/Authentication.cshtml',
        'Pages/Admin/Clients/Permissions.cshtml',
        'Pages/Admin/Clients/Secrets.cshtml',
        'Pages/Admin/Clients/TokenSettings.cshtml'
    ];

    for (const pagePath of tabbedPages) {
        const markup = await readProjectFile(pagePath);
        const match = markup.match(/<ck-tabs\b[^>]*>/);
        assert.ok(match, `${pagePath} should contain <ck-tabs>`);
        assert.match(match[0], /\baria-label="[^"]+"/, `${pagePath} <ck-tabs> must include a non-empty aria-label`);
    }
});

test('all 11 admin table Razor pages supply an accessible name on <ck-responsive-table>', async () => {
    const tablePages = [
        'Pages/Admin/ApiScopes/Index.cshtml',
        'Pages/Admin/Apis/Index.cshtml',
        'Pages/Admin/Apis/Editor.cshtml',
        'Pages/Admin/AuditLogs/Index.cshtml',
        'Pages/Admin/Clients/Index.cshtml',
        'Pages/Admin/Clients/Secrets.cshtml',
        'Pages/Admin/Grants/Index.cshtml',
        'Pages/Admin/IdentityResources/Index.cshtml',
        'Pages/Admin/Keys/Index.cshtml',
        'Pages/Admin/Roles/Index.cshtml',
        'Pages/Admin/Users/Index.cshtml'
    ];

    for (const pagePath of tablePages) {
        const markup = await readProjectFile(pagePath);
        const match = markup.match(/<ck-responsive-table\b[^>]*>/);
        assert.ok(match, `${pagePath} should contain <ck-responsive-table>`);
        const hasAccessibleName =
            /\baria-label="[^"]+"/.test(match[0]) ||
            /\baria-labelledby="[^"]+"/.test(match[0]) ||
            /\bcaption="[^"]+"/.test(match[0]);
        assert.equal(hasAccessibleName, true, `${pagePath} <ck-responsive-table> must provide an accessible name`);
    }
});
