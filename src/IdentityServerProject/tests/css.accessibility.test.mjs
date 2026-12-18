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

test('shared.css defines global high-contrast :focus-visible outlines', async () => {
    const sharedCss = await readCss('src/IdentityServerProject/wwwroot/css/shared.css');

    assert.match(
        sharedCss,
        /:where\([^{]*a[^{]*button[^{]*input[^{]*\):focus-visible\s*\{[^}]*outline:\s*2px\s+solid\s+var\(--accent\)[^}]*outline-offset:\s*2px/s,
        'shared.css should define a global 2px solid var(--accent) :focus-visible outline with 2px offset'
    );
});

test('admin.css defines inset :focus-visible outlines inside overflow: hidden containers', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    assert.match(
        adminCss,
        /\.sidebar\s+:where\([^{]*\):focus-visible\s*\{[^}]*outline:\s*2px\s+solid\s+var\(--accent-on-dark\)[^}]*outline-offset:\s*-2px/s,
        'admin.css should define a light-on-dark inset :focus-visible outline inside .sidebar'
    );
});

test('admin.css configures html scroll-padding to clear fixed chrome', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    assert.match(
        adminCss,
        /html\s*\{[^}]*scroll-padding-top:\s*calc\(var\(--header-h\)\s*\+\s*16px\)/s,
        'admin.css should set html scroll-padding-top to clear the fixed header'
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

test('admin.css provides non-color indicators at rest for links', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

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
