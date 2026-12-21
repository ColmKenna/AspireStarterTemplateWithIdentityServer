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

test('admin.css enforces 24x24px minimum target size on admin navigation links and logout button', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    for (const selector of ['.crumbs a', '.back-link']) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(body, /display:\s*inline-flex/, `${selector} should use inline-flex alignment`);
        assert.match(body, /align-items:\s*center/, `${selector} should center items vertically`);
        assert.match(body, /min-width:\s*24px/, `${selector} should enforce min-width: 24px`);
        assert.match(body, /min-height:\s*24px/, `${selector} should enforce min-height: 24px`);
    }

    const logoutBody = getRuleBodies(adminCss, '.dropdown .logout');
    assert.match(logoutBody, /display:\s*flex/, '.dropdown .logout should share flex layout with .dropdown a');
    assert.match(logoutBody, /align-items:\s*center/, '.dropdown .logout should center items vertically');
    assert.match(logoutBody, /padding:\s*10px\s+12px/, '.dropdown .logout should share .dropdown a padding');
    assert.match(logoutBody, /min-width:\s*24px/, '.dropdown .logout should enforce min-width: 24px');
    assert.match(logoutBody, /min-height:\s*24px/, '.dropdown .logout should enforce min-height: 24px');
    assert.match(logoutBody, /font-family:\s*inherit/, '.dropdown .logout should inherit font-family');
    assert.match(logoutBody, /color:\s*var\(--danger\)/, '.dropdown .logout should keep danger color');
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
        '.delete-confirmation-row',
        '.field-group',
        '.hero-actions-row',
        '.modal-actions',
        '.form-actions',
        '.filter-actions',
        '.role-list-item',
        '.diagnostic-list-row'
    ]) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(body, /flex-wrap:\s*wrap/, `${selector} should set flex-wrap: wrap for 320px reflow`);
    }
});

test('admin.css enables min-width: 0 and overflow-wrap: anywhere on detail values, codes, and flex row children', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    for (const selector of [
        '.field-value',
        '.role-name',
        '.responsive-table code',
        '.field-group > *',
        '.role-list-item > *',
        '.diagnostic-list-row > *'
    ]) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(body, /min-width:\s*0/, `${selector} should set min-width: 0`);
        assert.match(body, /overflow-wrap:\s*anywhere/, `${selector} should set overflow-wrap: anywhere`);
    }
});

test('admin.css uses fluid minmax(min(100%, ...), 1fr) minimums on responsive grids', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');

    const grids = [
        ['.scope-checkbox-grid', '180px'],
        ['.checkbox-grid', '200px'],
        ['.preset-grid', '180px'],
        ['.preset-grid-wide', '220px'],
        ['.filter-grid', '180px'],
        ['.diagnostics-grid', '220px']
    ];

    for (const [selector, size] of grids) {
        const body = getRuleBodies(adminCss, selector);
        assert.match(
            body,
            new RegExp(`minmax\\(\\s*min\\(\\s*100%\\s*,\\s*${size}\\s*\\)\\s*,\\s*1fr\\s*\\)`),
            `${selector} should use fluid minmax(min(100%, ${size}), 1fr)`
        );
    }
});

test('admin.css reduces nested panel padding and relaxes field-label min-width below 768px', async () => {
    const adminCss = await readCss('src/IdentityServerProject/wwwroot/css/admin.css');
    const fieldLabelWideIndex = adminCss.indexOf('.field-label-wide {');
    assert.ok(fieldLabelWideIndex > 0, 'Expected .field-label-wide base rule');

    const trailingCss = adminCss.slice(fieldLabelWideIndex);
    const mobileBlockMatch = trailingCss.match(/@media\s*\(\s*max-width:\s*768px\s*\)\s*\{([\s\S]*?)\n\}/);
    assert.ok(mobileBlockMatch, 'Expected a @media (max-width: 768px) block after base rules so mobile overrides win the cascade');
    const mobileBlock = mobileBlockMatch[1];

    assert.match(mobileBlock, /--tab-panel-padding\s*:/, 'Mobile media query should reduce --tab-panel-padding');
    for (const selector of ['.editor-panel', '.detail-card', '.hero-card', '.panel-padded']) {
        const body = getRuleBodies(mobileBlock, selector);
        assert.match(body, /padding\s*:/, `Mobile media query should reduce padding on ${selector}`);
    }
    for (const selector of ['.field-label', '.field-label-wide']) {
        const body = getRuleBodies(mobileBlock, selector);
        assert.match(body, /min-width:\s*0/, `Mobile media query should relax min-width on ${selector}`);
    }
});

function parseRootTokens(css) {
    const rootBody = getRuleBodies(css, ':root');
    const tokens = new Map();
    for (const match of rootBody.matchAll(/(--[a-zA-Z0-9_-]+)\s*:\s*([^;]+);/g)) {
        tokens.set(match[1], match[2].trim());
    }
    return tokens;
}

function resolveTokenHex(name, tokens, depth = 0) {
    assert.ok(depth < 16, `Circular token reference while resolving ${name}`);
    const raw = tokens.get(name);
    assert.ok(raw, `Expected :root token ${name} to be defined`);
    const varMatch = raw.match(/^var\(\s*(--[a-zA-Z0-9_-]+)\s*\)$/);
    if (varMatch) {
        return resolveTokenHex(varMatch[1], tokens, depth + 1);
    }
    assert.match(raw, /^#[0-9a-fA-F]{6}$/, `Expected ${name} to resolve to a 6-digit hex color, got ${raw}`);
    return raw.toLowerCase();
}

function contrastRatio(fgHex, bgHex) {
    const luminance = (hex) => {
        const channels = [hex.slice(1, 3), hex.slice(3, 5), hex.slice(5, 7)].map((part) => {
            const v = parseInt(part, 16) / 255;
            return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4;
        });
        return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
    };
    const l1 = luminance(fgHex);
    const l2 = luminance(bgHex);
    return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
}

test('shared.css defines semantic active tab tokens and contrast-safe --primary-hover', async () => {
    const sharedCss = await readCss('src/IdentityServerProject/wwwroot/css/shared.css');
    const tokens = parseRootTokens(sharedCss);

    assert.equal(tokens.get('--tab-active-bg'), 'var(--bg)');
    assert.equal(tokens.get('--tab-active-text'), 'var(--accent-dark)');
    assert.equal(tokens.get('--tab-active-border'), 'var(--accent)');
    assert.equal(tokens.get('--primary-hover'), 'var(--accent-dark)');

    const activeBg = resolveTokenHex('--tab-active-bg', tokens);
    const activeText = resolveTokenHex('--tab-active-text', tokens);
    const activeBorder = resolveTokenHex('--tab-active-border', tokens);
    const hoverBg = resolveTokenHex('--tab-hover-bg', tokens);
    const focusColor = resolveTokenHex('--focus-color', tokens);
    const primaryColor = resolveTokenHex('--primary-color', tokens);
    const primaryHover = resolveTokenHex('--primary-hover', tokens);
    const textLight = resolveTokenHex('--text-light', tokens);

    assert.equal(activeBg, '#ffffff');
    assert.equal(activeText, '#1e40af');
    assert.equal(activeBorder, '#1d4ed8');
    assert.equal(primaryHover, '#1e40af');

    assert.ok(contrastRatio(activeText, activeBg) >= 7.0, 'Active tab label should meet WCAG AAA (>= 7:1) and AA (>= 4.5:1)');
    assert.ok(contrastRatio(activeText, hoverBg) >= 7.0, 'Hovered active tab label should maintain >= 7:1 contrast');
    assert.ok(contrastRatio(activeBorder, activeBg) >= 3.0, 'Active tab bottom border should meet WCAG SC 1.4.11 (>= 3:1)');
    assert.ok(contrastRatio(focusColor, activeBg) >= 3.0, 'Active tab focus outline should meet WCAG SC 1.4.11 (>= 3:1)');
    assert.ok(contrastRatio(textLight, primaryHover) >= 4.5, 'Fallback --text-light on --primary-hover should meet WCAG AA (>= 4.5:1)');
    assert.ok(contrastRatio(textLight, primaryColor) >= 4.5, 'Pressed tab --text-light on --primary-color should meet WCAG AA (>= 4.5:1)');
});
