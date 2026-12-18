import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';

const repoRoot = new URL('../../../', import.meta.url);

async function readCss(relativePath) {
    return readFile(new URL(relativePath, repoRoot), 'utf8');
}

function getRuleBodies(css, selector) {
    const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\s+/g, '\\s+');
    const regex = new RegExp(`(?:^|[},])\\s*${escaped}\\s*(?:,[^{]*)?\\{([^}]*)\\}`, 'gm');
    const bodies = [];
    for (const match of css.matchAll(regex)) {
        bodies.push(match[1]);
    }
    return bodies.join('\n');
}

test('shared.css and app.css define global high-contrast :focus-visible outlines', async () => {
    const sharedCss = await readCss('src/IdentityServerProject/wwwroot/css/shared.css');
    const appCss = await readCss('src/IdentityServerProject.Mobile.Core/wwwroot/css/app.css');

    for (const [name, css] of [['shared.css', sharedCss], ['app.css', appCss]]) {
        assert.match(
            css,
            /:where\([^{]*a[^{]*button[^{]*input[^{]*\):focus-visible\s*\{[^}]*outline:\s*2px\s+solid\s+var\(--accent\)[^}]*outline-offset:\s*2px/s,
            `${name} should define a global 2px solid var(--accent) :focus-visible outline with 2px offset`
        );
    }

    assert.match(
        appCss,
        /h1:focus\s*\{\s*outline:\s*none;\s*\}/,
        'app.css must preserve h1:focus { outline: none; } for FocusOnNavigate headings'
    );
});

test('admin.css and app.css define inset :focus-visible outlines inside overflow: hidden containers', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');
    const appCss = await readCss('src/IdentityServerProject.Mobile.Core/wwwroot/css/app.css');

    assert.match(
        adminCss,
        /\.sidebar\s+:where\([^{]*\):focus-visible\s*\{[^}]*outline:\s*2px\s+solid\s+var\(--accent-on-dark\)[^}]*outline-offset:\s*-2px/s,
        'admin.css should define a light-on-dark inset :focus-visible outline inside .sidebar'
    );

    assert.match(
        appCss,
        /\.rows\s+:where\([^{]*\):focus-visible\s*\{[^}]*outline:\s*2px\s+solid\s+var\(--accent\)[^}]*outline-offset:\s*-2px/s,
        'app.css should define an inset :focus-visible outline inside .rows'
    );
});

test('admin.css and app.css configure html scroll-padding to clear fixed chrome', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');
    const appCss = await readCss('src/IdentityServerProject.Mobile.Core/wwwroot/css/app.css');

    assert.match(
        adminCss,
        /html\s*\{[^}]*scroll-padding-top:\s*calc\(var\(--header-h\)\s*\+\s*16px\)/s,
        'admin.css should set html scroll-padding-top to clear the fixed header'
    );

    assert.match(
        appCss,
        /html\s*\{[^}]*scroll-padding-top:[^;]+;[^}]*scroll-padding-bottom:[^;]+;/s,
        'app.css should set html scroll-padding-top and scroll-padding-bottom to clear sticky/fixed mobile chrome'
    );
});

test('admin.css enforces 24x24px minimum target size on action links and scope chip remove buttons', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    for (const selector of [
        '.action-link',
        '.action-link-danger',
        '.scope-chip-container .action-link-danger'
    ]) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(body, /display:\s*inline-flex/, `${selector} should use inline-flex alignment`);
        assert.match(body, /align-items:\s*center/, `${selector} should center items vertically`);
        assert.match(body, /justify-content:\s*center/, `${selector} should center items horizontally`);
        assert.match(body, /min-width:\s*24px/, `${selector} should enforce min-width: 24px`);
        assert.match(body, /min-height:\s*24px/, `${selector} should enforce min-height: 24px`);
    }
});

test('admin.css and app.css provide non-color indicators at rest for links and active mobile tabs', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');
    const appCss = await readCss('src/IdentityServerProject.Mobile.Core/wwwroot/css/app.css');

    for (const selector of [
        '.client-title-link',
        '.action-link',
        '.card-action-link',
        '.action-link-danger'
    ]) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(body, /text-decoration:\s*underline/, `${selector} should be underlined at rest`);
        assert.doesNotMatch(body, /text-decoration:\s*none/, `${selector} should not remove underline at rest`);
    }

    const activeNavBody = getRuleBodies(appCss, '.bottom-nav-link.active');
    assert.match(activeNavBody, /font-weight:\s*(?:700|800|bold)/, '.bottom-nav-link.active should use bold weight');

    const activeNavPill = getRuleBodies(appCss, '.bottom-nav-link.active::before');
    assert.match(activeNavPill, /content:\s*""/, '.bottom-nav-link.active::before should render a top-bar active pill');
    assert.match(activeNavPill, /height:\s*[2-9]px/, '.bottom-nav-link.active::before should have visible height');
});

test('admin.css enables flex-wrap on horizontal rows for 320px reflow', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    for (const selector of [
        '.list-filter',
        '.secret-reveal-controls',
        '.role-assignment-form',
        '.delete-confirmation-row'
    ]) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(body, /flex-wrap:\s*wrap/, `${selector} should set flex-wrap: wrap for 320px reflow`);
    }
});
