const DELETE_CONFIRM_ERROR_ID = 'delete-confirm-error';

function addDescribedByToken(element, token) {
    const existing = (element.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(Boolean);
    if (!existing.includes(token)) {
        existing.push(token);
        element.setAttribute('aria-describedby', existing.join(' '));
    }
}

function removeDescribedByToken(element, token) {
    const remaining = (element.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(id => id && id !== token);
    if (remaining.length > 0) {
        element.setAttribute('aria-describedby', remaining.join(' '));
    } else {
        element.removeAttribute('aria-describedby');
    }
}

function clearDeleteConfirmationError(input, errorEl) {
    input.removeAttribute('aria-invalid');
    removeDescribedByToken(input, DELETE_CONFIRM_ERROR_ID);
    if (errorEl) {
        errorEl.textContent = '';
    }
}

function confirmDelete(form) {
    const input = form.querySelector('#deleteConfirmInput');
    const errorEl = form.querySelector(`#${DELETE_CONFIRM_ERROR_ID}`);
    if (!input) {
        return false;
    }

    if (input.value !== 'DELETE') {
        if (errorEl) {
            errorEl.textContent = 'You must type DELETE to confirm.';
        }
        input.setAttribute('aria-invalid', 'true');
        addDescribedByToken(input, DELETE_CONFIRM_ERROR_ID);
        input.focus();
        return false;
    }

    clearDeleteConfirmationError(input, errorEl);
    return true;
}

document.addEventListener('DOMContentLoaded', () => {
    wireQueryStringTabs(document.getElementById('user-details-tabs'), 'overview');

    const deleteInput = document.getElementById('deleteConfirmInput');
    const deleteError = document.getElementById(DELETE_CONFIRM_ERROR_ID);
    if (deleteInput) {
        deleteInput.addEventListener('input', () => {
            if (deleteInput.value === 'DELETE') {
                clearDeleteConfirmationError(deleteInput, deleteError);
            }
        });
    }
});
