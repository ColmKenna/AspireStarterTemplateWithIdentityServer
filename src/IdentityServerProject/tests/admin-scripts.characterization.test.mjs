import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import {JSDOM} from 'jsdom';

const projectRoot = new URL('../', import.meta.url);

async function readProjectFile(relativePath) {
    return readFile(new URL(relativePath, projectRoot), 'utf8');
}

function createDom(body, url = 'https://admin.test/Admin') {
    return new JSDOM(`<!doctype html><html><body>${body}</body></html>`, {
        url,
        runScripts: 'outside-only'
    });
}

async function executeDomReadyScript(dom, script) {
    const ready = new Promise(resolve => {
        dom.window.document.addEventListener('DOMContentLoaded', resolve, {once: true});
    });

    dom.window.eval(script);
    await ready;
    await new Promise(resolve => dom.window.setTimeout(resolve, 0));
}

test('admin shell persists sidebar state', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(`<button id="burger"></button>`);

    await executeDomReadyScript(dom, script);

    dom.window.document.getElementById('burger').click();
    assert.equal(dom.window.document.body.classList.contains('collapsed'), true);
    assert.equal(dom.window.localStorage.getItem('admin_sidebar_collapsed'), 'true');
});

test('admin shell still toggles when localStorage is unavailable', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom('<button id="burger"></button>');
    Object.defineProperty(dom.window, 'localStorage', {
        configurable: true,
        get() {
            throw new Error('Storage unavailable');
        }
    });

    await executeDomReadyScript(dom, script);
    assert.doesNotThrow(() => dom.window.document.getElementById('burger').click());
    assert.equal(dom.window.document.body.classList.contains('collapsed'), true);
});

const sidebarShellMarkup = `
    <a href="#main-content" class="skip-link">Skip to main content</a>
    <aside class="sidebar" id="sidebar">
        <div class="sidebar-header">
            <a href="/Admin" class="brand">IdentityServer</a>
            <button type="button" class="sidebar-close" id="sidebarClose" aria-label="Close navigation"></button>
        </div>
        <nav class="sidebar-scroll" aria-label="Main">
            <a href="/Admin/Clients" class="nav-item active" aria-current="page" data-tip="Clients">Clients</a>
            <a href="/Admin/Users" class="nav-item" data-tip="Users">Users</a>
        </nav>
    </aside>
    <div class="sidebar-backdrop" id="sidebarBackdrop" aria-hidden="true"></div>
    <header class="header">
        <button type="button" class="burger" id="burger" aria-label="Toggle sidebar" aria-expanded="true" aria-controls="sidebar"></button>
    </header>
    <main class="main" id="main-content" tabindex="-1">Content</main>
`;

function setViewportWidth(dom, width) {
    Object.defineProperty(dom.window, 'innerWidth', {
        configurable: true,
        writable: true,
        value: width
    });
}

test('desktop burger keeps aria-expanded synchronized with collapsed state', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 1280);

    await executeDomReadyScript(dom, script);

    const {document} = dom.window;
    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');

    assert.equal(burger.getAttribute('aria-expanded'), 'true');
    assert.equal(sidebar.hasAttribute('inert'), false);

    burger.click();
    assert.equal(document.body.classList.contains('collapsed'), true);
    assert.equal(burger.getAttribute('aria-expanded'), 'false');
    assert.equal(sidebar.hasAttribute('inert'), false);

    burger.click();
    assert.equal(document.body.classList.contains('collapsed'), false);
    assert.equal(burger.getAttribute('aria-expanded'), 'true');
});

test('mobile sidebar starts closed and inert even when desktop collapse is saved', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 600);
    dom.window.localStorage.setItem('admin_sidebar_collapsed', 'true');

    await executeDomReadyScript(dom, script);

    const {document} = dom.window;
    assert.equal(document.body.classList.contains('sidebar-open'), false);
    assert.equal(document.getElementById('burger').getAttribute('aria-expanded'), 'false');
    assert.equal(document.getElementById('sidebar').hasAttribute('inert'), true);
    assert.equal(document.querySelector('header.header').hasAttribute('inert'), false);
    assert.equal(document.querySelector('main.main').hasAttribute('inert'), false);
});

test('mobile sidebar opens into focus and closes on Escape returning focus to burger', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 600);

    await executeDomReadyScript(dom, script);

    const {document, KeyboardEvent} = dom.window;
    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const sidebarClose = document.getElementById('sidebarClose');
    const header = document.querySelector('header.header');
    const main = document.querySelector('main.main');

    burger.click();

    assert.equal(document.body.classList.contains('sidebar-open'), true);
    assert.equal(burger.getAttribute('aria-expanded'), 'true');
    assert.equal(sidebar.hasAttribute('inert'), false);
    assert.equal(header.hasAttribute('inert'), true);
    assert.equal(main.hasAttribute('inert'), true);
    assert.equal(document.activeElement, sidebarClose);

    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));

    assert.equal(document.body.classList.contains('sidebar-open'), false);
    assert.equal(burger.getAttribute('aria-expanded'), 'false');
    assert.equal(sidebar.hasAttribute('inert'), true);
    assert.equal(header.hasAttribute('inert'), false);
    assert.equal(main.hasAttribute('inert'), false);
    assert.equal(document.activeElement, burger);
});

test('mobile sidebar closes on close button and backdrop clicks returning focus to burger', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 600);

    await executeDomReadyScript(dom, script);

    const {document} = dom.window;
    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const sidebarClose = document.getElementById('sidebarClose');
    const backdrop = document.getElementById('sidebarBackdrop');

    burger.click();
    assert.equal(document.body.classList.contains('sidebar-open'), true);
    sidebarClose.click();
    assert.equal(document.body.classList.contains('sidebar-open'), false);
    assert.equal(burger.getAttribute('aria-expanded'), 'false');
    assert.equal(sidebar.hasAttribute('inert'), true);
    assert.equal(document.activeElement, burger);

    burger.click();
    assert.equal(document.body.classList.contains('sidebar-open'), true);
    backdrop.click();
    assert.equal(document.body.classList.contains('sidebar-open'), false);
    assert.equal(burger.getAttribute('aria-expanded'), 'false');
    assert.equal(sidebar.hasAttribute('inert'), true);
    assert.equal(document.activeElement, burger);
});

test('resizing across the 768px breakpoint synchronizes sidebar inert and aria-expanded state', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 1280);

    await executeDomReadyScript(dom, script);

    const {document, Event} = dom.window;
    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const header = document.querySelector('header.header');
    const main = document.querySelector('main.main');

    setViewportWidth(dom, 600);
    dom.window.dispatchEvent(new Event('resize'));
    assert.equal(sidebar.hasAttribute('inert'), true);
    assert.equal(burger.getAttribute('aria-expanded'), 'false');

    burger.click();
    assert.equal(document.body.classList.contains('sidebar-open'), true);
    assert.equal(header.hasAttribute('inert'), true);
    assert.equal(main.hasAttribute('inert'), true);

    setViewportWidth(dom, 1280);
    dom.window.dispatchEvent(new Event('resize'));
    assert.equal(document.body.classList.contains('sidebar-open'), false);
    assert.equal(sidebar.hasAttribute('inert'), false);
    assert.equal(header.hasAttribute('inert'), false);
    assert.equal(main.hasAttribute('inert'), false);
    assert.equal(burger.getAttribute('aria-expanded'), 'true');
});

test('mobile drawer toggles inert on skip-link and modal dialog ARIA on sidebar across open, close, and resize', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 600);

    await executeDomReadyScript(dom, script);

    const {document, Event, KeyboardEvent} = dom.window;
    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const sidebarClose = document.getElementById('sidebarClose');
    const backdrop = document.getElementById('sidebarBackdrop');
    const skipLink = document.querySelector('.skip-link');

    // Closed mobile drawer: skip-link is interactive and sidebar has no dialog attributes
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(sidebar.hasAttribute('role'), false);
    assert.equal(sidebar.hasAttribute('aria-modal'), false);
    assert.equal(sidebar.hasAttribute('aria-label'), false);

    // Open mobile drawer: skip-link becomes inert and sidebar exposes modal dialog semantics
    burger.click();
    assert.equal(skipLink.hasAttribute('inert'), true);
    assert.equal(skipLink.inert, true);
    assert.equal(sidebar.getAttribute('role'), 'dialog');
    assert.equal(sidebar.getAttribute('aria-modal'), 'true');
    assert.equal(sidebar.getAttribute('aria-label'), 'Admin navigation');

    // Close via Escape: skip-link and sidebar dialog attributes are cleared
    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(skipLink.inert, false);
    assert.equal(sidebar.hasAttribute('role'), false);
    assert.equal(sidebar.hasAttribute('aria-modal'), false);
    assert.equal(sidebar.hasAttribute('aria-label'), false);

    // Re-open and close via close button
    burger.click();
    assert.equal(skipLink.hasAttribute('inert'), true);
    assert.equal(sidebar.getAttribute('role'), 'dialog');
    sidebarClose.click();
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(sidebar.hasAttribute('role'), false);
    assert.equal(sidebar.hasAttribute('aria-modal'), false);
    assert.equal(sidebar.hasAttribute('aria-label'), false);

    // Re-open and close via backdrop click
    burger.click();
    assert.equal(skipLink.hasAttribute('inert'), true);
    assert.equal(sidebar.getAttribute('role'), 'dialog');
    backdrop.click();
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(sidebar.hasAttribute('role'), false);
    assert.equal(sidebar.hasAttribute('aria-modal'), false);
    assert.equal(sidebar.hasAttribute('aria-label'), false);

    // Re-open on mobile and resize to desktop: clears skip-link inert and restores <aside> semantics
    burger.click();
    assert.equal(skipLink.hasAttribute('inert'), true);
    assert.equal(sidebar.getAttribute('role'), 'dialog');
    assert.equal(sidebar.getAttribute('aria-modal'), 'true');
    assert.equal(sidebar.getAttribute('aria-label'), 'Admin navigation');

    setViewportWidth(dom, 1280);
    dom.window.dispatchEvent(new Event('resize'));
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(skipLink.inert, false);
    assert.equal(sidebar.hasAttribute('role'), false);
    assert.equal(sidebar.hasAttribute('aria-modal'), false);
    assert.equal(sidebar.hasAttribute('aria-label'), false);
});

test('mobile viewport without sidebar never marks skip-link, header, or main inert', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(`
        <a href="#main-content" class="skip-link">Skip to main content</a>
        <header class="header"></header>
        <main class="main" id="main-content" tabindex="-1">Content</main>
    `);
    setViewportWidth(dom, 600);
    dom.window.document.body.classList.add('sidebar-open');

    await executeDomReadyScript(dom, script);

    const {document, Event} = dom.window;
    const skipLink = document.querySelector('.skip-link');
    const header = document.querySelector('header.header');
    const main = document.querySelector('main.main');

    assert.equal(document.body.classList.contains('sidebar-open'), false);
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(header.hasAttribute('inert'), false);
    assert.equal(main.hasAttribute('inert'), false);

    dom.window.dispatchEvent(new Event('resize'));
    assert.equal(skipLink.hasAttribute('inert'), false);
    assert.equal(header.hasAttribute('inert'), false);
    assert.equal(main.hasAttribute('inert'), false);
});

test('collapsed sidebar tooltips expose role=tooltip, aria-describedby, hover persistence, and Escape dismissal', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(sidebarShellMarkup);
    setViewportWidth(dom, 1280);
    dom.window.localStorage.setItem('admin_sidebar_collapsed', 'true');

    await executeDomReadyScript(dom, script);

    const {document, Event, KeyboardEvent} = dom.window;
    const clientsLink = document.querySelector('[data-tip="Clients"]');
    const tooltip = document.querySelector('.tip');

    assert.ok(tooltip);
    assert.equal(tooltip.getAttribute('role'), 'tooltip');
    assert.ok(tooltip.id);

    clientsLink.focus();
    assert.equal(tooltip.classList.contains('show'), true);
    assert.equal(tooltip.textContent, 'Clients');
    assert.equal(clientsLink.getAttribute('aria-describedby'), tooltip.id);

    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    assert.equal(tooltip.classList.contains('show'), false);
    assert.equal(clientsLink.hasAttribute('aria-describedby'), false);
    assert.equal(document.activeElement, clientsLink);

    clientsLink.dispatchEvent(new Event('mouseenter'));
    assert.equal(tooltip.classList.contains('show'), true);
    clientsLink.dispatchEvent(new Event('mouseleave'));
    tooltip.dispatchEvent(new Event('mouseenter'));

    await new Promise(resolve => dom.window.setTimeout(resolve, 160));
    assert.equal(tooltip.classList.contains('show'), true);
    assert.equal(clientsLink.getAttribute('aria-describedby'), tooltip.id);

    tooltip.dispatchEvent(new Event('mouseleave'));
    await new Promise(resolve => dom.window.setTimeout(resolve, 160));
    assert.equal(tooltip.classList.contains('show'), false);
    assert.equal(clientsLink.hasAttribute('aria-describedby'), false);
});

test('sidebar user status container is focusable only when desktop sidebar is collapsed and supports tooltip focus and Escape dismissal', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(`
        ${sidebarShellMarkup}
        <div class="side-user" data-tip="sysadmin" data-tip-scope="collapsed-sidebar">
            <span class="side-avatar" aria-hidden="true">S</span>
            <span class="visually-hidden">Signed in as </span>
            <span class="name label">sysadmin</span>
        </div>
    `);
    setViewportWidth(dom, 1280);

    await executeDomReadyScript(dom, script);

    const {document, Event, KeyboardEvent} = dom.window;
    const burger = document.getElementById('burger');
    const sideUser = document.querySelector('.side-user');
    const tooltip = document.querySelector('#sidebar-tooltip');

    // Expanded desktop sidebar: not focusable and tooltip does not open
    assert.equal(sideUser.hasAttribute('tabindex'), false);
    sideUser.focus();
    assert.notEqual(document.activeElement, sideUser);
    assert.equal(tooltip.classList.contains('show'), false);
    assert.equal(sideUser.hasAttribute('aria-describedby'), false);

    // Collapsed desktop sidebar: tabindex="0" applied, focus opens tooltip, Escape dismisses without moving focus
    burger.click();
    assert.equal(document.body.classList.contains('collapsed'), true);
    assert.equal(sideUser.getAttribute('tabindex'), '0');

    sideUser.focus();
    assert.equal(document.activeElement, sideUser);
    assert.equal(tooltip.classList.contains('show'), true);
    assert.equal(tooltip.textContent, 'sysadmin');
    assert.equal(tooltip.dataset.placement, 'right');
    assert.equal(sideUser.getAttribute('aria-describedby'), tooltip.id);

    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    assert.equal(tooltip.classList.contains('show'), false);
    assert.equal(sideUser.hasAttribute('aria-describedby'), false);
    assert.equal(document.activeElement, sideUser);

    // Resizing to mobile while focused removes tabindex and blurs .side-user
    setViewportWidth(dom, 600);
    dom.window.dispatchEvent(new Event('resize'));
    assert.equal(sideUser.hasAttribute('tabindex'), false);
    assert.notEqual(document.activeElement, sideUser);

    // Resizing back to desktop with body.collapsed restores tabindex="0"
    setViewportWidth(dom, 1280);
    dom.window.dispatchEvent(new Event('resize'));
    assert.equal(sideUser.getAttribute('tabindex'), '0');

    // Expanding desktop sidebar while focused blurs .side-user and removes tabindex
    sideUser.focus();
    assert.equal(document.activeElement, sideUser);
    burger.click();
    assert.equal(document.body.classList.contains('collapsed'), false);
    assert.equal(sideUser.hasAttribute('tabindex'), false);
    assert.notEqual(document.activeElement, sideUser);
    assert.equal(tooltip.classList.contains('show'), false);
});

test('preloaded collapsed sidebar applies tabindex="0" to .side-user on desktop only', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const markup = `
        ${sidebarShellMarkup}
        <div class="side-user" data-tip="sysadmin" data-tip-scope="collapsed-sidebar">
            <span class="side-avatar" aria-hidden="true">S</span>
            <span class="visually-hidden">Signed in as </span>
            <span class="name label">sysadmin</span>
        </div>
    `;

    const desktopDom = createDom(markup);
    setViewportWidth(desktopDom, 1280);
    desktopDom.window.localStorage.setItem('admin_sidebar_collapsed', 'true');
    await executeDomReadyScript(desktopDom, script);
    assert.equal(desktopDom.window.document.querySelector('.side-user').getAttribute('tabindex'), '0');

    const mobileDom = createDom(markup);
    setViewportWidth(mobileDom, 600);
    mobileDom.window.localStorage.setItem('admin_sidebar_collapsed', 'true');
    await executeDomReadyScript(mobileDom, script);
    assert.equal(mobileDom.window.document.querySelector('.side-user').hasAttribute('tabindex'), false);
});

test('inline data-tip buttons open regardless of sidebar state, toggle on tap/click, dismiss on outside click or Escape, and clamp within viewport', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(`
        ${sidebarShellMarkup}
        <button type="button" id="reservedBadge" class="badge badge-reserved"
                data-tip="Reserved claim warning explanation.">Reserved</button>
        <button type="button" id="outsideTarget">Outside</button>
    `);
    setViewportWidth(dom, 360);
    Object.defineProperty(dom.window, 'innerHeight', {configurable: true, writable: true, value: 640});

    await executeDomReadyScript(dom, script);

    const {document, Event, KeyboardEvent, MouseEvent} = dom.window;
    const badge = document.getElementById('reservedBadge');
    const outside = document.getElementById('outsideTarget');
    const tooltip = document.getElementById('sidebar-tooltip');

    badge.getBoundingClientRect = () => ({
        top: 20,
        bottom: 44,
        left: 310,
        right: 356,
        width: 46,
        height: 24
    });
    Object.defineProperty(tooltip, 'offsetWidth', {configurable: true, value: 240});
    Object.defineProperty(tooltip, 'offsetHeight', {configurable: true, value: 60});

    // Opens on focus even on mobile viewport and with sidebar expanded
    badge.focus();
    assert.equal(tooltip.classList.contains('show'), true);
    assert.equal(tooltip.textContent, 'Reserved claim warning explanation.');
    assert.equal(badge.getAttribute('aria-describedby'), tooltip.id);
    assert.equal(tooltip.dataset.placement, 'bottom');

    // Clamped inside [8, 360 - 240 - 8 = 112]
    assert.equal(tooltip.style.left, '112px');
    assert.equal(tooltip.style.top, '52px');

    // Escape dismisses without moving focus
    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    assert.equal(tooltip.classList.contains('show'), false);
    assert.equal(badge.hasAttribute('aria-describedby'), false);
    assert.equal(document.activeElement, badge);

    // First pointer click opens (pointerdown sees closed, click keeps open)
    badge.dispatchEvent(new Event('pointerdown', {bubbles: true}));
    badge.dispatchEvent(new MouseEvent('click', {bubbles: true, detail: 1}));
    assert.equal(tooltip.classList.contains('show'), true);

    // Second pointer click toggles closed
    badge.dispatchEvent(new Event('pointerdown', {bubbles: true}));
    badge.dispatchEvent(new MouseEvent('click', {bubbles: true, detail: 1}));
    assert.equal(tooltip.classList.contains('show'), false);

    // Re-open via click and dismiss by clicking outside
    badge.dispatchEvent(new Event('pointerdown', {bubbles: true}));
    badge.dispatchEvent(new MouseEvent('click', {bubbles: true, detail: 1}));
    assert.equal(tooltip.classList.contains('show'), true);

    outside.dispatchEvent(new MouseEvent('click', {bubbles: true, detail: 1}));
    assert.equal(tooltip.classList.contains('show'), false);
});

const userMenuMarkup = `
    <div class="user-menu" id="userMenu">
        <button id="userBtn" aria-label="Account menu" aria-expanded="false" aria-controls="userMenuDropdown"></button>
        <div class="dropdown" id="userMenuDropdown">
            <button type="submit" class="logout">Sign Out</button>
        </div>
    </div>
    <a href="/Admin/Users" id="outside">Users</a>
`;

async function openUserMenu() {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(userMenuMarkup);

    await executeDomReadyScript(dom, script);

    const {document} = dom.window;
    document.getElementById('userBtn').click();

    assert.equal(document.getElementById('userMenu').classList.contains('open'), true);
    assert.equal(document.getElementById('userBtn').getAttribute('aria-expanded'), 'true');

    return dom;
}

test('user menu toggle keeps aria-expanded in step with the open class', async () => {
    const dom = await openUserMenu();
    const {document} = dom.window;

    document.getElementById('userBtn').click();

    assert.equal(document.getElementById('userMenu').classList.contains('open'), false);
    assert.equal(document.getElementById('userBtn').getAttribute('aria-expanded'), 'false');
});

test('clicking outside the user menu closes it and reports it closed', async () => {
    const dom = await openUserMenu();
    const {document} = dom.window;

    document.getElementById('outside').click();

    assert.equal(document.getElementById('userMenu').classList.contains('open'), false);
    assert.equal(document.getElementById('userBtn').getAttribute('aria-expanded'), 'false');
});

test('clicking inside the open user menu leaves it open', async () => {
    const dom = await openUserMenu();
    const {document} = dom.window;

    document.querySelector('#userMenuDropdown .logout').click();

    assert.equal(document.getElementById('userMenu').classList.contains('open'), true);
    assert.equal(document.getElementById('userBtn').getAttribute('aria-expanded'), 'true');
});

test('escape closes the user menu and returns focus to the toggle', async () => {
    const dom = await openUserMenu();
    const {document, KeyboardEvent} = dom.window;

    document.querySelector('#userMenuDropdown .logout').focus();
    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));

    assert.equal(document.getElementById('userMenu').classList.contains('open'), false);
    assert.equal(document.getElementById('userBtn').getAttribute('aria-expanded'), 'false');
    assert.equal(document.activeElement, document.getElementById('userBtn'));
});

test('escape with the user menu already closed leaves focus where it is', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(userMenuMarkup);

    await executeDomReadyScript(dom, script);

    const {document, KeyboardEvent} = dom.window;
    const outside = document.getElementById('outside');
    outside.focus();

    document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));

    assert.equal(document.getElementById('userBtn').getAttribute('aria-expanded'), 'false');
    assert.equal(document.activeElement, outside);
});

test('admin shell populates scope deletion dialog and closes generic dialogs', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(`
        <button data-action="delete-scope" data-delete-name="sales.read" data-reference-count="2"></button>
        <dialog id="delete-scope-modal">
            <input id="delete-scope-modal-name-input" />
            <span id="delete-scope-modal-name-text"></span>
            <span id="delete-scope-modal-blocked-name-text"></span>
            <span id="delete-scope-modal-blocked-count"></span>
            <div id="delete-scope-modal-message"></div>
            <div id="delete-scope-modal-blocked-message" hidden></div>
            <button id="delete-scope-modal-confirm"></button>
            <button data-action="close-modal"></button>
        </dialog>
    `);
    const dialog = dom.window.document.querySelector('dialog');
    let opened = false;
    let closed = false;
    dialog.showModal = () => {
        opened = true;
    };
    dialog.close = () => {
        closed = true;
    };

    await executeDomReadyScript(dom, script);
    dom.window.document.querySelector('[data-action="delete-scope"]').click();

    assert.equal(opened, true);
    assert.equal(dom.window.document.getElementById('delete-scope-modal-name-input').value, 'sales.read');
    assert.equal(dom.window.document.getElementById('delete-scope-modal-blocked-count').textContent, '2');
    assert.equal(dom.window.document.getElementById('delete-scope-modal-confirm').disabled, true);

    dom.window.document.querySelector('[data-action="close-modal"]').click();
    assert.equal(closed, true);
});

test('user details tabs update browser history and follow popstate navigation', async () => {
    const tabQueryScript = await readProjectFile('wwwroot/js/tab-query-sync.js');
    const script = await readProjectFile('wwwroot/js/user-details.js');
    const dom = createDom(`
        <ck-tabs id="user-details-tabs">
            <ck-tab data-tab="overview"></ck-tab>
            <ck-tab data-tab="roles"></ck-tab>
            <ck-tab data-tab="claims"></ck-tab>
        </ck-tabs>
    `, 'https://admin.test/Admin/Users/Details/user-1?tab=roles');
    dom.window.customElements.define('ck-tabs', class extends dom.window.HTMLElement {
    });
    const tabs = dom.window.document.getElementById('user-details-tabs');
    let activatedTabIndex = null;
    tabs.activateTab = index => {
        activatedTabIndex = index;
    };

    dom.window.eval(tabQueryScript);
    await executeDomReadyScript(dom, script);
    assert.equal(activatedTabIndex, null);

    const claimsTab = tabs.querySelector('[data-tab="claims"]');
    tabs.dispatchEvent(new dom.window.CustomEvent('tab-selected', {
        detail: {selectedTab: claimsTab}
    }));
    assert.equal(dom.window.location.search, '?tab=claims');

    dom.window.history.replaceState({}, '', '?tab=roles');
    dom.window.dispatchEvent(new dom.window.PopStateEvent('popstate'));
    assert.equal(activatedTabIndex, 1);
});

test('API editor modal carries the selected secret id and enforces exact confirmation', async () => {
    const tabQueryScript = await readProjectFile('wwwroot/js/tab-query-sync.js');
    const script = await readProjectFile('wwwroot/js/api-resource-editor.js');
    const dom = createDom(`
        <button data-action="open-modal" data-modal="revoke-dialog" data-secret-id="17"></button>
        <dialog id="revoke-dialog">
            <input id="revoke-secret-id-input" />
            <input class="confirm-input" data-confirm-word="REVOKE" value="stale" />
            <button data-confirm-submit></button>
        </dialog>
    `);
    const dialog = dom.window.document.querySelector('dialog');
    let opened = false;
    dialog.showModal = () => {
        opened = true;
    };

    dom.window.eval(tabQueryScript);
    await executeDomReadyScript(dom, script);
    dom.window.document.querySelector('[data-action="open-modal"]').click();

    const confirmation = dialog.querySelector('.confirm-input');
    const submit = dialog.querySelector('[data-confirm-submit]');
    assert.equal(opened, true);
    assert.equal(dialog.querySelector('#revoke-secret-id-input').value, '17');
    assert.equal(confirmation.value, '');
    assert.equal(submit.disabled, true);

    confirmation.value = 'REVOKE';
    confirmation.dispatchEvent(new dom.window.Event('input', {bubbles: true}));
    assert.equal(submit.disabled, false);
});

test('grant revocation dialog copies the selected grant details', async () => {
    const script = await readProjectFile('wwwroot/js/grant-list.js');
    const dom = createDom(`
        <button data-action="revoke-grant" data-grant-key="grant-1" data-client-name="Sales" data-subject-id="user-1"></button>
        <dialog id="revoke-grant-modal">
            <input id="revoke-grant-modal-key-input" />
            <span id="revoke-grant-modal-key-text"></span>
            <span id="revoke-grant-modal-client-text"></span>
            <span id="revoke-grant-modal-subject-text"></span>
        </dialog>
    `);
    const dialog = dom.window.document.querySelector('dialog');
    let opened = false;
    dialog.showModal = () => {
        opened = true;
    };

    await executeDomReadyScript(dom, script);
    dom.window.document.querySelector('[data-action="revoke-grant"]').click();

    assert.equal(opened, true);
    assert.equal(dom.window.document.getElementById('revoke-grant-modal-key-input').value, 'grant-1');
    assert.equal(dom.window.document.getElementById('revoke-grant-modal-client-text').textContent, 'Sales');
    assert.equal(dom.window.document.getElementById('revoke-grant-modal-subject-text').textContent, 'user-1');
});

test('identity resource dialog blocks deletion for referenced resources', async () => {
    const adminScript = await readProjectFile('wwwroot/js/admin.js');
    const script = await readProjectFile('wwwroot/js/identity-resource-list.js');
    const dom = createDom(`
        <button data-action="delete-resource" data-delete-name="profile" data-reference-count="3" data-non-editable="false"></button>
        <dialog id="delete-resource-modal">
            <input id="delete-resource-modal-name-input" />
            <div id="delete-resource-modal-message"></div>
            <div id="delete-resource-modal-blocked-message" hidden></div>
            <span id="delete-resource-modal-name-text"></span>
            <span id="delete-resource-modal-blocked-name-text"></span>
            <span id="delete-resource-modal-blocked-count"></span>
            <button id="delete-resource-modal-confirm"></button>
        </dialog>
    `);
    const dialog = dom.window.document.querySelector('dialog');
    dialog.showModal = () => {
    };

    dom.window.eval(adminScript);
    await executeDomReadyScript(dom, script);
    dom.window.document.querySelector('[data-action="delete-resource"]').click();

    assert.equal(dom.window.document.getElementById('delete-resource-modal-name-input').value, 'profile');
    assert.equal(dom.window.document.getElementById('delete-resource-modal-blocked-message').hidden, false);
    assert.equal(dom.window.document.getElementById('delete-resource-modal-message').hidden, true);
    assert.equal(dom.window.document.getElementById('delete-resource-modal-confirm').style.display, 'none');
});

test('identity resource templates populate fields, claims, and model-binding inputs', async () => {
    const script = await readProjectFile('wwwroot/js/identity-resource-create.js');
    const dom = createDom(`
        <form id="create-resource-form">
            <input id="resource-name" />
            <input id="resource-display-name" />
            <textarea id="resource-description"></textarea>
            <input id="Input_UserClaims" />
        </form>
        <button class="preset-card" data-template="email"></button>
        <div id="claims-container"><div id="claims-list"></div><div id="no-claims-message"></div></div>
    `);

    dom.window.eval(script);
    dom.window.applyTemplate('email');

    assert.equal(dom.window.document.getElementById('resource-name').value, 'email');
    assert.equal(dom.window.document.getElementById('resource-display-name').value, 'Email Address');
    assert.equal(dom.window.document.getElementById('claims-list').textContent, 'emailemail_verified');
    assert.deepEqual(
        [...dom.window.document.querySelectorAll('input[name="Input.UserClaims"]')].map(input => input.value),
        ['email', 'email_verified']);

    const card = dom.window.document.querySelector('.preset-card');
    card.click();
    assert.equal(card.classList.contains('active'), true);
});

test('scope deletion dialog switches aria-describedby between blocked and confirm messages and restores focus on close', async () => {
    const script = await readProjectFile('wwwroot/js/admin.js');
    const dom = createDom(`
        <button id="delete-referenced" data-action="delete-scope" data-delete-name="sales.read" data-reference-count="2"></button>
        <button id="delete-unreferenced" data-action="delete-scope" data-delete-name="sales.write" data-reference-count="0"></button>
        <dialog id="delete-scope-modal" class="modal" aria-describedby="delete-scope-modal-message">
            <input id="delete-scope-modal-name-input" />
            <span id="delete-scope-modal-name-text"></span>
            <span id="delete-scope-modal-blocked-name-text"></span>
            <span id="delete-scope-modal-blocked-count"></span>
            <p id="delete-scope-modal-message"></p>
            <p id="delete-scope-modal-blocked-message" hidden></p>
            <button id="delete-scope-modal-confirm"></button>
            <button id="cancel-btn" data-action="close-modal"></button>
        </dialog>
    `);
    const {document, Event} = dom.window;
    const dialog = document.getElementById('delete-scope-modal');
    dialog.showModal = () => {};
    dialog.close = () => {
        dialog.dispatchEvent(new Event('close'));
    };

    await executeDomReadyScript(dom, script);

    const referencedBtn = document.getElementById('delete-referenced');
    referencedBtn.click();
    assert.equal(dialog.getAttribute('aria-describedby'), 'delete-scope-modal-blocked-message');

    document.getElementById('cancel-btn').focus();
    document.getElementById('cancel-btn').click();
    assert.equal(document.activeElement, referencedBtn);

    const unreferencedBtn = document.getElementById('delete-unreferenced');
    unreferencedBtn.click();
    assert.equal(dialog.getAttribute('aria-describedby'), 'delete-scope-modal-message');

    // Simulate Escape close (fires close event directly)
    document.getElementById('cancel-btn').focus();
    dialog.dispatchEvent(new Event('close'));
    assert.equal(document.activeElement, unreferencedBtn);

    // If trigger is disconnected before close, focus restoration does not throw
    unreferencedBtn.click();
    unreferencedBtn.remove();
    assert.doesNotThrow(() => dialog.dispatchEvent(new Event('close')));
});

test('identity resource dialog updates aria-describedby for blocked and confirm states and restores focus on close', async () => {
    const adminScript = await readProjectFile('wwwroot/js/admin.js');
    const listScript = await readProjectFile('wwwroot/js/identity-resource-list.js');
    const dom = createDom(`
        <button id="delete-blocked" data-action="delete-resource" data-delete-name="openid" data-reference-count="0" data-non-editable="true"></button>
        <button id="delete-allowed" data-action="delete-resource" data-delete-name="custom" data-reference-count="0" data-non-editable="false"></button>
        <dialog id="delete-resource-modal" class="modal" aria-describedby="delete-resource-modal-message">
            <input id="delete-resource-modal-name-input" />
            <div id="delete-resource-modal-message"></div>
            <div id="delete-resource-modal-blocked-message" hidden></div>
            <span id="delete-resource-modal-name-text"></span>
            <span id="delete-resource-modal-blocked-name-text"></span>
            <span id="delete-resource-modal-blocked-count"></span>
            <button id="delete-resource-modal-confirm"></button>
            <button id="close-btn" data-action="close-modal"></button>
        </dialog>
    `);
    const {document, Event} = dom.window;
    const dialog = document.getElementById('delete-resource-modal');
    dialog.showModal = () => {};
    dialog.close = () => {
        dialog.dispatchEvent(new Event('close'));
    };

    dom.window.eval(adminScript);
    await executeDomReadyScript(dom, listScript);

    const blockedBtn = document.getElementById('delete-blocked');
    blockedBtn.click();
    assert.equal(dialog.getAttribute('aria-describedby'), 'delete-resource-modal-blocked-message');

    document.getElementById('close-btn').focus();
    document.getElementById('close-btn').click();
    assert.equal(document.activeElement, blockedBtn);

    const allowedBtn = document.getElementById('delete-allowed');
    allowedBtn.click();
    assert.equal(dialog.getAttribute('aria-describedby'), 'delete-resource-modal-message');

    document.getElementById('close-btn').focus();
    dialog.dispatchEvent(new Event('close'));
    assert.equal(document.activeElement, allowedBtn);
});

test('api editor, client secrets, and grant revocation dialogs restore focus to trigger on close', async () => {
    const adminScript = await readProjectFile('wwwroot/js/admin.js');
    const tabQueryScript = await readProjectFile('wwwroot/js/tab-query-sync.js');
    const apiScript = await readProjectFile('wwwroot/js/api-resource-editor.js');
    const secretScript = await readProjectFile('wwwroot/js/client-secrets.js');
    const grantScript = await readProjectFile('wwwroot/js/grant-list.js');

    // API editor modal
    {
        const dom = createDom(`
            <button id="open-api-modal" data-action="open-modal" data-modal="revoke-secret-modal" data-secret-id="17"></button>
            <dialog id="revoke-secret-modal" class="modal">
                <input id="revoke-secret-id-input" />
                <button id="cancel-api" data-action="close-modal"></button>
            </dialog>
        `);
        const {document, Event} = dom.window;
        const dialog = document.getElementById('revoke-secret-modal');
        dialog.showModal = () => {};
        dialog.close = () => dialog.dispatchEvent(new Event('close'));

        dom.window.eval(tabQueryScript);
        dom.window.eval(adminScript);
        await executeDomReadyScript(dom, apiScript);

        const trigger = document.getElementById('open-api-modal');
        trigger.click();
        document.getElementById('cancel-api').focus();
        document.getElementById('cancel-api').click();
        assert.equal(document.activeElement, trigger);
    }

    // Client secrets modal
    {
        const dom = createDom(`
            <button id="open-secret-modal" data-action="revoke-secret" data-secret-id="4" data-secret-description="Q1 Key"></button>
            <dialog id="revoke-secret-modal" class="modal">
                <input id="revoke-secret-id-input" />
                <span id="revoke-secret-modal-description-text"></span>
                <button id="cancel-secret" data-action="close-modal"></button>
            </dialog>
        `);
        const {document, Event} = dom.window;
        const dialog = document.getElementById('revoke-secret-modal');
        dialog.showModal = () => {};
        dialog.close = () => dialog.dispatchEvent(new Event('close'));

        dom.window.eval(adminScript);
        await executeDomReadyScript(dom, secretScript);

        const trigger = document.getElementById('open-secret-modal');
        trigger.click();
        document.getElementById('cancel-secret').focus();
        document.getElementById('cancel-secret').click();
        assert.equal(document.activeElement, trigger);
    }

    // Grant revocation modal
    {
        const dom = createDom(`
            <button id="open-grant-modal" data-action="revoke-grant" data-grant-key="g1" data-client-name="Web" data-subject-id="u1"></button>
            <dialog id="revoke-grant-modal" class="modal">
                <input id="revoke-grant-modal-key-input" />
                <span id="revoke-grant-modal-key-text"></span>
                <span id="revoke-grant-modal-client-text"></span>
                <span id="revoke-grant-modal-subject-text"></span>
                <button id="cancel-grant" data-action="close-modal"></button>
            </dialog>
        `);
        const {document, Event} = dom.window;
        const dialog = document.getElementById('revoke-grant-modal');
        dialog.showModal = () => {};
        dialog.close = () => dialog.dispatchEvent(new Event('close'));

        dom.window.eval(adminScript);
        await executeDomReadyScript(dom, grantScript);

        const trigger = document.getElementById('open-grant-modal');
        trigger.click();
        document.getElementById('cancel-grant').focus();
        document.getElementById('cancel-grant').click();
        assert.equal(document.activeElement, trigger);
    }
});

test('identity resource template buttons toggle aria-pressed alongside active class', async () => {
    const script = await readProjectFile('wwwroot/js/identity-resource-create.js');
    const dom = createDom(`
        <button id="preset-profile" class="preset-card" data-template="profile" aria-pressed="false"></button>
        <button id="preset-email" class="preset-card" data-template="email" aria-pressed="false"></button>
    `);

    dom.window.eval(script);

    const profileBtn = dom.window.document.getElementById('preset-profile');
    const emailBtn = dom.window.document.getElementById('preset-email');

    profileBtn.click();
    assert.equal(profileBtn.getAttribute('aria-pressed'), 'true');
    assert.equal(emailBtn.getAttribute('aria-pressed'), 'false');

    emailBtn.click();
    assert.equal(profileBtn.getAttribute('aria-pressed'), 'false');
    assert.equal(emailBtn.getAttribute('aria-pressed'), 'true');
});

test('user-details uses shared admin.js ARIA token helpers without clobbering existing tokens or leaving empty attributes', async () => {
    const adminScript = await readProjectFile('wwwroot/js/admin.js');
    const tabQueryScript = await readProjectFile('wwwroot/js/tab-query-sync.js');
    const userDetailsScript = await readProjectFile('wwwroot/js/user-details.js');
    const dom = createDom(`
        <form id="delete-user-form">
            <input id="deleteConfirmInput" aria-describedby="   " />
            <span id="delete-confirm-error"></span>
        </form>
        <form id="delete-user-form-with-hint">
            <input id="deleteConfirmInputWithHint" aria-describedby="delete-hint" />
        </form>
    `);

    dom.window.eval(adminScript);
    dom.window.eval(tabQueryScript);
    await executeDomReadyScript(dom, userDetailsScript);

    const {document} = dom.window;
    const form = document.getElementById('delete-user-form');
    const input = document.getElementById('deleteConfirmInput');
    const errorEl = document.getElementById('delete-confirm-error');

    // Invalid submission adds token cleanly without leading spaces or duplicates
    input.value = 'NOPE';
    assert.equal(dom.window.confirmDelete(form), false);
    assert.equal(input.getAttribute('aria-describedby'), 'delete-confirm-error');
    assert.equal(dom.window.confirmDelete(form), false);
    assert.equal(input.getAttribute('aria-describedby'), 'delete-confirm-error');
    assert.equal(errorEl.textContent, 'You must type DELETE to confirm.');

    // Clearing last token removes aria-describedby cleanly
    input.value = 'DELETE';
    input.dispatchEvent(new dom.window.Event('input', {bubbles: true}));
    assert.equal(input.hasAttribute('aria-describedby'), false);
    assert.equal(input.hasAttribute('aria-invalid'), false);
    assert.equal(errorEl.textContent, '');

    // Preserves pre-existing tokens when adding and removing
    const hintInput = document.getElementById('deleteConfirmInputWithHint');
    dom.window.addDescribedByToken(hintInput, 'delete-confirm-error');
    assert.equal(hintInput.getAttribute('aria-describedby'), 'delete-hint delete-confirm-error');
    dom.window.removeDescribedByToken(hintInput, 'delete-confirm-error');
    assert.equal(hintInput.getAttribute('aria-describedby'), 'delete-hint');

    // Removes empty or whitespace-only aria-describedby cleanly
    hintInput.setAttribute('aria-describedby', '   ');
    dom.window.removeDescribedByToken(hintInput, 'delete-confirm-error');
    assert.equal(hintInput.hasAttribute('aria-describedby'), false);
});

test('client-secrets modal close invokes dialog.close() exactly once and guards missing dialog or close method', async () => {
    const adminScript = await readProjectFile('wwwroot/js/admin.js');
    const secretScript = await readProjectFile('wwwroot/js/client-secrets.js');
    const dom = createDom(`
        <button id="open-secret-modal" data-action="revoke-secret" data-secret-id="9" data-secret-description="Prod Key"></button>
        <dialog id="revoke-secret-modal" class="modal">
            <input id="revoke-secret-modal-id-input" />
            <span id="revoke-secret-modal-description-text"></span>
            <button id="cancel-secret" data-action="close-modal"></button>
        </dialog>
        <button id="orphan-close" data-action="close-modal"></button>
        <dialog id="no-close-method-dialog">
            <button id="no-close-btn" data-action="close-modal"></button>
        </dialog>
    `);

    const {document, Event} = dom.window;
    const dialog = document.getElementById('revoke-secret-modal');
    let closeCalls = 0;
    dialog.showModal = () => {};
    dialog.close = () => {
        closeCalls += 1;
        dialog.dispatchEvent(new Event('close'));
    };

    const noCloseDialog = document.getElementById('no-close-method-dialog');
    noCloseDialog.close = undefined;

    dom.window.eval(adminScript);
    await executeDomReadyScript(dom, secretScript);

    const trigger = document.getElementById('open-secret-modal');
    trigger.click();
    document.getElementById('cancel-secret').focus();
    document.getElementById('cancel-secret').click();

    assert.equal(closeCalls, 1);
    assert.equal(document.activeElement, trigger);

    // Orphan close button and dialog without close() do not throw
    assert.doesNotThrow(() => document.getElementById('orphan-close').click());
    assert.doesNotThrow(() => document.getElementById('no-close-btn').click());
});
