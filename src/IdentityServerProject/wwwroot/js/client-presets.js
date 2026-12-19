function getAvailablePresets() {
    if (Array.isArray(window.availablePresets)) {
        return window.availablePresets;
    }
    const dataEl = document.getElementById('available-presets-data');
    if (dataEl && dataEl.textContent) {
        try {
            window.availablePresets = JSON.parse(dataEl.textContent);
            return window.availablePresets;
        } catch (e) {
            console.error('Failed to parse available presets data', e);
        }
    }
    return [];
}

function selectPreset(presetKey) {
    document.getElementById('selected-preset-input').value = presetKey;

    document.querySelectorAll('.preset-card').forEach(c => {
        const isSelected = c.dataset.preset === presetKey;
        c.classList.toggle('active', isSelected);
        c.setAttribute('aria-pressed', String(isSelected));
    });

    const preset = getAvailablePresets().find(p => p.id === presetKey);
    if (!preset) return;

    const pkceInput = document.getElementById('input-require-pkce');
    const secretInput = document.getElementById('input-require-secret');
    const authCodeCheck = document.getElementById('grant-auth-code');
    const clientCredsCheck = document.getElementById('grant-client-creds');
    const uriSection = document.getElementById('uri-configuration-section');

    pkceInput.checked = preset.requirePkce;
    secretInput.checked = preset.requireClientSecret;
    authCodeCheck.checked = preset.grantTypes.includes('authorization_code');
    clientCredsCheck.checked = preset.grantTypes.includes('client_credentials');

    const showUriSection = preset.grantTypes.includes('authorization_code') || preset.grantTypes.includes('implicit');
    if (!showUriSection) {
        if (uriSection) uriSection.style.display = 'none';

        // Uncheck oidc identity scopes
        document.querySelectorAll('.scope-checkbox').forEach(cb => {
            if (cb.value === 'openid' || cb.value === 'profile') {
                cb.checked = false;
            }
        });
    } else {
        if (uriSection) uriSection.style.display = 'block';
        checkDefaultScopes();
    }

    if (typeof announceStatus === 'function') {
        const presetName = preset.name || preset.id;
        const uriState = showUriSection
            ? 'Redirect and CORS URI settings shown.'
            : 'Redirect and CORS URI settings hidden.';
        announceStatus(`${presetName} preset selected. ${uriState}`);
    }
}

function checkDefaultScopes() {
    document.querySelectorAll('.scope-checkbox').forEach(cb => {
        if (cb.value === 'openid' || cb.value === 'profile') {
            cb.checked = true;
        }
    });
}

// Initialise preset view state on page load
document.addEventListener('DOMContentLoaded', () => {
    const presets = getAvailablePresets();
    if (!presets || presets.length === 0) return;

    const currentPresetId = document.getElementById('selected-preset-input').value || 'web';
    const preset = presets.find(p => p.id === currentPresetId);

    if (preset && !preset.grantTypes.includes('authorization_code') && !preset.grantTypes.includes('implicit')) {
        const uriSection = document.getElementById('uri-configuration-section');
        if (uriSection) uriSection.style.display = 'none';
    }
});
