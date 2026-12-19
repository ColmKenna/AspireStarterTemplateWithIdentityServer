function addUriRow(containerId, inputName, placeholder) {
    const container = document.getElementById(containerId);
    const div = document.createElement('div');
    div.className = 'uri-input-row';
    div.style.display = 'flex';
    div.style.gap = '8px';
    div.style.marginBottom = '8px';

    const label = inputName.includes('PostLogout') ? 'Post-logout redirect URI' :
                  inputName.includes('Cors') ? 'Allowed CORS origin' : 'Redirect URI';

    // _UriInputSection names the group's single validation message after the
    // container, so an added row can describe itself the same way the server
    // rendered rows do.
    const errorId = `${containerId}-error`;
    const describedBy = document.getElementById(errorId) ? ` aria-describedby="${errorId}"` : '';

    div.innerHTML = `
        <input type="url" name="${inputName}" class="form-control" placeholder="${placeholder}" aria-label="${label}"${describedBy} />
        <button type="button" class="btn-danger btn-sm" onclick="removeUriRow(this)" aria-label="Remove ${label.toLowerCase()}">&times;</button>
    `;
    container.appendChild(div);
    div.querySelector?.('input[type="url"]')?.focus?.();

    if (typeof announceStatus === 'function') {
        announceStatus(`${label} row added.`);
    }
}

function removeUriRow(button) {
    const row = button.closest('.uri-input-row');
    if (!row) {
        return;
    }

    const removedInput = row.querySelector?.('input[type="url"], input');
    const label = removedInput?.getAttribute?.('aria-label') || 'URI';

    const nextRow = row.nextElementSibling?.classList?.contains('uri-input-row') ? row.nextElementSibling : null;
    const prevRow = row.previousElementSibling?.classList?.contains('uri-input-row') ? row.previousElementSibling : null;
    const section = row.closest?.('fieldset, .form-group') ?? null;
    const addButton = section?.querySelector?.('.uri-add-btn') ?? null;

    const focusTarget = nextRow?.querySelector?.('input')
        ?? prevRow?.querySelector?.('input')
        ?? addButton;

    row.remove();
    focusTarget?.focus?.();

    if (typeof announceStatus === 'function') {
        announceStatus(`${label} row removed.`);
    }
}
